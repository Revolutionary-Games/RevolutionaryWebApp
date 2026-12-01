namespace RevolutionaryWebApp.Shared.Forms;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Models;

public class MailboxSettingsForm : IValidatableObject
{
    [Required]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Address { get; set; } = string.Empty;

    [Required]
    [StringLength(253)]
    public string ImapHost { get; set; } = string.Empty;

    [Range(1, 65535)]
    public int ImapPort { get; set; } = 993;

    [StringLength(500)]
    public string? Password { get; set; }

    public bool Active { get; set; } = true;

    public bool SendingEnabled { get; set; }

    [StringLength(253)]
    public string? SmtpHost { get; set; }

    [Range(1, 65535)]
    public int? SmtpPort { get; set; } = 587;

    public Guid Version { get; set; }

    [Required]
    public List<MailboxGrantDTO> Grants { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ImapHost == null! || Uri.CheckHostName(ImapHost.Trim()) == UriHostNameType.Unknown)
            yield return new ValidationResult("Enter a valid IMAP hostname or IP address.", [nameof(ImapHost)]);

        if (SendingEnabled)
        {
            if (Uri.CheckHostName(SmtpHost?.Trim()) == UriHostNameType.Unknown)
                yield return new ValidationResult("Enter a valid SMTP hostname or IP address.", [nameof(SmtpHost)]);

            if (SmtpPort == null)
                yield return new ValidationResult("Enter an SMTP port.", [nameof(SmtpPort)]);
        }

        if (Version == Guid.Empty && string.IsNullOrEmpty(Password))
            yield return new ValidationResult("Enter the mailbox password.", [nameof(Password)]);
    }
}
