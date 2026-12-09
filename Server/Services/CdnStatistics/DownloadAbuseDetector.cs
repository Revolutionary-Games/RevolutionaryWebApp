namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;
using System.Linq;
using Shared.Models.Enums;

/// <summary>
///   Rules for detecting download token abuse
/// </summary>
public static class DownloadAbuseDetector
{
    /// <summary>
    ///   Bunny's sent bytes include the response headers, so this is subtracted per request to not overestimate
    ///   the download count of small files
    /// </summary>
    public const long EstimatedHeaderBytes = 600;

    /// <summary>
    ///   Estimates how many times the file was completely downloaded. Download managers and the launcher may use
    ///   range requests so this is based on the total sent bytes rather than request counts.
    /// </summary>
    /// <param name="usage">The usage data</param>
    /// <param name="fileSize">Size of the file if known</param>
    /// <returns>Estimated download count</returns>
    public static double EstimateDownloads(DownloadTokenUsage usage, long? fileSize)
    {
        double estimate;

        if (fileSize is > 0)
        {
            var bytes = Math.Max(0, usage.BytesSent - usage.Requests * EstimatedHeaderBytes);
            estimate = (double)bytes / fileSize.Value;
        }
        else if (usage.LargestFullResponse is > 0)
        {
            // The largest response includes the headers as well, so the sent bytes are not adjusted here
            estimate = (double)usage.BytesSent / usage.LargestFullResponse.Value;
        }
        else
        {
            return usage.FullResponses;
        }

        // Can't have more downloads than there were requests
        return Math.Min(estimate, usage.Requests);
    }

    /// <summary>
    ///   Counts distinct addresses so that a single dual-stack client (one IPv4 and one IPv6 address) only counts
    ///   once. IPv4 and IPv6 addresses are counted separately and the higher count is used.
    /// </summary>
    public static int CountDistinctAddresses(IEnumerable<string> addresses)
    {
        int ipv4 = 0;
        int ipv6 = 0;

        foreach (var address in addresses.Distinct())
        {
            if (address.Contains(':'))
            {
                ++ipv6;
            }
            else
            {
                ++ipv4;
            }
        }

        return Math.Max(ipv4, ipv6);
    }

    public static DownloadAbuseReason Evaluate(DownloadTokenUsage usage, long? fileSize,
        DownloadAbuseSettings settings, out double estimatedDownloads)
    {
        var reasons = DownloadAbuseReason.None;

        estimatedDownloads = EstimateDownloads(usage, fileSize);

        if (Math.Round(estimatedDownloads) > settings.MaxDownloads)
            reasons |= DownloadAbuseReason.TooManyDownloads;

        if (CountDistinctAddresses(usage.Addresses) > settings.MaxAddresses)
            reasons |= DownloadAbuseReason.TooManyAddresses;

        if (usage.Networks.Count > settings.MaxNetworks)
            reasons |= DownloadAbuseReason.TooManyNetworks;

        if (usage.ExpiredUses > settings.MaxExpiredUses)
            reasons |= DownloadAbuseReason.UsedAfterExpiry;

        return reasons;
    }
}
