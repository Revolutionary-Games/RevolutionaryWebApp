namespace RevolutionaryWebApp.Server.Models;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Mailboxes;
using Microsoft.EntityFrameworkCore;

/// <summary>
///   Represents an inbound mailbox configuration stored in the database.
///   A system default mailbox (NotificationsReply) is seeded with Id = 1 and no explicit credentials.
/// </summary>
[Index(nameof(NormalizedAddress), IsUnique = true)]
public class Mailbox : BaseModel
{
    public Mailbox(string name)
    {
        Name = name;
    }

    /// <summary>
    ///   Human-readable identifier for the mailbox (e.g. NotificationsReply).
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    ///   Optional username for mailbox authentication. Null for the system default mailbox that uses app configuration.
    /// </summary>
    [MaxLength(500)]
    public string? Username { get; set; }

    /// <summary>
    ///   Optional password for mailbox authentication. Null for the system default mailbox that uses app configuration.
    /// </summary>
    [MaxLength(500)]
    [JsonIgnore]
    public string? Password { get; set; }

    /// <summary>
    ///   If true, this mailbox is ignored by fetching jobs.
    /// </summary>
    public bool Disabled { get; set; }

    /// <summary>
    ///   The last time old messages were cleaned up (e.g. deleting messages older than a year).
    ///   Used to ensure clean-up runs at most once per day.
    /// </summary>
    public DateTime? LastCleanUtc { get; set; }

    /// <summary>
    ///   Timestamp of the last time the inbox was read (e.g. last polling time).
    /// </summary>
    public DateTime? LastReadEmailUtc { get; set; }

    /// <summary>
    ///   Timestamp of the last time a new message was received (as detected by the fetch job).
    /// </summary>
    public DateTime? LastReceivedEmailUtc { get; set; }

    [MaxLength(254)]
    public string? Address { get; set; }

    [MaxLength(254)]
    public string? NormalizedAddress { get; set; }

    [JsonIgnore]
    public string? ProtectedPassword { get; set; }

    [MaxLength(253)]
    public string? ImapHost { get; set; }

    public int? ImapPort { get; set; }

    public bool SendingEnabled { get; set; }

    [MaxLength(253)]
    public string? SmtpHost { get; set; }

    public int? SmtpPort { get; set; }

    public bool Archived { get; set; }

    [ConcurrencyCheck]
    public Guid Version { get; set; }

    /// <summary>
    ///   The namespace for cached IMAP data. Changing the address or IMAP endpoint invalidates old UIDs.
    /// </summary>
    public Guid SourceId { get; set; }

    public ICollection<MailboxGrant> Grants { get; set; } = new List<MailboxGrant>();
}
