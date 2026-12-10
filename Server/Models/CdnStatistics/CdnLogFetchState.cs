namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   Tracks how far the request logs of a single CDN pull zone have been fetched
/// </summary>
public class CdnLogFetchState
{
    public CdnLogFetchState(long pullZoneId)
    {
        PullZoneId = pullZoneId;
    }

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public long PullZoneId { get; set; }

    public CdnZoneType ZoneType { get; set; }

    /// <summary>
    ///   All logs before this point in time have been fetched
    /// </summary>
    public DateTime FetchedUntil { get; set; }

    public DateTime? LastSuccessAt { get; set; }

    public DateTime? LastErrorAt { get; set; }

    [MaxLength(AppInfo.MaxCdnLogFetchErrorLength)]
    public string? LastError { get; set; }

    /// <summary>
    ///   Total number of (new) log entries stored for this zone
    /// </summary>
    public long TotalFetchedRequests { get; set; }
}
