namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

/// <summary>
///   Aggregated statistics of a single CDN pull zone for a single month. Kept forever.
/// </summary>
[Index(nameof(PullZoneId), nameof(Month), IsUnique = true)]
public class WebsiteMonthlyStats : WebsiteStatsCounters
{
    [Key]
    public long Id { get; set; }

    /// <summary>
    ///   The first day of the month these statistics are for
    /// </summary>
    public DateOnly Month { get; set; }

    /// <summary>
    ///   How many days of data are included (a month can be incomplete)
    /// </summary>
    public int Days { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
