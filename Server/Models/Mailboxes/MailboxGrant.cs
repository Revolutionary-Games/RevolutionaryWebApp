namespace RevolutionaryWebApp.Server.Models.Mailboxes;

using System;
using Microsoft.EntityFrameworkCore;

[PrimaryKey(nameof(MailboxId), nameof(UserId))]
public class MailboxGrant
{
    public long MailboxId { get; set; }
    public Mailbox Mailbox { get; set; } = null!;
    public long UserId { get; set; }
    public User User { get; set; } = null!;
    public bool CanSend { get; set; }

    /// <summary>
    ///   When set, the user wants notifications about new inbox emails received after this time.
    /// </summary>
    public DateTime? NotifyNewMailSince { get; set; }

    /// <summary>
    ///   The highest mailbox message ID that has already been checked for new email notifications for this user.
    /// </summary>
    public long NotifiedMessageId { get; set; }
}
