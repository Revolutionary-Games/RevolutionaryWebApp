namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Mailboxes;
using Shared.Models;
using Shared.Models.Enums;
using SharedBase.Utilities;

/// <summary>
///   Notifies users who have opted in about new emails in mailboxes they can access. New emails are merged into the
///   user's existing unread notification for the same mailbox, so the user gets just one notification per mailbox
///   until they read it.
/// </summary>
[DisableConcurrentExecution(500)]
public class NotifyNewMailboxMessagesJob : IJob
{
    /// <summary>
    ///   Emails older than this are not notified about even when they are first seen. This avoids a flood of
    ///   notifications when a mailbox's IMAP source changes and all emails are imported again.
    /// </summary>
    private static readonly TimeSpan MaxMessageAge = TimeSpan.FromDays(1);

    private readonly ILogger<NotifyNewMailboxMessagesJob> logger;
    private readonly ApplicationDbContext database;

    public NotifyNewMailboxMessagesJob(ILogger<NotifyNewMailboxMessagesJob> logger, ApplicationDbContext database)
    {
        this.logger = logger;
        this.database = database;
    }

    public static string MailboxPath(long mailboxId)
    {
        return $"/mailboxes/{mailboxId}";
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        var mailboxes = await database.MailboxGrants.AsNoTracking()
            .Where(grant => grant.NotifyNewMailSince != null && grant.Mailbox.Address != null &&
                !grant.Mailbox.Archived)
            .Select(grant => new { grant.Mailbox.Id, grant.Mailbox.Name, grant.Mailbox.SourceId }).Distinct()
            .ToListAsync(cancellationToken);

        foreach (var mailbox in mailboxes)
        {
            try
            {
                await NotifyForMailbox(mailbox.Id, mailbox.Name, mailbox.SourceId, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // A notification was changed (most likely read) at the same time. Nothing was saved for this
                // mailbox, so the next run will try again.
                logger.LogInformation("Conflict while creating new email notifications for mailbox {MailboxId}",
                    mailbox.Id);
                database.ChangeTracker.Clear();
            }
        }
    }

    private static string Describe(string mailboxName, int count, string? subject)
    {
        if (count > 1 || subject == null)
            return $"{count} new emails in {mailboxName}.";

        if (string.IsNullOrWhiteSpace(subject))
            subject = "(No subject)";

        return $"New email in {mailboxName}: {subject.Truncate(200)}";
    }

    private async Task NotifyForMailbox(long mailboxId, string mailboxName, Guid sourceId,
        CancellationToken cancellationToken)
    {
        var messages = database.MailboxMessages.AsNoTracking()
            .Where(message => message.Folder.MailboxId == mailboxId);

        // Only messages up to this point are processed this run, so the cursor never skips a message that is
        // imported while this job is running
        var latest = await messages.MaxAsync(message => (long?)message.Id, cancellationToken);
        if (latest == null)
            return;

        var grants = await database.MailboxGrants
            .Where(grant => grant.MailboxId == mailboxId && grant.NotifyNewMailSince != null &&
                grant.NotifiedMessageId < latest)
            .ToListAsync(cancellationToken);
        if (grants.Count == 0)
            return;

        var oldestCursor = grants.Min(grant => grant.NotifiedMessageId);
        var cutoff = DateTime.UtcNow - MaxMessageAge;
        var candidates = await messages.Where(message => message.Id > oldestCursor && message.Id <= latest &&
                message.Folder.Kind == MailboxFolderKind.Inbox && message.Folder.SourceId == sourceId &&
                !message.RemoteDeleted && !message.IsRead && message.ReceivedAt >= cutoff)
            .OrderBy(message => message.Id)
            .Select(message => new NewMessage(message.Id, message.Subject, message.ReceivedAt))
            .ToListAsync(cancellationToken);

        var notified = 0;
        foreach (var grant in grants)
        {
            var unseen = candidates.Where(message => message.Id > grant.NotifiedMessageId &&
                message.ReceivedAt >= grant.NotifyNewMailSince).ToList();
            grant.NotifiedMessageId = latest.Value;

            if (unseen.Count < 1)
                continue;

            await AddOrMergeNotification(grant, mailboxName, unseen, cancellationToken);
            ++notified;
        }

        // The cursors and notifications are saved together, so a failure doesn't lose notifications
        await database.SaveChangesAsync(cancellationToken);

        if (notified > 0)
        {
            logger.LogInformation("Notified {Count} users about new emails in mailbox {MailboxId}", notified,
                mailboxId);
        }
    }

    private async Task AddOrMergeNotification(MailboxGrant grant, string mailboxName, List<NewMessage> unseen,
        CancellationToken cancellationToken)
    {
        var path = MailboxPath(grant.MailboxId);

        var existing = await database.UserNotifications.Where(notification =>
                notification.UserId == grant.UserId && notification.Type == UserNotificationType.MailboxNewMail &&
                notification.BatchKey == path && notification.ReadAt == null && notification.CombinedIntoId == null)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing != null)
        {
            // The user has not checked the previous notification yet, so just update the existing one
            existing.CombinedCount += unseen.Count;
            existing.Message = Describe(mailboxName, existing.CombinedCount, null);
            existing.CreatedAt = DateTime.UtcNow;
            return;
        }

        await database.UserNotifications.AddAsync(new UserNotification
        {
            UserId = grant.UserId,
            Type = UserNotificationType.MailboxNewMail,
            DeduplicationKey = $"mailbox-mail:{grant.MailboxId}:{unseen[0].Id}",
            BatchKey = path,
            CombinedCount = unseen.Count,
            Message = Describe(mailboxName, unseen.Count, unseen[0].Subject),
            TargetPath = path,
        }, cancellationToken);
    }

    private sealed record NewMessage(long Id, string Subject, DateTime ReceivedAt);
}
