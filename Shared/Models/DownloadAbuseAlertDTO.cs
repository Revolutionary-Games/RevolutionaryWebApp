namespace RevolutionaryWebApp.Shared.Models;

using System;
using DevCenterCommunication.Models;
using Enums;

public class DownloadAbuseAlertDTO : ClientSideModel
{
    public long PullZoneId { get; set; }
    public string Path { get; set; } = string.Empty;
    public long? UserId { get; set; }
    public string? UserName { get; set; }
    public string? IssuedToAddress { get; set; }
    public DateTime? IssuedAt { get; set; }
    public DateTime? TokenExpires { get; set; }
    public long? FileSize { get; set; }
    public DownloadAbuseReason Reasons { get; set; }
    public double EstimatedDownloads { get; set; }
    public int Requests { get; set; }
    public long BytesSent { get; set; }
    public int DistinctAddresses { get; set; }
    public int DistinctNetworks { get; set; }
    public int DistinctCountries { get; set; }
    public int ExpiredUses { get; set; }
    public string Addresses { get; set; } = string.Empty;
    public string Countries { get; set; } = string.Empty;
    public string Networks { get; set; } = string.Empty;
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool Acknowledged { get; set; }
    public long? AcknowledgedById { get; set; }
    public DateTime? AcknowledgedAt { get; set; }
}
