namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using Server.Services.CdnStatistics;
using Shared.Models.Enums;
using Xunit;

public class CdnLogClassifierTests
{
    private readonly CdnLogClassifier classifier = new(CreateSettings());

    public static CdnLogSettings CreateSettings()
    {
        return new CdnLogSettings
        {
            Enabled = true,
            OwnHosts = ["revolutionarygamesstudio.com"],
            AssetPathPrefixes = ["/generated/", "/fontawesome/", "/imageProxy/"],
            NonPagePathPrefixes = ["/wiki/search/suggestions"],
            FeedPaths = ["/feed"],
            MinimumBrowserVersions = new() { { "Chrome", 100 }, { "Firefox", 100 } },
            CrawlerPageViewsWithoutAssets = 5,
            SessionTimeoutMinutes = 30,
        };
    }

    [Fact]
    public void ParsePath_ExtractsDownloadToken()
    {
        var path = CdnLogClassifier.ParsePath(
            "/Precompiled/1/1%3AWindows%3ANone%3A26.br?token=RThikIs5XB-g9FGYMpEPCGhxRq-y1Euedpx-MbSMKyw" +
            "&expires=1796632729", out var tokenHash, out var expires);

        Assert.Equal("/Precompiled/1/1:Windows:None:26.br", path);
        Assert.Equal(CdnLogClassifier.HashToken("RThikIs5XB-g9FGYMpEPCGhxRq-y1Euedpx-MbSMKyw"), tokenHash);
        Assert.Equal(32, tokenHash!.Length);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796632729).UtcDateTime, expires);
    }

    [Fact]
    public void ParsePath_WithoutQueryHasNoToken()
    {
        var path = CdnLogClassifier.ParsePath("/progress-update-12-05-2026", out var tokenHash, out var expires);

        Assert.Equal("/progress-update-12-05-2026", path);
        Assert.Null(tokenHash);
        Assert.Null(expires);

        Assert.Equal("/", CdnLogClassifier.ParsePath(null, out _, out _));
    }

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.0")]
    [InlineData("1.2.3.0", "1.2.3.0")]
    [InlineData("0.0.0.0", null)]
    [InlineData("::", null)]
    [InlineData(null, null)]
    [InlineData("not an ip", null)]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::")]
    [InlineData("::ffff:1.2.3.4", "1.2.3.0")]
    public void GetIpPrefix_AnonymizesAddresses(string? address, string? expected)
    {
        Assert.Equal(expected, CdnLogClassifier.GetIpPrefix(address));
    }

    [Theory]
    [InlineData(CdnZoneType.Website, "/", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/news", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/news", 304, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/page.html", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/feed/", 200, CdnRequestKind.Feed)]
    [InlineData(CdnZoneType.Website, "/wiki/Main_Page", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/wiki/", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/wiki/Category:Organelles", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/wiki/search", 200, CdnRequestKind.Page)]
    [InlineData(CdnZoneType.Website, "/wiki/search/suggestions", 200, CdnRequestKind.Other)]
    [InlineData(CdnZoneType.Website, "/generated/puBanner/2026-10-03", 200, CdnRequestKind.Asset)]
    [InlineData(CdnZoneType.Website, "/fontawesome/webfonts/fa-solid-900.woff2", 200, CdnRequestKind.Asset)]
    [InlineData(CdnZoneType.Website, "/some/image.png", 200, CdnRequestKind.Asset)]
    [InlineData(CdnZoneType.Website, "/devblog/", 302, CdnRequestKind.Other)]
    [InlineData(CdnZoneType.Website, "/missing", 404, CdnRequestKind.NotFound)]
    [InlineData(CdnZoneType.Download, "/Precompiled/1/file.br", 200, CdnRequestKind.Download)]
    [InlineData(CdnZoneType.Download, "/Precompiled/1/file.br", 404, CdnRequestKind.NotFound)]
    public void ClassifyRequest_Works(CdnZoneType zoneType, string path, int status, CdnRequestKind expected)
    {
        Assert.Equal(expected, classifier.ClassifyRequest(zoneType, path, status));
    }

    [Theory]
    [InlineData("-", null)]
    [InlineData(null, null)]
    [InlineData("https://www.revolutionarygamesstudio.com/news", "https://www.revolutionarygamesstudio.com/news")]
    [InlineData("https://www.google.com/search?q=thrive+game", "https://www.google.com/search")]
    [InlineData("https://example.com/page#section", "https://example.com/page")]
    [InlineData("android-app://com.example?x=1", "android-app://com.example")]
    public void NormalizeReferrer_RemovesQuery(string? referrer, string? expected)
    {
        Assert.Equal(expected, CdnLogClassifier.NormalizeReferrer(referrer));
    }

    [Fact]
    public void IsOwnHost_UsesConfiguredHosts()
    {
        string[] mainSite = ["www.revolutionarygamesstudio.com"];
        string[] wiki = ["wiki.revolutionarygamesstudio.com"];

        // Globally configured own hosts are internal for all zones
        Assert.True(classifier.IsOwnHost("revolutionarygamesstudio.com", wiki));
        Assert.True(classifier.IsOwnHost("www.revolutionarygamesstudio.com", mainSite));

        // But the other sites are not internal (so that referrals between them are shown)
        Assert.False(classifier.IsOwnHost("www.revolutionarygamesstudio.com", wiki));
        Assert.False(classifier.IsOwnHost("community.revolutionarygamesstudio.com", mainSite));
        Assert.False(classifier.IsOwnHost("www.google.com", mainSite));
        Assert.False(classifier.IsOwnHost(null, mainSite));
        Assert.True(classifier.IsOwnHost("cdn.example.com", ["CDN.example.com"]));
    }

    [Fact]
    public void FindMismatchedFingerprints_DetectsSpoofedBrowsers()
    {
        var result = CdnLogClassifier.FindMismatchedFingerprints([
            ("chromium", "Chrome", "Windows"),
            ("chromium", "Edge", "Windows"),
            ("chromium", "Opera", "Linux"),
            ("spoofed", "Chrome", "Android"),
            ("spoofed", "Firefox", "Linux"),
            ("firefox", "Firefox", "Windows"),
            ("firefox", "Firefox", "Linux"),
            ("ios", "Firefox", "iOS"),
            ("ios", "Safari", "iOS"),
            ("ios", "Chrome", "iOS"),
        ]);

        Assert.Equal(["spoofed"], result);
    }

    [Fact]
    public void ComputeVisitorHash_IsStableAndSalted()
    {
        var salt1 = new byte[32];
        var salt2 = new byte[32];
        salt2[0] = 1;

        var hash1 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, "1.2.3.0", 5, "FI", "ja4", "agent");
        var hash2 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, "1.2.3.0", 6, "SE", "other", "agent");
        var hash3 = CdnLogClassifier.ComputeVisitorHash(salt2, 1, "1.2.3.0", 5, "FI", "ja4", "agent");
        var hash4 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, "1.2.4.0", 5, "FI", "ja4", "agent");
        var hash5 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, "1.2.3.0", 5, "FI", "ja4", "agent2");

        Assert.Equal(16, hash1.Length);

        // When the address is known, the network info doesn't matter
        Assert.Equal(hash1, hash2);
        Assert.NotEqual(hash1, hash3);
        Assert.NotEqual(hash1, hash4);
        Assert.NotEqual(hash1, hash5);

        // Fallback without an address uses the network info
        var fallback1 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, null, 5, "FI", "ja4", "agent");
        var fallback2 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, null, 5, "FI", "ja4", "agent");
        var fallback3 = CdnLogClassifier.ComputeVisitorHash(salt1, 1, null, 6, "FI", "ja4", "agent");
        Assert.Equal(fallback1, fallback2);
        Assert.NotEqual(fallback1, fallback3);
    }

    [Fact]
    public void ParseUserAgent_DetectsBrowsers()
    {
        var chrome = classifier.ParseUserAgent(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/158.0.0.0 Safari/537.36");

        Assert.Equal(CdnClientType.Browser, chrome.ClientType);
        Assert.Equal("Chrome", chrome.Name);
        Assert.Equal(158, chrome.MajorVersion);
        Assert.Equal(CdnDeviceType.Desktop, chrome.DeviceType);
        Assert.Equal(64, chrome.Hash.Length);

        var firefox = classifier.ParseUserAgent(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:161.0) Gecko/20100101 Firefox/161.0");
        Assert.Equal(CdnClientType.Browser, firefox.ClientType);
        Assert.Equal("Firefox", firefox.Name);
        Assert.Equal(161, firefox.MajorVersion);

        var mobile = classifier.ParseUserAgent(
            "Mozilla/5.0 (Linux; Android 12; SM-X906C Build/QP1A.190711.020; wv) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Version/4.0 Chrome/80.0.3987.119 Mobile Safari/537.36");
        Assert.Equal(CdnClientType.Browser, mobile.ClientType);
        Assert.Equal(CdnDeviceType.Mobile, mobile.DeviceType);
        Assert.True(classifier.IsTooOldBrowser(mobile.Name, mobile.MajorVersion));
        Assert.False(classifier.IsTooOldBrowser(chrome.Name, chrome.MajorVersion));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (compatible; DomainMonitorBot/2.0; homepage liveness check, one request per site " +
        "per month)", "DomainMonitorBot")]
    [InlineData("Hello from Palo Alto Networks, find out more about our scans in " +
        "https://docs-cortex.paloaltonetworks.com/r/1/Cortex-Xpanse/Scanning-activity", null)]
    [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", null)]
    [InlineData("curl/8.0.1", null)]
    public void ParseUserAgent_DetectsBots(string userAgent, string? expectedName)
    {
        var parsed = classifier.ParseUserAgent(userAgent);

        Assert.Equal(CdnClientType.DeclaredBot, parsed.ClientType);
        Assert.False(string.IsNullOrEmpty(parsed.Name));

        if (expectedName != null)
            Assert.Equal(expectedName, parsed.Name);
    }

    [Theory]
    [InlineData("ThriveDevCenter/3.8.0.0", "ThriveDevCenter")]
    [InlineData("Thrive Scripts", "Thrive Scripts")]
    [InlineData("-", "(empty)")]
    public void ParseUserAgent_OtherClientsAreUnknown(string userAgent, string expectedName)
    {
        var parsed = classifier.ParseUserAgent(userAgent);

        Assert.Equal(CdnClientType.Unknown, parsed.ClientType);
        Assert.Equal(expectedName, parsed.Name);
    }
}
