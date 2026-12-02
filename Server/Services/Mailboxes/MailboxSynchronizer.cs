namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Models;
using Models.Mailboxes;
using Shared.Models.Enums;
using SharedBase.Utilities;

public class MailboxSynchronizer(IServiceScopeFactory scopes, MailboxConnections connections,
    ILogger<MailboxSynchronizer> logger)
{
    private const string UnconfirmedMove =
        "The mail server may have copied this message. Check the destination before trying again.";

    private static readonly TimeSpan ConnectionRetryWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    ///   Detects which kind of special folder an IMAP folder is, based on its attributes and name
    /// </summary>
    public static MailboxFolderKind FolderKind(IMailFolder folder, ImapClient client)
    {
        if (folder == client.Inbox || folder.Attributes.HasFlag(FolderAttributes.Inbox))
            return MailboxFolderKind.Inbox;

        if (folder.Attributes.HasFlag(FolderAttributes.Junk))
            return MailboxFolderKind.Junk;

        var byName = FolderKindFromName(folder.Name);
        if (byName == MailboxFolderKind.Junk)
            return byName;

        if (folder.Attributes.HasFlag(FolderAttributes.Sent))
            return MailboxFolderKind.Sent;

        return byName == MailboxFolderKind.Sent ? byName : MailboxFolderKind.Other;
    }

    /// <summary>
    ///   Detects the special folder kind implied by just a folder name. Used to detect folders that don't
    ///   have special-use attributes and to prevent creating folders that would be detected as special.
    /// </summary>
    public static MailboxFolderKind FolderKindFromName(string name)
    {
        if (name.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
            return MailboxFolderKind.Inbox;

        if (name.Equals("Spam", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Junk", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Junk Email", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Bulk Mail", StringComparison.OrdinalIgnoreCase))
        {
            return MailboxFolderKind.Junk;
        }

        if (name.Equals("Sent", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Sent Items", StringComparison.OrdinalIgnoreCase))
        {
            return MailboxFolderKind.Sent;
        }

        return MailboxFolderKind.Other;
    }

    public async Task<bool> Run(Mailbox mailbox, CancellationToken cancellationToken)
    {
        DateTime? firstFailure = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var client = new ImapClient();
                client.Timeout = 30000;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    await connections.ConnectImap(client, mailbox, timeout.Token);
                }

                var inboxChanged = false;
                while (!cancellationToken.IsCancellationRequested)
                {
                    await Synchronize(client, mailbox, inboxChanged, cancellationToken);
                    inboxChanged = await WaitForMail(client, cancellationToken);
                    firstFailure = null;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return true;
            }
            catch (Exception e)
            {
                firstFailure ??= DateTime.UtcNow;
                if (DateTime.UtcNow - firstFailure >= ConnectionRetryWindow)
                {
                    logger.LogError(
                        "Mailbox {MailboxId} could not synchronize for three minutes. Releasing the IMAP lock. " +
                        "Last error: {ErrorType}", mailbox.Id, e.GetType().Name);
                    return false;
                }

                logger.LogDebug("IMAP synchronization attempt failed for mailbox {MailboxId}: {ErrorType}",
                    mailbox.Id, e.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
            }
        }

        return true;
    }

    private static async Task<bool> WaitForMail(ImapClient client, CancellationToken cancellationToken)
    {
        if (!client.Capabilities.Contains(ImapCapability.Idle))
        {
            await Task.Delay(PollInterval, cancellationToken);
            return false;
        }

        var inbox = client.Inbox;
        if (!inbox.IsOpen)
            await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);

        using var changes = new IdleFolderChanges(inbox, cancellationToken);
        using var abort = new CancellationTokenSource();

        // Give IDLE time to send DONE before aborting the connection on shutdown.
        await using var abortRegistration = cancellationToken.Register(
            static state => ((CancellationTokenSource)state!).CancelAfter(TimeSpan.FromSeconds(2)), abort);

        if (!changes.Token.IsCancellationRequested)
            await client.IdleAsync(changes.Token, abort.Token);

        // Avoid tight retry loops if a busy inbox wakes IDLE immediately.
        if (changes.Changed)
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);

        return changes.Changed;
    }

    private static async Task ImportMessages(ApplicationDbContext database, IMailFolder remote, MailboxFolder folder,
        UniqueId[] uids, CancellationToken cancellationToken)
    {
        var summaries = await remote.FetchAsync(uids, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope |
            MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.Flags, cancellationToken);
        DateTime? latestReceived = null;
        foreach (var summary in summaries)
        {
            var message = new MailboxMessage
            {
                FolderId = folder.Id,
                Uid = summary.UniqueId.Id,
                Subject = CleanSummary(summary.Envelope?.Subject),
                Sender = CleanSummary(folder.Kind == MailboxFolderKind.Sent ?
                    summary.Envelope?.To.ToString() :
                    summary.Envelope?.From.ToString()),
                ReceivedAt = summary.InternalDate?.UtcDateTime ?? summary.Envelope?.Date?.UtcDateTime ??
                    DateTime.UtcNow,
                SizeBytes = summary.Size ?? 0,
                IsRead = summary.Flags?.HasFlag(MessageFlags.Seen) == true,
                RemoteDeleted = summary.Flags?.HasFlag(MessageFlags.Deleted) == true,
            };

            if (message.SizeBytes <= MailboxMime.MaxInboundBytes)
            {
                try
                {
                    await using var stream = await remote.GetStreamAsync(summary.UniqueId, 0,
                        MailboxMime.MaxInboundBytes + 1, cancellationToken);
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer, cancellationToken);
                    if (buffer.Length <= MailboxMime.MaxInboundBytes)
                        message.Mime = buffer.ToArray();
                }
                catch (MessageNotFoundException)
                {
                    // Another IMAP client expunged the message between the summary and body fetch.
                    continue;
                }
            }

            await database.MailboxMessages.AddAsync(message, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            database.Entry(message).State = EntityState.Detached;
            if (!message.RemoteDeleted && (latestReceived == null || message.ReceivedAt > latestReceived))
                latestReceived = message.ReceivedAt;
        }

        if (folder.Kind != MailboxFolderKind.Sent && latestReceived is { } received)
        {
            await database.Mailboxes.Where(mailbox => mailbox.Id == folder.MailboxId &&
                    mailbox.SourceId == folder.SourceId &&
                    (mailbox.LastReceivedEmailUtc == null || mailbox.LastReceivedEmailUtc < received))
                .ExecuteUpdateAsync(set => set.SetProperty(mailbox => mailbox.LastReceivedEmailUtc, received),
                    cancellationToken);
        }
    }

    private static string CleanSummary(string? value)
    {
        return (value ?? string.Empty).Replace("\0", string.Empty).Truncate(1000);
    }

    private async Task Synchronize(ImapClient client, Mailbox mailbox, bool inboxChanged,
        CancellationToken cancellationToken)
    {
        var items = StatusItems.Count | StatusItems.UidValidity | StatusItems.UidNext;
        if (client.Capabilities.Contains(ImapCapability.CondStore))
            items |= StatusItems.HighestModSeq;

        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Dictionary<string, IMailFolder> remoteFolders;
        Dictionary<string, MailboxFolder> cached;

        // Folder changes made through the website take turns with this part. Otherwise, a folder created or renamed
        // between listing the server folders and loading the database rows would be mistaken for a removed folder and
        // deleted along with its cached messages. The lock is released before the potentially slow message sync.
        await using (await MailboxAdvisoryLock.AcquireAsync(database, mailbox.Id, cancellationToken))
        {
            remoteFolders = new Dictionary<string, IMailFolder>(StringComparer.Ordinal)
            {
                [client.Inbox.FullName] = client.Inbox,
            };
            foreach (var folderNamespace in client.PersonalNamespaces)
            {
                foreach (var folder in await client.GetFoldersAsync(folderNamespace, items,
                             cancellationToken: cancellationToken))
                {
                    if (!folder.Attributes.HasFlag(FolderAttributes.NonExistent))
                        remoteFolders[folder.FullName] = folder;
                }
            }

            var folders = database.MailboxFolders.Where(folder => folder.MailboxId == mailbox.Id);
            await folders.Where(folder => folder.SourceId != mailbox.SourceId &&
                    folder.Mailbox.SourceId == mailbox.SourceId)
                .ExecuteDeleteAsync(cancellationToken);
            cached = await folders.Where(folder => folder.SourceId == mailbox.SourceId)
                .ToDictionaryAsync(folder => folder.FullName, cancellationToken);
            var removed = cached.Values.Where(folder => !remoteFolders.ContainsKey(folder.FullName))
                .Select(folder => folder.Id).ToArray();

            if (removed.Length > 0)
            {
                await database.MailboxFolders.Where(folder => removed.Contains(folder.Id))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            foreach (var remote in remoteFolders.Values)
            {
                if (!cached.TryGetValue(remote.FullName, out var folder))
                {
                    folder = new MailboxFolder
                    {
                        MailboxId = mailbox.Id,
                        SourceId = mailbox.SourceId,
                        FullName = remote.FullName,
                    };
                    cached.Add(folder.FullName, folder);
                    await database.MailboxFolders.AddAsync(folder, cancellationToken);
                }

                folder.Name = remote.Name;
                folder.Delimiter = remote.DirectorySeparator == '\0' ? null : remote.DirectorySeparator;
                folder.Kind = FolderKind(remote, client);
                folder.Selectable = !remote.Attributes.HasFlag(FolderAttributes.NoSelect);
            }

            await database.SaveChangesAsync(cancellationToken);
        }

        var junk = remoteFolders.Values.Where(folder => cached[folder.FullName].Selectable &&
                cached[folder.FullName].Kind == MailboxFolderKind.Junk)
            .OrderByDescending(folder => folder.Attributes.HasFlag(FolderAttributes.Junk)).FirstOrDefault();

        foreach (var remote in remoteFolders.Values)
        {
            var folder = cached[remote.FullName];
            if (!folder.Selectable)
                continue;

            var forceScan = inboxChanged && folder.Kind == MailboxFolderKind.Inbox;
            await SynchronizeFolder(database, client, remote, folder, junk, forceScan, cancellationToken);
        }
    }

    private async Task SynchronizeFolder(ApplicationDbContext database, ImapClient client, IMailFolder remote,
        MailboxFolder folder, IMailFolder? junk, bool forceScan, CancellationToken cancellationToken)
    {
        var messages = database.MailboxMessages.Where(message => message.FolderId == folder.Id);
        var pending = await messages.Where(message => message.ReadSyncPending || message.PendingMove != null)
            .Select(message => new PendingChange(message.Id, message.Uid, message.IsRead, message.ReadSyncPending,
                message.PendingMove, message.PendingMoveFolder != null ? message.PendingMoveFolder.FullName : null,
                message.MoveError != null)).ToListAsync(cancellationToken);

        if (!forceScan && pending.Count == 0 && remote.UidValidity == folder.UidValidity &&
            remote.UidNext?.Id == folder.SyncedUidNext && remote.Count == folder.SyncedCount &&
            remote.HighestModSeq > 0 && remote.HighestModSeq == folder.SyncedModSeq)
        {
            return;
        }

        await remote.OpenAsync(pending.Count == 0 ? FolderAccess.ReadOnly : FolderAccess.ReadWrite,
            cancellationToken);

        if (folder.UidValidity != remote.UidValidity)
        {
            await messages.ExecuteDeleteAsync(cancellationToken);
            folder.UidValidity = remote.UidValidity;
            folder.SyncedModSeq = 0;
            folder.SyncedUidNext = null;
            pending.Clear();
            await database.SaveChangesAsync(cancellationToken);
        }

        if (pending.Count > 0)
        {
            var moved = await ApplyChanges(database, client, remote, junk, pending, cancellationToken);
            forceScan |= moved;
        }

        var count = remote.Count;
        var uidNext = remote.UidNext?.Id;
        var modSeq = remote.HighestModSeq;

        // UIDNEXT and the count allow the usual flag-only changes to avoid searching the entire UID set.
        if (forceScan || !uidNext.HasValue || folder.SyncedUidNext != uidNext || folder.SyncedCount != count)
        {
            // TODO: these might need a different approach for large mailboxes
            var remoteUids = await remote.SearchAsync(SearchQuery.All, cancellationToken);
            var storedUids = (await messages.Select(message => message.Uid).ToListAsync(cancellationToken)).ToHashSet();
            var live = remoteUids.Select(uid => (long)uid.Id).ToHashSet();

            foreach (var missing in storedUids.Where(uid => !live.Contains(uid)).Chunk(500))
            {
                await messages.Where(message => missing.Contains(message.Uid)).ExecuteDeleteAsync(cancellationToken);
            }

            foreach (var newUids in remoteUids.Where(uid => !storedUids.Contains(uid.Id)).Chunk(50))
                await ImportMessages(database, remote, folder, newUids, cancellationToken);
        }

        if (count != 0)
        {
            var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags);
            if (folder.SyncedModSeq > 0 && modSeq >= folder.SyncedModSeq)
                request.ChangedSince = (ulong)folder.SyncedModSeq;

            var updates = await remote.FetchAsync(UniqueIdRange.All, request, cancellationToken);
            foreach (var group in updates.Where(summary => summary.Flags.HasValue).GroupBy(summary =>
                         (Read: summary.Flags!.Value.HasFlag(MessageFlags.Seen),
                             Deleted: summary.Flags.Value.HasFlag(MessageFlags.Deleted))))
            {
                foreach (var uids in group.Select(summary => (long)summary.UniqueId.Id).Chunk(500))
                {
                    await messages.Where(message => uids.Contains(message.Uid) &&
                            (message.RemoteDeleted != group.Key.Deleted ||
                                (!message.ReadSyncPending && message.IsRead != group.Key.Read)))
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(message => message.RemoteDeleted, group.Key.Deleted)
                            .SetProperty(message => message.IsRead, message =>
                                message.ReadSyncPending ? message.IsRead : group.Key.Read), cancellationToken);
                }
            }
        }

        folder.SyncedUidNext = uidNext;
        folder.SyncedCount = count;
        folder.SyncedModSeq = modSeq;
        await database.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> ApplyChanges(ApplicationDbContext database, ImapClient client, IMailFolder remote,
        IMailFolder? junk, List<PendingChange> pending, CancellationToken cancellationToken)
    {
        if (remote.Access == FolderAccess.ReadWrite)
        {
            foreach (var group in pending.Where(change => change.SetRead).GroupBy(change => change.IsRead))
            {
                foreach (var batch in group.Chunk(100))
                {
                    var uids = batch.Select(change => new UniqueId((uint)change.Uid)).ToArray();
                    if (group.Key)
                    {
                        await remote.AddFlagsAsync(uids, MessageFlags.Seen, true, cancellationToken);
                    }
                    else
                    {
                        await remote.RemoveFlagsAsync(uids, MessageFlags.Seen, true, cancellationToken);
                    }

                    var ids = batch.Select(change => change.Id).ToArray();
                    await database.MailboxMessages.Where(message => ids.Contains(message.Id) &&
                            message.ReadSyncPending && message.IsRead == group.Key)
                        .ExecuteUpdateAsync(set => set.SetProperty(message => message.ReadSyncPending, false),
                            cancellationToken);
                }
            }
        }

        var moved = false;
        foreach (var change in pending.Where(change => change.MoveTo != null))
        {
            var message = database.MailboxMessages.Where(message => message.Id == change.Id);
            if (change.MoveAttempted)
            {
                await message.ExecuteUpdateAsync(set => set
                    .SetProperty(row => row.PendingMove, (MailboxFolderKind?)null)
                    .SetProperty(row => row.PendingMoveFolderId, (long?)null), cancellationToken);
                continue;
            }

            var copying = false;
            try
            {
                if (remote.Access != FolderAccess.ReadWrite)
                    throw new InvalidOperationException("The selected folder is read-only.");

                // A move to a specific folder that was deleted in the meantime cannot fall back to a default
                if (change.MoveToFolder == null && change.MoveTo == MailboxFolderKind.Other)
                    throw new InvalidOperationException("The destination folder no longer exists.");

                if (change.MoveToFolder == null && change.MoveTo == MailboxFolderKind.Junk && junk == null)
                {
                    var root = client.PersonalNamespaces.Count > 0 ?
                        client.GetFolder(client.PersonalNamespaces[0]) :
                        remote.ParentFolder;
                    if (root == null)
                        throw new InvalidOperationException("The mailbox root is unavailable.");

                    try
                    {
                        junk = await root.GetSubfolderAsync("Junk", cancellationToken);
                    }
                    catch (FolderNotFoundException)
                    {
                        junk = await root.CreateAsync("Junk", true, cancellationToken);
                    }
                }

                IMailFolder destination;
                if (change.MoveToFolder != null)
                {
                    destination = await client.GetFolderAsync(change.MoveToFolder, cancellationToken);
                }
                else
                {
                    destination = change.MoveTo == MailboxFolderKind.Junk ? junk! : client.Inbox;
                }

                var uid = new UniqueId((uint)change.Uid);
                if (client.Capabilities.Contains(ImapCapability.Move))
                {
                    await remote.MoveToAsync(uid, destination, cancellationToken);
                }
                else
                {
                    // COPY followed by deletion is not atomic. Persist the attempt so a lost connection
                    // cannot cause a second copy on the next reading round.
                    await message.ExecuteUpdateAsync(set => set.SetProperty(row => row.MoveError, UnconfirmedMove),
                        cancellationToken);
                    copying = true;
                    if (client.Capabilities.Contains(ImapCapability.UidPlus))
                    {
                        await remote.MoveToAsync(uid, destination, cancellationToken);
                    }
                    else
                    {
                        // Expunging without UIDPLUS would also delete other clients' pending deletions.
                        await remote.CopyToAsync(uid, destination, cancellationToken);
                        await remote.AddFlagsAsync(uid, MessageFlags.Deleted, true, cancellationToken);
                    }
                }

                await message.ExecuteUpdateAsync(set => set
                    .SetProperty(row => row.PendingMove, (MailboxFolderKind?)null)
                    .SetProperty(row => row.PendingMoveFolderId, (long?)null)
                    .SetProperty(row => row.MoveError, (string?)null)
                    .SetProperty(row => row.RemoteDeleted, true), cancellationToken);
                moved = true;
            }
            catch (Exception e) when (e is CommandException or InvalidOperationException or NotSupportedException
                                          or FolderNotFoundException)
            {
                logger.LogWarning("IMAP move failed for message {MessageId}: {ErrorType}", change.Id,
                    e.GetType().Name);
                await message.ExecuteUpdateAsync(set => set
                        .SetProperty(row => row.PendingMove, (MailboxFolderKind?)null)
                        .SetProperty(row => row.PendingMoveFolderId, (long?)null)
                        .SetProperty(row => row.MoveError, copying ?
                            UnconfirmedMove :
                            "The IMAP server could not move this message. Try again."),
                    cancellationToken);
            }
        }

        return moved;
    }

    private sealed record PendingChange(long Id, long Uid, bool IsRead, bool SetRead, MailboxFolderKind? MoveTo,
        string? MoveToFolder, bool MoveAttempted);

    private sealed class IdleFolderChanges : IDisposable
    {
        private readonly IMailFolder folder;
        private readonly CancellationTokenSource done;

        public IdleFolderChanges(IMailFolder folder, CancellationToken cancellationToken)
        {
            this.folder = folder;
            done = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            done.CancelAfter(PollInterval);

            folder.CountChanged += OnChanged;
            folder.MessageFlagsChanged += OnChanged;
            folder.MessageExpunged += OnChanged;
            folder.UidValidityChanged += OnChanged;
        }

        public CancellationToken Token => done.Token;
        public bool Changed { get; private set; }

        public void Dispose()
        {
            folder.CountChanged -= OnChanged;
            folder.MessageFlagsChanged -= OnChanged;
            folder.MessageExpunged -= OnChanged;
            folder.UidValidityChanged -= OnChanged;
            done.Dispose();
        }

        private void OnChanged(object? sender, EventArgs args)
        {
            Changed = true;
            done.Cancel();
        }
    }
}
