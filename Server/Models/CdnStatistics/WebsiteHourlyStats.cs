namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

/// <summary>
///   Per hour statistics for drawing more detailed graphs
/// </summary>
[Index(nameof(PullZoneId), nameof(Hour), IsUnique = true)]
[Index(nameof(Hour))]
public class WebsiteHourlyStats
{
    [Key]
    public long Id { get; set; }

    public long PullZoneId { get; set; }

    /// <summary>
    ///   Start of the hour (UTC)
    /// </summary>
    public DateTime Hour { get; set; }

    public long Requests { get; set; }

    public long BytesSent { get; set; }

    public long PageViews { get; set; }

    /// <summary>
    ///   Unique human visitors (with at least one page view) during this hour
    /// </summary>
    public long Visitors { get; set; }

    public long BotRequests { get; set; }
}
