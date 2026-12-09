namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using Shared.Models.Enums;

/// <summary>
///   The data of a single raw request needed for aggregating statistics
/// </summary>
public record CdnAggregationRow(DateTime Timestamp, int StatusCode, string? CacheStatus, long BytesSent,
    string Path, string? Referrer, string? CountryCode, int? Asn, string? Ja4, byte[] VisitorHash,
    long UserAgentId, CdnRequestKind Kind, CdnClientType ClientType);
