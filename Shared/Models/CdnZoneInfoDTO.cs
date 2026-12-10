namespace RevolutionaryWebApp.Shared.Models;

using System;
using Enums;

/// <summary>
///   Info about a monitored CDN pull zone and the status of fetching its logs
/// </summary>
public class CdnZoneInfoDTO
{
    /// <summary>
    ///   Special zone ID that can be used in the statistics API to get the combined statistics of all website
    ///   zones (for example the main site and the wiki)
    /// </summary>
    public const long AllWebsiteZonesId = 0;

    public long PullZoneId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>
    ///   Primary host of the zone (or the name if no hosts are configured)
    /// </summary>
    public string Host { get; set; } = string.Empty;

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
