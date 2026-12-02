namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Models;

public class MailboxFolderManager(MailboxConnections connections, ILogger<MailboxFolderManager> logger)
    : IMailboxFolderManager
{
    // Folders with these attributes have a special purpose and must not be deleted
    private const FolderAttributes SpecialUse = FolderAttributes.All | FolderAttributes.Archive |
        FolderAttributes.Drafts | FolderAttributes.Flagged | FolderAttributes.Junk | FolderAttributes.Sent |
        FolderAttributes.Trash | FolderAttributes.Important | FolderAttributes.Inbox;

    // Operations done after the actual folder change use this instead of the request cancellation, as a cancellation
    // after the change must not make the change look like it failed
    private static readonly TimeSpan FollowUpTimeout = TimeSpan.FromSeconds(10);

    public async Task<RemoteMailboxFolder?> Create(Mailbox mailbox, string? parentFullName, string name,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await Connect(mailbox, cancellationToken);

            IMailFolder? parent;
            if (parentFullName != null)
            {
                try
                {
                    parent = await client.GetFolderAsync(parentFullName, cancellationToken);
                }
                catch (FolderNotFoundException)
                {
                    throw new MailboxFolderException("The parent folder no longer exists on the mail server.");
                }
            }
            else
            {
                parent = client.PersonalNamespaces.Count > 0 ?
                    client.GetFolder(client.PersonalNamespaces[0]) :
                    client.Inbox.ParentFolder;
            }

            if (parent == null)
                throw new MailboxFolderException("The mail server did not report where folders can be created.");

            if (parent.DirectorySeparator != '\0' && name.Contains(parent.DirectorySeparator))
            {
                throw new MailboxFolderException(
                    $"Folder names can't contain \"{parent.DirectorySeparator}\" on this mail server.");
            }

            var existing = await parent.GetSubfoldersAsync(false, cancellationToken);
            if (existing.Any(folder => folder.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new MailboxFolderException("A folder with that name already exists.");

            var created = await parent.CreateAsync(name, true, cancellationToken);

            // Some servers don't report the created folder, in which case it is looked up separately
            if (created == null)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(FollowUpTimeout);
                    created = await client.GetFolderAsync(string.IsNullOrEmpty(parent.FullName) ?
                        name :
                        parent.FullName + parent.DirectorySeparator + name, timeout.Token);
                }
                catch (Exception e) when (e is FolderNotFoundException || IsServerError(e))
                {
                    // The folder was still created, so this isn't reported as a failure
                    logger.LogInformation("Mail server of mailbox {MailboxId} did not report a created folder: {Error}",
                        mailbox.Id, e.GetType().Name);
                    await DisconnectQuietly(client, mailbox.Id);
                    return null;
                }
            }

            // Many email clients only show subscribed folders
            await SetSubscription(created, true, mailbox.Id);

            var result = new RemoteMailboxFolder(created.FullName, created.Name,
                created.DirectorySeparator == '\0' ? null : created.DirectorySeparator,
                MailboxSynchronizer.FolderKind(created, client),
                !created.Attributes.HasFlag(FolderAttributes.NoSelect));

            await DisconnectQuietly(client, mailbox.Id);
            return result;
        }
        catch (Exception e) when (IsServerError(e))
        {
            logger.LogWarning("Creating an IMAP folder in mailbox {MailboxId} failed: {ErrorType}", mailbox.Id,
                e.GetType().Name);
            throw new MailboxFolderException("The mail server could not create the folder. Try again later.");
        }
    }

    public async Task Delete(Mailbox mailbox, string fullName, CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await Connect(mailbox, cancellationToken);

            IMailFolder folder;
            try
            {
                folder = await client.GetFolderAsync(fullName, cancellationToken);
            }
            catch (FolderNotFoundException)
            {
                return;
            }

            if (folder == client.Inbox || (folder.Attributes & SpecialUse) != 0)
                throw new MailboxFolderException("Special folders of the mail server can't be deleted.");

            if ((await folder.GetSubfoldersAsync(false, cancellationToken)).Count > 0)
                throw new MailboxFolderException("The folder has subfolders. Delete them first.");

            // The local copy may be behind the server, so the server is the authority on whether this is empty
            if (!folder.Attributes.HasFlag(FolderAttributes.NoSelect))
            {
                await folder.StatusAsync(StatusItems.Count, cancellationToken);
                if (folder.Count > 0)
                {
                    throw new MailboxFolderException(
                        "The folder is not empty on the mail server. Move its emails elsewhere first.");
                }
            }

            // Deleting doesn't remove the subscription, which would leave a stale entry behind
            await SetSubscription(folder, false, mailbox.Id);

            try
            {
                await folder.DeleteAsync(cancellationToken);
            }
            catch
            {
                await SetSubscription(folder, true, mailbox.Id);
                throw;
            }

            await DisconnectQuietly(client, mailbox.Id);
        }
        catch (Exception e) when (IsServerError(e))
        {
            logger.LogWarning("Deleting an IMAP folder in mailbox {MailboxId} failed: {ErrorType}", mailbox.Id,
                e.GetType().Name);
            throw new MailboxFolderException("The mail server could not delete the folder. Try again later.");
        }
    }

    public async Task<RemoteMailboxFolder> Rename(Mailbox mailbox, string fullName, string newName,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await Connect(mailbox, cancellationToken);

            IMailFolder folder;
            try
            {
                folder = await client.GetFolderAsync(fullName, cancellationToken);
            }
            catch (FolderNotFoundException)
            {
                throw new MailboxFolderException("The folder no longer exists on the mail server.");
            }

            if (folder == client.Inbox || (folder.Attributes & SpecialUse) != 0)
                throw new MailboxFolderException("Special folders of the mail server can't be renamed.");

            var parent = folder.ParentFolder ??
                throw new MailboxFolderException("The mail server did not report the parent of the folder.");

            if (folder.DirectorySeparator != '\0' && newName.Contains(folder.DirectorySeparator))
            {
                throw new MailboxFolderException(
                    $"Folder names can't contain \"{folder.DirectorySeparator}\" on this mail server.");
            }

            var siblings = await parent.GetSubfoldersAsync(false, cancellationToken);
            if (siblings.Any(sibling => sibling != folder && sibling.FullName != folder.FullName &&
                    sibling.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new MailboxFolderException("A folder with that name already exists.");
            }

            // Servers don't need to move the subscription to the new name, so the old name is unsubscribed here and
            // the new one subscribed after the rename
            await SetSubscription(folder, false, mailbox.Id);

            try
            {
                // MailKit updates the folder object to have the new name
                await folder.RenameAsync(parent, newName, cancellationToken);
            }
            catch
            {
                await SetSubscription(folder, true, mailbox.Id);
                throw;
            }

            await SetSubscription(folder, true, mailbox.Id);

            var result = new RemoteMailboxFolder(folder.FullName, folder.Name,
                folder.DirectorySeparator == '\0' ? null : folder.DirectorySeparator,
                MailboxSynchronizer.FolderKind(folder, client),
                !folder.Attributes.HasFlag(FolderAttributes.NoSelect));

            await DisconnectQuietly(client, mailbox.Id);
            return result;
        }
        catch (Exception e) when (IsServerError(e))
        {
            logger.LogWarning("Renaming an IMAP folder in mailbox {MailboxId} failed: {ErrorType}", mailbox.Id,
                e.GetType().Name);
            throw new MailboxFolderException("The mail server could not rename the folder. Try again later.");
        }
    }

    private static bool IsServerError(Exception e)
    {
        return e is CommandException or ImapProtocolException or IOException
            or SocketException or AuthenticationException or SslHandshakeException or ServiceNotConnectedException
            or OperationCanceledException;
    }

    private async Task<ImapClient> Connect(Mailbox mailbox, CancellationToken cancellationToken)
    {
        var client = new ImapClient { Timeout = 30000 };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await connections.ConnectImap(client, mailbox, timeout.Token);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>
    ///   Subscribes or unsubscribes a folder. Failures are only logged, as other email clients seeing the folder is
    ///   not essential to the folder operations working.
    /// </summary>
    private async Task SetSubscription(IMailFolder folder, bool subscribe, long mailboxId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(FollowUpTimeout);
            if (subscribe)
            {
                await folder.SubscribeAsync(timeout.Token);
            }
            else
            {
                await folder.UnsubscribeAsync(timeout.Token);
            }
        }
        catch (Exception e) when (IsServerError(e) || e is NotSupportedException)
        {
            logger.LogInformation("Could not {Action} an IMAP folder in mailbox {MailboxId}: {ErrorType}",
                subscribe ? "subscribe" : "unsubscribe", mailboxId, e.GetType().Name);
        }
    }

    /// <summary>
    ///   Disconnects after a folder operation is done. Errors are ignored so that a change that was already made
    ///   isn't reported as failed.
    /// </summary>
    private async Task DisconnectQuietly(ImapClient client, long mailboxId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.DisconnectAsync(true, timeout.Token);
        }
        catch (Exception e) when (IsServerError(e))
        {
            logger.LogDebug("Disconnecting from mailbox {MailboxId} failed: {ErrorType}", mailboxId,
                e.GetType().Name);
        }
    }
}
