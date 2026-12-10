namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pages;

/// <summary>
///   How many times a CMS page was viewed on a day. Calculated by matching page view paths to page permalinks
///   after the daily aggregation.
/// </summary>
[Index(nameof(VersionedPageId), nameof(PullZoneId), nameof(Date), IsUnique = true)]
[Index(nameof(Date))]
public class PageDailyViews
{
    [Key]
    public long Id { get; set; }

    public long VersionedPageId { get; set; }

    public VersionedPage VersionedPage { get; set; } = null!;

    public long PullZoneId { get; set; }

    public DateOnly Date { get; set; }

    public long Views { get; set; }

    public long Visitors { get; set; }
}
