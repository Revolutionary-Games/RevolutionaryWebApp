namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;

/// <summary>
///   A single request log entry as returned by the Bunny logging API
/// </summary>
public class BunnyLogEntry
{
    public DateTimeOffset Timestamp { get; set; }
    public long PullZoneId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public string? CacheStatus { get; set; }
    public int StatusCode { get; set; }
    public long BytesSent { get; set; }
    public string? RemoteIp { get; set; }
    public string? CountryCode { get; set; }
    public string? EdgeLocation { get; set; }
    public string? Scheme { get; set; }
    public string? Host { get; set; }
    public string? Path { get; set; }
    public string? Url { get; set; }
    public string? UserAgent { get; set; }
    public string? Referer { get; set; }
    public string? Ja4Fingerprint { get; set; }
    public int? Asn { get; set; }
    public string? AsnOrganization { get; set; }
}

public class BunnyLogResponse
{
    public List<BunnyLogEntry>? Data { get; set; }

    public BunnyLogPagination? Pagination { get; set; }
}

public class BunnyLogPagination
{
    public int Offset { get; set; }
    public int Limit { get; set; }
    public int Returned { get; set; }
    public bool HasMore { get; set; }
}
