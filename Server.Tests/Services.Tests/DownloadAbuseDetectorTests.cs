namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using Server.Services.CdnStatistics;
using Shared.Models.Enums;
using Xunit;

public class DownloadAbuseDetectorTests
{
    private const long FileSize = 100_000_000;

    private readonly DownloadAbuseSettings settings = new();

    [Fact]
    public void SingleNormalDownload_IsNotFlagged()
    {
        var usage = CreateUsage(1, FileSize + 600, "1.2.3.0");

        var reasons = DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out var estimated);

        Assert.Equal(DownloadAbuseReason.None, reasons);
        Assert.Equal(1, estimated, 2);
    }

    [Fact]
    public void RangeRequests_AreCountedByBytes()
    {
        // A download manager splitting one download into 20 range requests
        var usage = CreateUsage(20, FileSize + 20 * 600, "1.2.3.0");

        var reasons = DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out var estimated);

        Assert.Equal(DownloadAbuseReason.None, reasons);
        Assert.Equal(1, estimated, 2);
    }

    [Fact]
    public void TooManyDownloads_IsFlagged()
    {
        var usage = CreateUsage(6, 6 * (FileSize + 600), "1.2.3.0");
        Assert.Equal(DownloadAbuseReason.TooManyDownloads,
            DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out var estimated));
        Assert.Equal(6, estimated, 2);

        // Exactly the limit is fine
        usage = CreateUsage(5, 5 * (FileSize + 600), "1.2.3.0");
        Assert.Equal(DownloadAbuseReason.None, DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));
    }

    [Fact]
    public void UnknownFileSize_UsesLargestFullResponse()
    {
        var usage = CreateUsage(7, 7 * 1000L, "1.2.3.0");
        usage.FullResponses = 7;
        usage.LargestFullResponse = 1000;

        DownloadAbuseDetector.Evaluate(usage, null, settings, out var estimated);
        Assert.True(estimated > 5);

        // And without even that the full response count is used
        usage.LargestFullResponse = null;
        Assert.Equal(7, DownloadAbuseDetector.EstimateDownloads(usage, null));
    }

    [Fact]
    public void DualStackClient_CountsAsOneAddress()
    {
        Assert.Equal(1, DownloadAbuseDetector.CountDistinctAddresses(["1.2.3.0", "2001:db8:1:2::"]));
        Assert.Equal(2, DownloadAbuseDetector.CountDistinctAddresses(["1.2.3.0", "1.2.4.0", "2001:db8:1:2::"]));
        Assert.Equal(0, DownloadAbuseDetector.CountDistinctAddresses([]));
    }

    [Fact]
    public void TooManyAddresses_IsFlagged()
    {
        var usage = CreateUsage(3, FileSize, "1.2.3.0", "1.2.4.0", "1.2.5.0");
        Assert.Equal(DownloadAbuseReason.None, DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));

        usage.Addresses.Add("5.6.7.0");
        Assert.Equal(DownloadAbuseReason.TooManyAddresses,
            DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));
    }

    [Fact]
    public void TooManyNetworks_IsFlagged()
    {
        var usage = CreateUsage(1, FileSize, "1.2.3.0");
        usage.Networks.Add(1);
        usage.Networks.Add(2);
        Assert.Equal(DownloadAbuseReason.None, DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));

        usage.Networks.Add(3);
        Assert.Equal(DownloadAbuseReason.TooManyNetworks,
            DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));
    }

    [Fact]
    public void FewRetriesAfterExpiry_AreAllowed()
    {
        var usage = CreateUsage(1, FileSize, "1.2.3.0");
        usage.ExpiredUses = 5;
        Assert.Equal(DownloadAbuseReason.None, DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));

        usage.ExpiredUses = 6;
        Assert.Equal(DownloadAbuseReason.UsedAfterExpiry,
            DownloadAbuseDetector.Evaluate(usage, FileSize, settings, out _));
    }

    private static DownloadTokenUsage CreateUsage(int requests, long bytes, params string[] addresses)
    {
        var usage = new DownloadTokenUsage("hash")
        {
            Requests = requests,
            BytesSent = bytes,
        };

        foreach (var address in addresses)
            usage.Addresses.Add(address);

        return usage;
    }
}
