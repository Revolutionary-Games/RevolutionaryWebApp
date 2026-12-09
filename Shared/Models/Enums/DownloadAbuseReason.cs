namespace RevolutionaryWebApp.Shared.Models.Enums;

using System;

/// <summary>
///   Reasons why a download token was flagged as potentially abused
/// </summary>
[Flags]
public enum DownloadAbuseReason
{
    None = 0,

    /// <summary>
    ///   The file was downloaded too many times with a single token
    /// </summary>
    TooManyDownloads = 1,

    /// <summary>
    ///   The token was used from too many different (partially anonymized) IP addresses
    /// </summary>
    TooManyAddresses = 2,

    /// <summary>
    ///   The token was used from too many different networks
    /// </summary>
    TooManyNetworks = 4,

    /// <summary>
    ///   The token was attempted to be used many times after it expired
    /// </summary>
    UsedAfterExpiry = 8,
}
