namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;

/// <summary>
///   Usage of a single download token collected from the CDN logs
/// </summary>
public class DownloadTokenUsage
{
    public DownloadTokenUsage(string tokenHash)
    {
        TokenHash = tokenHash;
    }

    public string TokenHash { get; }

    public long PullZoneId { get; set; }

    public string Path { get; set; } = string.Empty;

    public int Requests { get; set; }

    public long BytesSent { get; set; }

    /// <summary>
    ///   Number of requests that got a full (200) response
    /// </summary>
    public int FullResponses { get; set; }

    /// <summary>
    ///   Size of the largest full response, used as a fallback for the file size
    /// </summary>
    public long? LargestFullResponse { get; set; }

    public int ExpiredUses { get; set; }

    public DateTime FirstSeen { get; set; }

    public DateTime LastSeen { get; set; }

    public DateTime? TokenExpires { get; set; }

    public HashSet<string> Addresses { get; } = new();

    public HashSet<int> Networks { get; } = new();

    public HashSet<string> Countries { get; } = new();
}
