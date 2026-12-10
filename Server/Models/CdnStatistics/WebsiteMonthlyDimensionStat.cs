namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   Monthly top list entry, kept forever
/// </summary>
[Index(nameof(PullZoneId), nameof(Month), nameof(Dimension), nameof(Key), IsUnique = true)]
public class WebsiteMonthlyDimensionStat
{
    [Key]
    public long Id { get; set; }

    public long PullZoneId { get; set; }

    public DateOnly Month { get; set; }

    public WebsiteStatDimension Dimension { get; set; }

    [MaxLength(AppInfo.MaxCdnDimensionKeyLength)]
    public string Key { get; set; } = string.Empty;

    public long Count { get; set; }

    /// <summary>
    ///   Sum of daily unique visitors
    /// </summary>
    public long Visitors { get; set; }
}
