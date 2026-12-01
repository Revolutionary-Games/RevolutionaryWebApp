namespace RevolutionaryWebApp.Server.Models.Mailboxes;

using System;
using Microsoft.EntityFrameworkCore;
using Shared.Models.Enums;

[Index(nameof(MailboxId), nameof(SourceId))]
public class MailboxFolder : BaseModel
{
    public long MailboxId { get; set; }
    public Mailbox Mailbox { get; set; } = null!;

    public Guid SourceId { get; set; }

    public string Name { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public char? Delimiter { get; set; }
    public MailboxFolderKind Kind { get; set; }
    public bool Selectable { get; set; }
    public long UidValidity { get; set; }
    public long? SyncedUidNext { get; set; }
    public decimal SyncedModSeq { get; set; }
    public int SyncedCount { get; set; }
}
