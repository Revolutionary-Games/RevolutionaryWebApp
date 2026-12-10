namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

/// <summary>
///   Random salt used to hash visitor identifiers for a single UTC day. Deleted soon after the day has passed so
///   that visitors can't be tracked across days.
/// </summary>
public class CdnVisitorSalt
{
    public CdnVisitorSalt(DateOnly date, byte[] salt)
    {
        Date = date;
        Salt = salt;
    }

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public DateOnly Date { get; set; }

    [MaxLength(64)]
    public byte[] Salt { get; set; }
}
