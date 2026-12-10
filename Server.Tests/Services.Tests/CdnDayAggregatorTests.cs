namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using Server.Models.CdnStatistics;
using Server.Services.CdnStatistics;
using Shared.Models.Enums;
using Xunit;

public class CdnDayAggregatorTests
{
    private const long ChromeId = 1;
    private const long OldFirefoxId = 2;
    private const long BotId = 3;
    private const long ScriptId = 4;

    private static readonly DateTime Start = new(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);

    private readonly CdnLogSettings settings = CdnLogClassifierTests.CreateSettings();
    private readonly CdnLogClassifier classifier;

    private readonly Dictionary<long, CdnUserAgent> userAgents = new()
    {
        {
            ChromeId, new CdnUserAgent
            {
                Id = ChromeId, Name = "Chrome", MajorVersion = 158, OperatingSystem = "Windows",
                DeviceType = CdnDeviceType.Desktop, ClientType = CdnClientType.Browser,
            }
        },
        {
            OldFirefoxId, new CdnUserAgent
            {
                Id = OldFirefoxId, Name = "Firefox", MajorVersion = 10, OperatingSystem = "Linux",
                DeviceType = CdnDeviceType.Desktop, ClientType = CdnClientType.Browser,
            }
        },
        {
            BotId, new CdnUserAgent
            {
                Id = BotId, Name = "DomainMonitorBot", ClientType = CdnClientType.DeclaredBot,
            }
        },
        {
            ScriptId, new CdnUserAgent
            {
                Id = ScriptId, Name = "Thrive Scripts", ClientType = CdnClientType.Unknown,
            }
        },
    };

    private readonly Dictionary<int, string> networks = new() { { 55256, "Netskope Inc" } };

    public CdnDayAggregatorTests()
    {
        classifier = new CdnLogClassifier(settings);
    }

    [Fact]
    public void SingleVisitor_SessionIsCalculatedCorrectly()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        var visitor = Visitor(1);
        aggregator.Add(Page(visitor, 0, "/", "https://community.revolutionarygamesstudio.com/"));
        aggregator.Add(Asset(visitor, 1, "/fontawesome/webfonts/fa-solid-900.woff2"));
        aggregator.Add(Page(visitor, 60, "/news", "https://www.revolutionarygamesstudio.com/"));
        aggregator.Add(Asset(visitor, 61, "/generated/puBanner/2026-10-03"));
        aggregator.Add(Page(visitor, 300, "/progress-update-12-05-2026/",
            "https://www.revolutionarygamesstudio.com/news"));

        var result = aggregator.Finish();

        Assert.Equal(5, result.Counters.Requests);
        Assert.Equal(3, result.Counters.PageViews);
        Assert.Equal(1, result.Counters.Visitors);
        Assert.Equal(1, result.Counters.Sessions);
        Assert.Equal(0, result.Counters.BouncedSessions);
        Assert.Equal(300, result.Counters.TotalSessionSeconds);
        Assert.Equal(0, result.Counters.BotRequests);

        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.EntryPage]["/"].Count);
        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.ExitPage]["/progress-update-12-05-2026"].Count);

        // Referrals from the forum are shown as they come from a different site
        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.ReferrerHost]["community.revolutionarygamesstudio.com"]
            .Count);
        Assert.Equal(1,
            result.Dimensions[WebsiteStatDimension.ReferrerUrl]["https://community.revolutionarygamesstudio.com/"]
                .Count);

        Assert.Equal(3, result.Dimensions[WebsiteStatDimension.Browser]["Chrome"].Count);
        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.Browser]["Chrome"].Visitors);
        Assert.Equal(3, result.Dimensions[WebsiteStatDimension.Network]["Netskope Inc"].Count);
        Assert.Equal(3, result.Dimensions[WebsiteStatDimension.Country]["PT"].Count);
        Assert.Equal(3, result.Dimensions[WebsiteStatDimension.Page].Count);

        var hour = Assert.Single(result.Hours.Values);
        Assert.Equal(3, hour.PageViews);
        Assert.Equal(1, hour.Visitors);
        Assert.Equal(5, hour.Requests);
    }

    [Fact]
    public void LongPause_StartsNewSession()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        var visitor = Visitor(1);
        aggregator.Add(Page(visitor, 0, "/", "https://www.google.com/search?q=thrive"));
        aggregator.Add(Asset(visitor, 1, "/fontawesome/a.woff2"));
        aggregator.Add(Page(visitor, 3600, "/news", null));

        var result = aggregator.Finish();

        Assert.Equal(1, result.Counters.Visitors);
        Assert.Equal(2, result.Counters.Sessions);
        Assert.Equal(2, result.Counters.BouncedSessions);
        Assert.Equal(0, result.Counters.TotalSessionSeconds);

        var referrers = result.Dimensions[WebsiteStatDimension.ReferrerHost];
        Assert.Equal(1, referrers["www.google.com"].Count);
        Assert.Equal(1, referrers[CdnLogClassifier.DirectReferrer].Count);
        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.ReferrerUrl]["https://www.google.com/search?q=thrive"]
            .Count);

        Assert.Equal(2, result.Hours.Count);
    }

    [Fact]
    public void ReferrerFromOwnHost_IsInternal()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        var visitor = Visitor(1);
        aggregator.Add(Page(visitor, 0, "/", "https://www.revolutionarygamesstudio.com/news"));
        aggregator.Add(Asset(visitor, 1, "/fontawesome/a.woff2"));

        var result = aggregator.Finish();

        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.ReferrerHost][CdnLogClassifier.InternalReferrer]
            .Count);
        Assert.False(result.Dimensions.ContainsKey(WebsiteStatDimension.ReferrerUrl));
    }

    [Fact]
    public void MultipleVisitors_AreCountedSeparately()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        // Rows must be ordered by visitor
        aggregator.Add(Page(Visitor(1), 0, "/", null));
        aggregator.Add(Asset(Visitor(1), 1, "/fontawesome/a.woff2"));
        aggregator.Add(Page(Visitor(2), 0, "/", null));
        aggregator.Add(Asset(Visitor(2), 1, "/fontawesome/a.woff2"));

        var result = aggregator.Finish();

        Assert.Equal(2, result.Counters.Visitors);
        Assert.Equal(2, result.Counters.PageViews);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.Page]["/"].Count);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.Page]["/"].Visitors);
    }

    [Fact]
    public void DeclaredBot_IsNotCountedAsVisitor()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        aggregator.Add(Page(Visitor(1), 0, "/", null, BotId, CdnClientType.DeclaredBot));
        aggregator.Add(NotFound(Visitor(1), 1, "/wp-admin", null, BotId, CdnClientType.DeclaredBot));

        var result = aggregator.Finish();

        Assert.Equal(0, result.Counters.Visitors);
        Assert.Equal(0, result.Counters.PageViews);
        Assert.Equal(1, result.Counters.BotVisitors);
        Assert.Equal(2, result.Counters.BotRequests);
        Assert.Equal(1, result.Counters.BotPageViews);
        Assert.Equal(1, result.Counters.NotFoundRequests);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.Bot]["DomainMonitorBot"].Count);

        // Bot 404s are not reported as broken links
        Assert.False(result.Dimensions.ContainsKey(WebsiteStatDimension.NotFoundPath));
    }

    [Fact]
    public void HumanNotFound_IsReportedWithReferrer()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        aggregator.Add(Page(Visitor(1), 0, "/", null));
        aggregator.Add(Asset(Visitor(1), 1, "/fontawesome/a.woff2"));
        aggregator.Add(NotFound(Visitor(1), 2, "/missing-page", "https://www.revolutionarygamesstudio.com/"));

        var result = aggregator.Finish();

        Assert.Equal(1, result.Dimensions[WebsiteStatDimension.NotFoundPath]["/missing-page"].Count);
        Assert.Equal(1,
            result.Dimensions[WebsiteStatDimension.NotFoundReferrer]["https://www.revolutionarygamesstudio.com/"]
                .Count);
    }

    [Fact]
    public void OldBrowser_IsSuspectedBot()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        aggregator.Add(Page(Visitor(1), 0, "/", null, OldFirefoxId));
        aggregator.Add(Asset(Visitor(1), 1, "/fontawesome/a.woff2", OldFirefoxId));

        var result = aggregator.Finish();

        Assert.Equal(0, result.Counters.Visitors);
        Assert.Equal(1, result.Counters.BotVisitors);
        Assert.Contains("(suspected) Firefox", result.Dimensions[WebsiteStatDimension.Bot].Keys);
    }

    [Fact]
    public void CrawlingWithoutAssets_IsSuspectedBot()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        for (int i = 0; i < settings.CrawlerPageViewsWithoutAssets; ++i)
            aggregator.Add(Page(Visitor(1), i, $"/page{i}", null));

        var result = aggregator.Finish();

        Assert.Equal(0, result.Counters.Visitors);
        Assert.Equal(1, result.Counters.BotVisitors);

        // But a single page view without assets (cached assets) is still a visitor
        aggregator = CreateAggregator(CdnZoneType.Website);
        aggregator.Add(Page(Visitor(1), 0, "/", null));
        Assert.Equal(1, aggregator.Finish().Counters.Visitors);
    }

    [Fact]
    public void SuspiciousFingerprint_IsSuspectedBot()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website, new HashSet<string> { "badja4" });

        aggregator.Add(Page(Visitor(1), 0, "/", null) with { Ja4 = "badja4" });
        aggregator.Add(Asset(Visitor(1), 1, "/fontawesome/a.woff2"));

        var result = aggregator.Finish();

        Assert.Equal(0, result.Counters.Visitors);
        Assert.Equal(1, result.Counters.BotVisitors);
    }

    [Fact]
    public void FeedReaders_AreCounted()
    {
        var aggregator = CreateAggregator(CdnZoneType.Website);

        aggregator.Add(Row(Visitor(1), 0, "/feed/", 200, CdnRequestKind.Feed, null, ScriptId,
            CdnClientType.Unknown));
        aggregator.Add(Row(Visitor(1), 600, "/feed/", 200, CdnRequestKind.Feed, null, ScriptId,
            CdnClientType.Unknown));

        var result = aggregator.Finish();

        Assert.Equal(2, result.Counters.FeedRequests);
        Assert.Equal(1, result.Counters.FeedReaders);
        Assert.Equal(0, result.Counters.Visitors);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.FeedClient]["Thrive Scripts"].Count);
    }

    [Fact]
    public void DownloadZone_CountsAllClients()
    {
        var aggregator = CreateAggregator(CdnZoneType.Download);

        aggregator.Add(Row(Visitor(1), 0, "/Precompiled/1/a.br", 200, CdnRequestKind.Download, null, ScriptId,
            CdnClientType.Unknown));
        aggregator.Add(Row(Visitor(1), 1, "/Precompiled/1/b.br", 206, CdnRequestKind.Download, null, ScriptId,
            CdnClientType.Unknown));
        aggregator.Add(Row(Visitor(2), 0, "/Precompiled/1/a.br", 200, CdnRequestKind.Download, null, ChromeId,
            CdnClientType.Browser));

        var result = aggregator.Finish();

        Assert.Equal(2, result.Counters.Visitors);
        Assert.Equal(2, result.Counters.Downloads);
        Assert.Equal(0, result.Counters.PageViews);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.Page]["/Precompiled/1/a.br"].Count);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.Page]["/Precompiled/1/a.br"].Visitors);
        Assert.Equal(2, result.Dimensions[WebsiteStatDimension.Browser]["Thrive Scripts"].Count);
    }

    [Fact]
    public void GetTop_OrdersByCount()
    {
        var result = new CdnAggregationResult();
        result.AddDimension(WebsiteStatDimension.Page, "/a", 1, 1);
        result.AddDimension(WebsiteStatDimension.Page, "/b", 5, 1);
        result.AddDimension(WebsiteStatDimension.Page, "/c", 3, 1);

        var top = new List<string>();
        foreach (var (key, _) in result.GetTop(WebsiteStatDimension.Page, 2))
            top.Add(key);

        Assert.Equal(["/b", "/c"], top);
        Assert.Empty(result.GetTop(WebsiteStatDimension.Country, 2));
    }

    private static byte[] Visitor(byte id)
    {
        var hash = new byte[16];
        hash[0] = id;
        return hash;
    }

    private static CdnAggregationRow Row(byte[] visitor, int seconds, string path, int status, CdnRequestKind kind,
        string? referrer, long userAgent = ChromeId, CdnClientType clientType = CdnClientType.Browser)
    {
        return new CdnAggregationRow(Start.AddSeconds(seconds), status, "HIT", 1000, path, referrer, "PT", 55256,
            "goodja4", visitor, userAgent, kind, clientType);
    }

    private static CdnAggregationRow Page(byte[] visitor, int seconds, string path, string? referrer,
        long userAgent = ChromeId, CdnClientType clientType = CdnClientType.Browser)
    {
        return Row(visitor, seconds, path, 200, CdnRequestKind.Page, referrer, userAgent, clientType);
    }

    private static CdnAggregationRow Asset(byte[] visitor, int seconds, string path, long userAgent = ChromeId)
    {
        return Row(visitor, seconds, path, 200, CdnRequestKind.Asset, null, userAgent);
    }

    private static CdnAggregationRow NotFound(byte[] visitor, int seconds, string path, string? referrer,
        long userAgent = ChromeId, CdnClientType clientType = CdnClientType.Browser)
    {
        return Row(visitor, seconds, path, 404, CdnRequestKind.NotFound, referrer, userAgent, clientType);
    }

    private CdnDayAggregator CreateAggregator(CdnZoneType zoneType, HashSet<string>? suspicious = null)
    {
        return new CdnDayAggregator(classifier, settings, zoneType, ["www.revolutionarygamesstudio.com"], userAgents,
            networks,
            suspicious ?? new HashSet<string>());
    }
}
