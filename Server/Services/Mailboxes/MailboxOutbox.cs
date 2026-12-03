namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Mailboxes;
using Shared.Models;
using Shared.Models.Enums;

public class MailboxOutbox(ApplicationDbContext database, MailboxConnections connections, ILogger<MailboxOutbox> logger)
{
    private const string UnconfirmedDelivery = "The SMTP server may have accepted the message. Verify before retrying.";
    private const int AdminDailyEmails = 100;
    private const int UserDailyEmails = 10;

    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromMinutes(2);

    public async Task<bool> Queue(MailboxDelivery delivery, long userId, bool admin, string? auditAction,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!await Reserve(userId, day, admin, cancellationToken))
            return false;

        delivery.RequestedById = userId;
        delivery.AttemptById = userId;
        delivery.QuotaDay = day;
        await database.MailboxDeliveries.AddAsync(delivery, cancellationToken);
        if (auditAction != null)
        {
            await database.AdminActions.AddAsync(new AdminAction(auditAction) { PerformedById = userId },
                cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<MailboxRetryResult> Retry(long id, long adminId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var delivery = await database.MailboxDeliveries.AsNoTracking().Where(delivery => delivery.Id == id)
            .Select(delivery => new MailboxDelivery
            {
                Id = delivery.Id,
                MailboxId = delivery.MailboxId,
                FromAddress = delivery.FromAddress,
                SourceId = delivery.SourceId,
                Status = delivery.Status,
            }).SingleOrDefaultAsync(cancellationToken);

        if (delivery == null)
            return MailboxRetryResult.NotFound;

        if (delivery.Status is not (MailboxDeliveryStatus.Failed or MailboxDeliveryStatus.DeliveryUnknown) ||
            !await CanSendFrom(delivery, cancellationToken))
        {
            return MailboxRetryResult.Unavailable;
        }

        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!await Reserve(adminId, day, true, cancellationToken))
            return MailboxRetryResult.QuotaExceeded;

        var updated = await database.MailboxDeliveries.Where(row => row.Id == id && row.Status == delivery.Status)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, MailboxDeliveryStatus.Queued)
                .SetProperty(row => row.AttemptById, adminId)
                .SetProperty(row => row.RequiresGrant, false)
                .SetProperty(row => row.QuotaDay, day)
                .SetProperty(row => row.StartedAt, (DateTime?)null)
                .SetProperty(row => row.SubmissionStartedAt, (DateTime?)null)
                .SetProperty(row => row.Error, (string?)null), cancellationToken);

        if (updated == 0)
            return MailboxRetryResult.Unavailable;

        await database.AdminActions.AddAsync(new AdminAction($"Retried mailbox delivery {id}")
        {
            PerformedById = adminId,
        }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return MailboxRetryResult.Queued;
    }

    public async Task<bool> ProcessNext(CancellationToken cancellationToken)
    {
        var id = await database.MailboxDeliveries.Where(delivery => delivery.Status == MailboxDeliveryStatus.Queued)
            .OrderBy(delivery => delivery.Id).Select(delivery => delivery.Id).FirstOrDefaultAsync(cancellationToken);
        if (id == 0)
            return false;

        var startedAt = DateTime.UtcNow;
        var claimed = await database.MailboxDeliveries.Where(delivery => delivery.Id == id &&
                delivery.Status == MailboxDeliveryStatus.Queued)
            .ExecuteUpdateAsync(set => set.SetProperty(delivery => delivery.Status, MailboxDeliveryStatus.Sending)
                .SetProperty(delivery => delivery.StartedAt, startedAt), cancellationToken);
        if (claimed == 0)
            return true;

        var delivery = await database.MailboxDeliveries.Include(delivery => delivery.Mailbox)
            .SingleAsync(delivery => delivery.Id == id, cancellationToken);
        var user = await database.Users.AsNoTracking().Include(user => user.Groups)
            .SingleOrDefaultAsync(user => user.Id == delivery.AttemptById, cancellationToken);
        user?.ProcessGroupDataFromLoadedGroups();
        var groups = user?.AccessCachedGroupsOrThrow();
        var isAdmin = groups?.HasAccessLevel(GroupType.Admin) == true;

        if (user == null || user.Suspended || groups?.HasAccessLevel(GroupType.User) != true ||
            (!delivery.RequiresGrant && !isAdmin) || !await CanDeliver(delivery, cancellationToken))
        {
            await Finish(delivery, MailboxDeliveryStatus.Failed,
                "The sender or mailbox no longer has permission to send this message.", false, cancellationToken);
            return true;
        }

        await Deliver(delivery, user.Id, isAdmin, cancellationToken);
        return true;
    }

    public async Task CheckForFailures(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var abandoned = database.MailboxDeliveries.Where(delivery => delivery.Status == MailboxDeliveryStatus.Sending &&
            delivery.StartedAt < now.AddMinutes(-5));
        await abandoned.Where(delivery => delivery.SubmissionStartedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(delivery => delivery.Status, MailboxDeliveryStatus.Queued),
                cancellationToken);
        await abandoned.Where(delivery => delivery.SubmissionStartedAt != null)
            .ExecuteUpdateAsync(set => set
                    .SetProperty(row => row.Status, MailboxDeliveryStatus.DeliveryUnknown)
                    .SetProperty(row => row.Error, UnconfirmedDelivery)
                    .SetProperty(row => row.FailureSince, row => row.FailureSince ?? row.StartedAt),
                cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var canReport = await database.Database
            .SqlQueryRaw<bool>("""
                               SELECT pg_try_advisory_xact_lock(
                               hashtextextended('RevolutionaryWebApp:MailboxDeliveryAlerts', 0))
                                   AS "Value"
                               """)
            .SingleAsync(cancellationToken);
        if (!canReport)
            return;

        var cutoff = now.AddHours(-3);
        if (await database.MailboxDeliveries.AnyAsync(delivery => delivery.FailureSince <= cutoff &&
                    (delivery.Mailbox == null || (!delivery.Mailbox.Archived && !delivery.Mailbox.Disabled)),
                cancellationToken))
        {
            var yesterday = now.AddDays(-1);
            var recent = database.UserNotifications.Where(notification =>
                notification.Type == UserNotificationType.MailboxDeliveryFailed && notification.CreatedAt >= yesterday);
            var admins = await database.Users.Where(user => user.Groups.Any(group => group.Id == GroupType.Admin) &&
                    !recent.Any(notification => notification.UserId == user.Id))
                .Select(user => user.Id).ToListAsync(cancellationToken);

            foreach (var admin in admins)
            {
                await database.UserNotifications.AddAsync(new UserNotification
                {
                    UserId = admin,
                    Type = UserNotificationType.MailboxDeliveryFailed,
                    Priority = NotificationPriority.High,
                    DeduplicationKey = $"mailbox-delivery:{now:yyyyMMdd}",
                    Message = "Mailbox email delivery has unresolved failures from at least three hours ago.",
                    TargetPath = "/admin/email#mailbox-deliveries",
                }, cancellationToken);
            }

            await database.SaveChangesAsync(cancellationToken);
        }

        var quotaCutoff = DateOnly.FromDateTime(now.AddDays(-7));
        await database.MailboxSendQuotas.Where(quota => quota.Day < quotaCutoff).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static string DescribeFailure(Exception exception, string stage, bool timedOut)
    {
        var problem = exception switch
        {
            _ when timedOut => $"timed out after {DeliveryTimeout.TotalMinutes:0} minutes",
            AuthenticationException => "the SMTP server rejected the login credentials",
            SmtpCommandException command => $"the SMTP server responded with {(int)command.StatusCode} " +
                $"({command.ErrorCode})",
            SmtpProtocolException => "the SMTP server sent an invalid response",
            SslHandshakeException => "the TLS handshake failed",
            SocketException socket => $"a network error occurred ({socket.SocketErrorCode})",
            TimeoutException => "the network operation timed out",
            _ => $"an unexpected error occurred ({exception.GetType().Name})",
        };

        return $"SMTP delivery failed while {stage}: {problem}. See the server log for details.";
    }

    private Task<bool> CanSendFrom(MailboxDelivery delivery, CancellationToken cancellationToken)
    {
        if (delivery.MailboxId == null)
            return Task.FromResult(connections.Configured && delivery.FromAddress == connections.DefaultAddress);

        return database.Mailboxes.AnyAsync(mailbox => mailbox.Id == delivery.MailboxId &&
            mailbox.SourceId == delivery.SourceId && mailbox.Address == delivery.FromAddress &&
            !mailbox.Archived && !mailbox.Disabled && mailbox.SendingEnabled, cancellationToken);
    }

    private async Task<bool> CanDeliver(MailboxDelivery delivery, CancellationToken cancellationToken)
    {
        if (!await CanSendFrom(delivery, cancellationToken))
            return false;

        return !delivery.RequiresGrant || await database.MailboxGrants.AnyAsync(grant =>
                grant.MailboxId == delivery.MailboxId && grant.UserId == delivery.AttemptById && grant.CanSend,
            cancellationToken);
    }

    private async Task Deliver(MailboxDelivery delivery, long userId, bool admin, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DeliveryTimeout);
        await using var client = new SmtpClient();
        var submitted = false;
        var stage = "loading the message";

        try
        {
            using var message = await MailboxMime.Load(delivery.Mime, timeout.Token);

            stage = "connecting to the SMTP server";
            await connections.ConnectDelivery(client, delivery.Mailbox, timeout.Token);

            stage = "checking sending access";
            if (!await CanDeliver(delivery, timeout.Token))
            {
                await Finish(delivery, MailboxDeliveryStatus.Failed, "Mailbox sending access changed.", false,
                    cancellationToken);
                return;
            }

            stage = "recording the submission start";
            if (!await BeginSubmission(delivery, userId, admin, timeout.Token))
                return;

            submitted = true;
            stage = "sending the message";

            await client.SendAsync(message, timeout.Token);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            var rejected = e is SmtpCommandException
            {
                ErrorCode: SmtpErrorCode.SenderNotAccepted or SmtpErrorCode.RecipientNotAccepted or
                SmtpErrorCode.MessageNotAccepted,
            };

            // ConnectDelivery both connects and authenticates, so refine the stage from the client state
            if (stage == "connecting to the SMTP server" && client.IsConnected)
                stage = "authenticating with the SMTP server";

            var timedOut = e is OperationCanceledException && timeout.IsCancellationRequested;
            var unknown = submitted && !rejected;
            var outage = !rejected || (int)((SmtpCommandException)e).StatusCode < 500;

            logger.LogWarning(e,
                "Mailbox delivery {DeliveryId} (mailbox {MailboxId}, server {Server}) failed while {Stage}" +
                " (timed out: {TimedOut}, submitted: {Submitted})",
                delivery.Id, delivery.MailboxId?.ToString() ?? "default", connections.DescribeDeliveryServer(
                    delivery.Mailbox), stage, timedOut, submitted);

            await Finish(delivery, unknown ? MailboxDeliveryStatus.DeliveryUnknown : MailboxDeliveryStatus.Failed,
                unknown ? UnconfirmedDelivery : DescribeFailure(e, stage, timedOut), outage, cancellationToken);

            return;
        }

        await Finish(delivery, MailboxDeliveryStatus.Sent, null, false, cancellationToken);
    }

    private async Task<bool> BeginSubmission(MailboxDelivery delivery, long userId, bool admin,
        CancellationToken cancellationToken)
    {
        // Persist the stage before handing over the message. A crash after DATA can leave the outcome unknown.
        var now = DateTime.UtcNow;
        var day = DateOnly.FromDateTime(now);
        var claim = Claimed(delivery);
        if (day == delivery.QuotaDay)
        {
            return await claim.ExecuteUpdateAsync(set => set.SetProperty(row => row.SubmissionStartedAt, now),
                cancellationToken) > 0;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        if (!await Reserve(userId, day, admin, cancellationToken))
        {
            await Finish(delivery, MailboxDeliveryStatus.Failed,
                "The sender reached their daily mail limit before delivery started.", false, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        var updated = await claim.ExecuteUpdateAsync(set => set.SetProperty(row => row.QuotaDay, day)
            .SetProperty(row => row.SubmissionStartedAt, now), cancellationToken);
        if (updated == 0)
            return false;

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private Task<int> Finish(MailboxDelivery delivery, MailboxDeliveryStatus status, string? error,
        bool sendingFailure, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var sent = status == MailboxDeliveryStatus.Sent;
        return Claimed(delivery).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, status)
            .SetProperty(row => row.Error, error)
            .SetProperty(row => row.SentAt, sent ? now : null)
            .SetProperty(row => row.FailureSince, row => sent ? null :
                sendingFailure ? row.FailureSince ?? now : row.FailureSince), cancellationToken);
    }

    private IQueryable<MailboxDelivery> Claimed(MailboxDelivery delivery)
    {
        return database.MailboxDeliveries.Where(row => row.Id == delivery.Id &&
            row.StartedAt == delivery.StartedAt && row.Status == MailboxDeliveryStatus.Sending);
    }

    private async Task<bool> Reserve(long userId, DateOnly day, bool admin, CancellationToken cancellationToken)
    {
        // The transaction covers both the daily quota reservation and the queue entry.
        await database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({userId})",
            cancellationToken);

        var quota = await database.MailboxSendQuotas.FindAsync([userId, day], cancellationToken);
        if (quota == null)
        {
            await database.MailboxSendQuotas.AddAsync(new MailboxSendQuota { UserId = userId, Day = day, Count = 1 },
                cancellationToken);
            return true;
        }

        if (quota.Count >= (admin ? AdminDailyEmails : UserDailyEmails))
            return false;

        ++quota.Count;
        return true;
    }
}
