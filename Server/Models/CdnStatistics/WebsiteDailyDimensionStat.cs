namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   One entry in a top list (like most popular pages) for a single day. Only the top entries are stored per day.
/// </summary>
[Index(nameof(PullZoneId), nameof(Date), nameof(Dimension), nameof(Key), IsUnique = true)]
[Index(nameof(Date))]
public class WebsiteDailyDimensionStat
{
    [Key]
    public long Id { get; set; }

    public long PullZoneId { get; set; }

    public DateOnly Date { get; set; }

    public WebsiteStatDimension Dimension { get; set; }

    [MaxLength(AppInfo.MaxCdnDimensionKeyLength)]
    public string Key { get; set; } = string.Empty;

    /// <summary>
    ///   Number of page views or requests (depending on the dimension)
    /// </summary>
    public long Count { get; set; }

    /// <summary>
    ///   Number of unique visitors
    /// </summary>
    public long Visitors { get; set; }
}
