namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;

public class MailboxComposeForm
{
    public const int MaxAttachmentBytes = 10 * 1024 * 1024;
    public const int MaxAttachments = 10;
    public const int MaxBodyLength = 256 * 1024;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Recipient { get; set; } = string.Empty;

    [Required]
    [StringLength(500)]
    public string Subject { get; set; } = string.Empty;

    [StringLength(MaxBodyLength)]
    public string? Text { get; set; }

    [StringLength(MaxBodyLength)]
    public string? Html { get; set; }

    [Range(1, long.MaxValue)]
    public long? ReplyToMessageId { get; set; }
}
