namespace RevolutionaryWebApp.Server.Models.Mailboxes;

using Microsoft.EntityFrameworkCore;

[PrimaryKey(nameof(MailboxId), nameof(UserId))]
public class MailboxGrant
{
    public long MailboxId { get; set; }
    public Mailbox Mailbox { get; set; } = null!;
    public long UserId { get; set; }
    public User User { get; set; } = null!;
    public bool CanSend { get; set; }
}
