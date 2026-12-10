namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   A single raw request log entry fetched from the CDN. These are only kept for a limited time and are aggregated
///   to the various statistics tables daily.
/// </summary>
[Index(nameof(PullZoneId), nameof(Timestamp))]
[Index(nameof(TokenHash))]
public class CdnRequestLog
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public Guid RequestId { get; set; }

    public long PullZoneId { get; set; }

    public DateTime Timestamp { get; set; }

    public int StatusCode { get; set; }

    [MaxLength(AppInfo.MaxCdnCacheStatusLength)]
    public string? CacheStatus { get; set; }

    public long BytesSent { get; set; }

    /// <summary>
    ///   Decoded path without the query string
    /// </summary>
    [MaxLength(AppInfo.MaxCdnPathLength)]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    ///   Hash of the download token used in the request (only for download zones)
    /// </summary>
    [MaxLength(AppInfo.CdnTokenHashLength)]
    public string? TokenHash { get; set; }

    /// <summary>
    ///   When the used download token expires
    /// </summary>
    public DateTime? TokenExpires { get; set; }

    /// <summary>
    ///   Referrer without the query string, null if there was no referrer
    /// </summary>
    [MaxLength(AppInfo.MaxCdnReferrerLength)]
    public string? Referrer { get; set; }

    [MaxLength(8)]
    public string? CountryCode { get; set; }

    public int? Asn { get; set; }

    [MaxLength(AppInfo.MaxCdnJa4Length)]
    public string? Ja4 { get; set; }

    /// <summary>
    ///   Anonymized IP address (/24 or /64). Only stored for download zones where it is needed for abuse
    ///   detection. For website zones only the salted <see cref="VisitorHash"/> is stored.
    /// </summary>
    [MaxLength(AppInfo.MaxCdnIpPrefixLength)]
    public string? IpPrefix { get; set; }

    /// <summary>
    ///   Salted (with a daily changing salt) hash identifying a single visitor during one day
    /// </summary>
    [MaxLength(AppInfo.CdnVisitorHashLength)]
    public byte[] VisitorHash { get; set; } = [];

    public long UserAgentId { get; set; }

    public CdnUserAgent UserAgent { get; set; } = null!;

    public CdnRequestKind Kind { get; set; }

    /// <summary>
    ///   Client type based on the user agent. Behaviour based bot detection is done only when aggregating.
    /// </summary>
    public CdnClientType ClientType { get; set; }
}
