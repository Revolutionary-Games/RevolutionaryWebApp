namespace RevolutionaryWebApp.Server.Models.Mailboxes;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared.Models.Enums;

[Index(nameof(FolderId), nameof(Uid), IsUnique = true)]
[Index(nameof(FolderId), nameof(ReceivedAt), nameof(Id))]
public class MailboxMessage : BaseModel
{
    public long FolderId { get; set; }
    public MailboxFolder Folder { get; set; } = null!;
    public long Uid { get; set; }

    [MaxLength(1000)]
    public string Subject { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string Sender { get; set; } = string.Empty;

    public DateTime ReceivedAt { get; set; }
    public long SizeBytes { get; set; }
    public bool IsRead { get; set; }
    public bool RemoteDeleted { get; set; }
    public bool ReadSyncPending { get; set; }
    public MailboxFolderKind? PendingMove { get; set; }

    /// <summary>
    ///   Explicit destination folder for <see cref="PendingMove"/>. When null the default folder of the pending
    ///   move kind is used.
    /// </summary>
    public long? PendingMoveFolderId { get; set; }

    public MailboxFolder? PendingMoveFolder { get; set; }

    public string? MoveError { get; set; }
    public byte[]? Mime { get; set; }
}
