namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

/// <summary>
///   Aggregated statistics of a single CDN pull zone for a single UTC day
/// </summary>
[Index(nameof(PullZoneId), nameof(Date), IsUnique = true)]
[Index(nameof(Date))]
public class WebsiteDailyStats : WebsiteStatsCounters
{
    [Key]
    public long Id { get; set; }

    public DateOnly Date { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
