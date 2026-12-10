namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   A user agent seen in the CDN logs. Stored separately as the same user agents are repeated a lot.
/// </summary>
[Index(nameof(Hash), IsUnique = true)]
public class CdnUserAgent
{
    [Key]
    public long Id { get; set; }

    /// <summary>
    ///   Hex encoded SHA256 of <see cref="UserAgent"/>
    /// </summary>
    [MaxLength(64)]
    public string Hash { get; set; } = string.Empty;

    [MaxLength(AppInfo.MaxCdnUserAgentLength)]
    public string UserAgent { get; set; } = string.Empty;

    public CdnClientType ClientType { get; set; }

    /// <summary>
    ///   Browser or bot name
    /// </summary>
    [MaxLength(100)]
    public string? Name { get; set; }

    public int? MajorVersion { get; set; }

    [MaxLength(100)]
    public string? OperatingSystem { get; set; }

    public CdnDeviceType DeviceType { get; set; }

    public DateTime FirstSeen { get; set; } = DateTime.UtcNow;

    public ICollection<CdnRequestLog> Requests { get; set; } = new HashSet<CdnRequestLog>();
}
