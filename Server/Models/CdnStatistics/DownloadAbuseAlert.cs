namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System;
using System.ComponentModel.DataAnnotations;
using Interfaces;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models;
using Shared.Models.Enums;

/// <summary>
///   A download token that has been detected as potentially abused (for example a temporary download link that was
///   shared with other people)
/// </summary>
[Index(nameof(TokenHash), IsUnique = true)]
[Index(nameof(CreatedAt))]
[Index(nameof(Acknowledged))]
public class DownloadAbuseAlert : BaseModel, IDTOCreator<DownloadAbuseAlertDTO>
{
    [MaxLength(AppInfo.CdnTokenHashLength)]
    public string TokenHash { get; set; } = string.Empty;

    public long PullZoneId { get; set; }

    [MaxLength(AppInfo.MaxCdnPathLength)]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    ///   User the token was issued to (if known and if the download was made while logged in)
    /// </summary>
    public long? UserId { get; set; }

    public User? User { get; set; }

    /// <summary>
    ///   The anonymized IP address the download link was originally given to (if known)
    /// </summary>
    [MaxLength(AppInfo.MaxCdnIpPrefixLength)]
    public string? IssuedToAddress { get; set; }

    public DateTime? IssuedAt { get; set; }

    public DateTime? TokenExpires { get; set; }

    public long? FileSize { get; set; }

    [AllowSortingBy]
    public DownloadAbuseReason Reasons { get; set; }

    /// <summary>
    ///   Estimated number of complete downloads of the file (based on sent bytes)
    /// </summary>
    [AllowSortingBy]
    public double EstimatedDownloads { get; set; }

    [AllowSortingBy]
    public int Requests { get; set; }

    public long BytesSent { get; set; }

    [AllowSortingBy]
    public int DistinctAddresses { get; set; }

    [AllowSortingBy]
    public int DistinctNetworks { get; set; }

    public int DistinctCountries { get; set; }

    /// <summary>
    ///   How many requests were made with the token after it had already expired
    /// </summary>
    public int ExpiredUses { get; set; }

    /// <summary>
    ///   Comma separated list of the seen (anonymized) addresses (truncated)
    /// </summary>
    [MaxLength(1000)]
    public string Addresses { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Countries { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string Networks { get; set; } = string.Empty;

    public DateTime FirstSeen { get; set; }

    [AllowSortingBy]
    public DateTime LastSeen { get; set; }

    [AllowSortingBy]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [AllowSortingBy]
    public bool Acknowledged { get; set; }

    public long? AcknowledgedById { get; set; }

    public User? AcknowledgedBy { get; set; }

    public DateTime? AcknowledgedAt { get; set; }

    public DownloadAbuseAlertDTO GetDTO()
    {
        return new DownloadAbuseAlertDTO
        {
            Id = Id,
            PullZoneId = PullZoneId,
            Path = Path,
            UserId = UserId,
            UserName = User?.UserName,
            IssuedToAddress = IssuedToAddress,
            IssuedAt = IssuedAt,
            TokenExpires = TokenExpires,
            FileSize = FileSize,
            Reasons = Reasons,
            EstimatedDownloads = EstimatedDownloads,
            Requests = Requests,
            BytesSent = BytesSent,
            DistinctAddresses = DistinctAddresses,
            DistinctNetworks = DistinctNetworks,
            DistinctCountries = DistinctCountries,
            ExpiredUses = ExpiredUses,
            Addresses = Addresses,
            Countries = Countries,
            Networks = Networks,
            FirstSeen = FirstSeen,
            LastSeen = LastSeen,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            Acknowledged = Acknowledged,
            AcknowledgedById = AcknowledgedById,
            AcknowledgedAt = AcknowledgedAt,
        };
    }
}
