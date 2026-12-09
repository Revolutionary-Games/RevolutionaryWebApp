namespace RevolutionaryWebApp.Shared.Models;

using System;
using Enums;

/// <summary>
///   Info about a monitored CDN pull zone and the status of fetching its logs
/// </summary>
public class CdnZoneInfoDTO
{
    public long PullZoneId { get; set; }

    public string Name { get; set; } = string.Empty;

    public CdnZoneType ZoneType { get; set; }

    public DateTime? FetchedUntil { get; set; }

    public DateTime? LastSuccessAt { get; set; }

    public DateTime? LastErrorAt { get; set; }

    /// <summary>
    ///   Only sent to admins
    /// </summary>
    public string? LastError { get; set; }

    public long TotalFetchedRequests { get; set; }

    public DateOnly? LatestAggregatedDay { get; set; }
}
