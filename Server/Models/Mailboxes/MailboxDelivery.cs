namespace RevolutionaryWebApp.Server.Models.Mailboxes;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared.Models.Enums;

[Index(nameof(Status), nameof(Id))]
[Index(nameof(MailboxId), nameof(SourceId), nameof(Status), nameof(SentAt))]
public class MailboxDelivery : BaseModel
{
    public long? MailboxId { get; set; }
    public Mailbox? Mailbox { get; set; }
    public Guid SourceId { get; set; }

    [MaxLength(254)]
    public string FromAddress { get; set; } = string.Empty;

    [MaxLength(254)]
    public string Recipient { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Subject { get; set; } = string.Empty;

    public long? RequestedById { get; set; }
    public User? RequestedBy { get; set; }
    public long? AttemptById { get; set; }
    public User? AttemptBy { get; set; }

    public bool RequiresGrant { get; set; }
    public bool IsTest { get; set; }
    public DateOnly QuotaDay { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? SubmissionStartedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? FailureSince { get; set; }
    public string? Error { get; set; }
    public MailboxDeliveryStatus Status { get; set; }
    public byte[] Mime { get; set; } = [];
}
