namespace RevolutionaryWebApp.Server.Models.Mailboxes;

using System;
using Microsoft.EntityFrameworkCore;

[PrimaryKey(nameof(UserId), nameof(Day))]
[Index(nameof(Day))]
public class MailboxSendQuota
{
    public long UserId { get; set; }
    public DateOnly Day { get; set; }
    public int Count { get; set; }
}
