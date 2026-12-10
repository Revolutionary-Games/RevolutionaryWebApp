namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Server.Controllers;
using Server.Jobs;
using Server.Jobs.RegularlyScheduled;
using Server.Models;
using Server.Models.CdnStatistics;
using Server.Models.Pages;
using Server.Services;
using Server.Services.CdnStatistics;
using Services.Tests;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Pages;
using TestUtilities.Utilities;
using Xunit;
using Xunit.Abstractions;

/// <summary>
///   Tests the CDN statistics jobs against a real database to make sure all the queries work
/// </summary>
public sealed class CdnStatisticsRealDbTests : IClassFixture<RealUnitTestDatabaseFixture>
{
    private const long WebsiteZoneId = 2054886;
    private const long DownloadZoneId = 146721;
    private const long WikiZoneId = 3000001;

    private const string ChromeAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36";

    private const string FirefoxAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:161.0) Gecko/20100101 Firefox/161.0";

    private const string BotAgent = "Mozilla/5.0 (compatible; DomainMonitorBot/2.0; homepage liveness check)";

    private readonly RealUnitTestDatabaseFixture fixture;
    private readonly ITestOutputHelper output;

    public CdnStatisticsRealDbTests(RealUnitTestDatabaseFixture fixture, ITestOutputHelper output)
    {
        this.fixture = fixture;
        this.output = output;
    }

    [Fact]
    public async Task WebsiteLogs_AreFetchedAndAggregated()
    {
        var database = fixture.Database;
        await ClearCdnData(database);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var newsPage = new VersionedPage($"News {suffix}")
        {
            Type = PageType.NormalPage,
            Visibility = PageVisibility.Public,
            Permalink = $"news-{suffix}",
        };
        var post = new VersionedPage($"Post {suffix}")
        {
            Type = PageType.Post,
            Visibility = PageVisibility.Public,
            Permalink = $"progress-{suffix}",
        };
        await database.VersionedPages.AddRangeAsync(newsPage, post);
        await database.SaveChangesAsync();

        try
        {
            var settings = CreateSettings(new CdnZoneSettings
            {
                Id = WebsiteZoneId,
                Name = "www",
                Type = CdnZoneType.Website,
                Hosts = ["www.revolutionarygamesstudio.com"],
                PageMappings =
                [
                    new CdnPageMapping { BasePath = "/", PageTypes = [PageType.NormalPage, PageType.Post] },
                ],
            });
            var classifier = new CdnLogClassifier(settings);

            var day = DateTime.UtcNow.Date.AddDays(-1);
            var time = day.AddHours(8);

            var entries = new List<BunnyLogEntry>
            {
                // A human browsing a few pages
                Entry(WebsiteZoneId, time, "/", ChromeAgent, "81.2.3.4", "https://www.google.com/search?q=x"),
                Entry(WebsiteZoneId, time.AddSeconds(1), "/fontawesome/webfonts/fa-solid-900.woff2", ChromeAgent,
                    "81.2.3.4", "https://www.revolutionarygamesstudio.com/"),
                Entry(WebsiteZoneId, time.AddSeconds(30), $"/news-{suffix}", ChromeAgent, "81.2.3.4",
                    "https://www.revolutionarygamesstudio.com/"),
                Entry(WebsiteZoneId, time.AddSeconds(90), $"/progress-{suffix}/", ChromeAgent, "81.2.3.4",
                    "https://www.revolutionarygamesstudio.com/news"),

                // Another human with no IP info (fallback hashing)
                Entry(WebsiteZoneId, time.AddMinutes(5), $"/news-{suffix}", FirefoxAgent, "0.0.0.0",
                    "https://community.revolutionarygamesstudio.com/"),
                Entry(WebsiteZoneId, time.AddMinutes(5).AddSeconds(1), "/generated/puBanner/2026-10-03",
                    FirefoxAgent, "0.0.0.0", "https://www.revolutionarygamesstudio.com/news"),

                // A bot
                Entry(WebsiteZoneId, time.AddMinutes(10), "/", BotAgent, "90.1.1.1", "-"),
                Entry(WebsiteZoneId, time.AddMinutes(10).AddSeconds(1), "/wp-login.php", BotAgent, "90.1.1.1",
                    "-", 404),

                // Feed reader
                Entry(WebsiteZoneId, time.AddMinutes(20), "/feed/", "ThriveDevCenter/3.8.0.0", "::", "-"),
            };

            var fetchJob = CreateFetchJob(database, settings, classifier, entries);
            await fetchJob.Execute(CancellationToken.None);

            Assert.Equal(entries.Count, await database.CdnRequestLogs.CountAsync());
            Assert.Equal(4, await database.CdnUserAgents.CountAsync());
            Assert.True(await database.CdnVisitorSalts.AnyAsync());
            Assert.Null(await database.CdnRequestLogs.Where(r => r.IpPrefix != null).FirstOrDefaultAsync());

            // Fetching again doesn't create duplicates
            await CreateFetchJob(database, settings, classifier, entries).Execute(CancellationToken.None);
            Assert.Equal(entries.Count, await database.CdnRequestLogs.CountAsync());

            var state = await database.CdnLogFetchStates.AsNoTracking().FirstAsync(s => s.PullZoneId == WebsiteZoneId);
            Assert.Equal(entries.Count, state.TotalFetchedRequests);
            Assert.NotNull(state.LastSuccessAt);

            var aggregation = new CdnStatisticsAggregation(database, settings, classifier);
            var aggregateJob = new AggregateCDNDailyStatsJob(new XunitLogger<AggregateCDNDailyStatsJob>(output),
                database, settings, aggregation, Substitute.For<IBackgroundJobClient>());
            await aggregateJob.Execute(CancellationToken.None);

            var date = DateOnly.FromDateTime(day);
            var daily = await database.WebsiteDailyStats.AsNoTracking()
                .FirstAsync(s => s.PullZoneId == WebsiteZoneId && s.Date == date);

            Assert.Equal(entries.Count, daily.Requests);
            Assert.Equal(2, daily.Visitors);
            Assert.Equal(4, daily.PageViews);
            Assert.Equal(2, daily.Sessions);
            Assert.Equal(1, daily.BouncedSessions);
            Assert.Equal(1, daily.BotVisitors);
            Assert.Equal(1, daily.FeedReaders);
            Assert.Equal(1, daily.NotFoundRequests);

            // A client spoofing different browsers with the same TLS fingerprint is detected
            var spoofTime = time.AddHours(2);
            var spoofed = new List<BunnyLogEntry>
            {
                Entry(WebsiteZoneId, spoofTime, "/", ChromeAgent, "91.1.1.1", "-"),
                Entry(WebsiteZoneId, spoofTime.AddSeconds(1), "/fontawesome/a.woff2", ChromeAgent, "91.1.1.1", "-"),
                Entry(WebsiteZoneId, spoofTime.AddSeconds(2), "/", FirefoxAgent, "91.1.1.1", "-"),
                Entry(WebsiteZoneId, spoofTime.AddSeconds(3), "/fontawesome/a.woff2", FirefoxAgent, "91.1.1.1", "-"),
            };

            foreach (var entry in spoofed)
                entry.Ja4Fingerprint = "t13d311000_e8f1e7e78f70_1f22a2ca17c4";

            await CreateFetchJob(database, settings, classifier, spoofed).Execute(CancellationToken.None);
            await new AggregateCDNDailyStatsJob(new XunitLogger<AggregateCDNDailyStatsJob>(output), database,
                    settings, aggregation, Substitute.For<IBackgroundJobClient>())
                .AggregateDay(settings.Zones[0], DateOnly.FromDateTime(day), CancellationToken.None);

            daily = await database.WebsiteDailyStats.AsNoTracking()
                .FirstAsync(s => s.PullZoneId == WebsiteZoneId && s.Date == date);
            Assert.Equal(2, daily.Visitors);
            Assert.Equal(3, daily.BotVisitors);

            // Remove the extra data to not affect the following checks
            var spoofedIds = spoofed.Select(e => Guid.Parse(e.RequestId)).ToList();
            await database.CdnRequestLogs.Where(r => spoofedIds.Contains(r.RequestId)).ExecuteDeleteAsync();
            await aggregateJob.AggregateDay(settings.Zones[0], date, CancellationToken.None);

            Assert.True(await database.WebsiteHourlyStats.AnyAsync(h => h.PullZoneId == WebsiteZoneId));
            Assert.True(await database.WebsiteDailyDimensionStats.AnyAsync(d =>
                d.PullZoneId == WebsiteZoneId && d.Dimension == WebsiteStatDimension.ReferrerHost &&
                d.Key == "www.google.com"));

            var newsViews = await database.PageDailyViews.AsNoTracking()
                .FirstAsync(v => v.VersionedPageId == newsPage.Id);
            Assert.Equal(2, newsViews.Views);
            Assert.Equal(2, newsViews.Visitors);
            Assert.Equal(1, (await database.PageDailyViews.AsNoTracking()
                .FirstAsync(v => v.VersionedPageId == post.Id)).Views);

            var monthly = await database.WebsiteMonthlyStats.AsNoTracking()
                .FirstAsync(m => m.PullZoneId == WebsiteZoneId);
            Assert.Equal(1, monthly.Days);
            Assert.Equal(daily.PageViews, monthly.PageViews);
            Assert.True(await database.WebsiteMonthlyDimensionStats.AnyAsync(m => m.PullZoneId == WebsiteZoneId));

            // Re-aggregating replaces the data instead of duplicating it
            await aggregateJob.AggregateDay(settings.Zones[0], date, CancellationToken.None);
            Assert.Equal(1, await database.WebsiteDailyStats.CountAsync(s => s.PullZoneId == WebsiteZoneId));
            Assert.Equal(2, (await database.PageDailyViews.AsNoTracking()
                .FirstAsync(v => v.VersionedPageId == newsPage.Id)).Views);

            // And the API returns the data
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new WebsiteStatisticsController(
                new XunitLogger<WebsiteStatisticsController>(output), database, settings, aggregation, cache);

            var summary = (await controller.GetSummary(WebsiteZoneId, date, date)).Value;
            Assert.NotNull(summary);
            Assert.Equal(2, summary.Current.Visitors);
            Assert.True(summary.Hourly);
            Assert.Equal(24, summary.Series.Count);

            var top = (await controller.GetTop(WebsiteZoneId, WebsiteStatDimension.Page, date, date)).Value;
            Assert.NotNull(top);
            Assert.Equal($"/news-{suffix}", top[0].Key);
            Assert.Equal(2, top[0].Count);

            var pages = (await controller.GetPageViews(WebsiteZoneId, date, date)).Value;
            Assert.NotNull(pages);
            Assert.Equal(newsPage.Id, pages[0].PageId);

            var months = (await controller.GetMonthly(WebsiteZoneId)).Value;
            Assert.NotNull(months);
            Assert.Single(months);

            Assert.IsType<BadRequestObjectResult>((await controller.GetSummary(WebsiteZoneId, date, date.AddDays(-1)))
                .Result);
            Assert.IsType<NotFoundObjectResult>((await controller.GetSummary(12345, date, date)).Result);
        }
        finally
        {
            database.ChangeTracker.Clear();
            await database.PageDailyViews.Where(v => v.VersionedPageId == newsPage.Id || v.VersionedPageId == post.Id)
                .ExecuteDeleteAsync();
            await database.VersionedPages.Where(p => p.Id == newsPage.Id || p.Id == post.Id).ExecuteDeleteAsync();
            await ClearCdnData(database);
        }
    }

    /// <summary>
    ///   Many people can share the same (partially anonymized) address because of carrier grade NAT. Clients with
    ///   different user agents must be counted as separate visitors with separate sessions.
    /// </summary>
    [Fact]
    public async Task SharedAddress_DifferentUserAgents_AreSeparateVisitors()
    {
        var database = fixture.Database;
        await ClearCdnData(database);

        try
        {
            var settings = CreateSettings(new CdnZoneSettings
            {
                Id = WebsiteZoneId,
                Name = "www",
                Type = CdnZoneType.Website,
                Hosts = ["www.revolutionarygamesstudio.com"],
            });
            var classifier = new CdnLogClassifier(settings);

            var day = DateTime.UtcNow.Date.AddDays(-1);
            var time = day.AddHours(12);

            // A carrier grade NAT address shared by multiple people
            const string sharedAddress = "100.64.12.34";
            const string olderChrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                "(KHTML, like Gecko) Chrome/157.0.0.0 Safari/537.36";

            var entries = new List<BunnyLogEntry>();

            // The requests are interleaved in time like they would be in reality
            for (int i = 0; i < 3; ++i)
            {
                var offset = TimeSpan.FromMinutes(i * 2);
                entries.Add(Entry(WebsiteZoneId, time + offset, i == 0 ? "/" : $"/page{i}", ChromeAgent,
                    sharedAddress, "-"));
                entries.Add(Entry(WebsiteZoneId, time + offset + TimeSpan.FromSeconds(10), "/fontawesome/a.woff2",
                    ChromeAgent, sharedAddress, "-"));
                entries.Add(Entry(WebsiteZoneId, time + offset + TimeSpan.FromSeconds(20), "/", FirefoxAgent,
                    sharedAddress, "https://www.google.com/"));
                entries.Add(Entry(WebsiteZoneId, time + offset + TimeSpan.FromSeconds(21), "/fontawesome/a.woff2",
                    FirefoxAgent, sharedAddress, "-"));
            }

            entries.Add(Entry(WebsiteZoneId, time.AddMinutes(1), "/", olderChrome, sharedAddress, "-"));
            entries.Add(Entry(WebsiteZoneId, time.AddMinutes(1).AddSeconds(1), "/fontawesome/a.woff2", olderChrome,
                sharedAddress, "-"));

            await CreateFetchJob(database, settings, classifier, entries).Execute(CancellationToken.None);

            var distinctVisitors = await database.CdnRequestLogs.Select(r => r.VisitorHash).Distinct().CountAsync();
            Assert.Equal(3, distinctVisitors);

            var aggregation = new CdnStatisticsAggregation(database, settings, classifier);
            await new AggregateCDNDailyStatsJob(new XunitLogger<AggregateCDNDailyStatsJob>(output), database,
                settings, aggregation, Substitute.For<IBackgroundJobClient>()).Execute(CancellationToken.None);

            var date = DateOnly.FromDateTime(day);
            var daily = await database.WebsiteDailyStats.AsNoTracking()
                .FirstAsync(s => s.PullZoneId == WebsiteZoneId && s.Date == date);

            Assert.Equal(3, daily.Visitors);
            Assert.Equal(7, daily.PageViews);
            Assert.Equal(3, daily.Sessions);

            // Only the older Chrome had a single page view, the Firefox user reloaded the front page a few times
            Assert.Equal(1, daily.BouncedSessions);
            Assert.Equal(0, daily.BotVisitors);

            var front = await database.WebsiteDailyDimensionStats.AsNoTracking().FirstAsync(d =>
                d.PullZoneId == WebsiteZoneId && d.Dimension == WebsiteStatDimension.Page && d.Key == "/");
            Assert.Equal(5, front.Count);
            Assert.Equal(3, front.Visitors);

            // The Firefox user's session has its own referrer
            var google = await database.WebsiteDailyDimensionStats.AsNoTracking().FirstAsync(d =>
                d.PullZoneId == WebsiteZoneId && d.Dimension == WebsiteStatDimension.ReferrerHost &&
                d.Key == "www.google.com");
            Assert.Equal(1, google.Count);
        }
        finally
        {
            database.ChangeTracker.Clear();
            await ClearCdnData(database);
        }
    }

    [Fact]
    public async Task WikiAndMainSite_AreCountedSeparatelyAndCombined()
    {
        var database = fixture.Database;
        await ClearCdnData(database);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var mainPage = new VersionedPage($"Main {suffix}")
        {
            Type = PageType.NormalPage,
            Visibility = PageVisibility.Public,
            Permalink = $"about-{suffix}",
        };
        var wikiPage = new VersionedPage($"Wiki {suffix}")
        {
            Type = PageType.WikiPage,
            Visibility = PageVisibility.Public,
            Permalink = $"Organelle_{suffix}",
        };

        // A normal page with a same permalink as the wiki page must not be matched to wiki paths
        var conflictingPage = new VersionedPage($"Conflicting {suffix}")
        {
            Type = PageType.NormalPage,
            Visibility = PageVisibility.Public,
            Permalink = $"Organelle_{suffix}",
        };
        await database.VersionedPages.AddRangeAsync(mainPage, wikiPage, conflictingPage);
        await database.SaveChangesAsync();

        try
        {
            var mainZone = new CdnZoneSettings
            {
                Id = WebsiteZoneId,
                Name = "Main website",
                Type = CdnZoneType.Website,
                Hosts = ["www.revolutionarygamesstudio.com"],
                PageMappings =
                [
                    new CdnPageMapping { BasePath = "/", PageTypes = [PageType.NormalPage, PageType.Post] },
                ],
            };
            var wikiZone = new CdnZoneSettings
            {
                Id = WikiZoneId,
                Name = "Wiki",
                Type = CdnZoneType.Website,
                Hosts = ["wiki.revolutionarygamesstudio.com"],
                PageMappings = [new CdnPageMapping { BasePath = "/wiki/", PageTypes = [PageType.WikiPage] }],
            };

            var settings = CreateSettings(mainZone, wikiZone);
            var classifier = new CdnLogClassifier(settings);

            var day = DateTime.UtcNow.Date.AddDays(-1);
            var time = day.AddHours(9);

            var mainEntries = new List<BunnyLogEntry>
            {
                Entry(WebsiteZoneId, time, $"/about-{suffix}", ChromeAgent, "81.2.3.4", "-"),
                Entry(WebsiteZoneId, time.AddSeconds(1), "/fontawesome/a.woff2", ChromeAgent, "81.2.3.4", "-"),
            };

            var wikiEntries = new List<BunnyLogEntry>
            {
                // The same person continues from the main site to the wiki
                Entry(WikiZoneId, time.AddSeconds(30), $"/wiki/Organelle_{suffix}", ChromeAgent, "81.2.3.4",
                    $"https://www.revolutionarygamesstudio.com/about-{suffix}"),
                Entry(WikiZoneId, time.AddSeconds(31), "/wiki.css", ChromeAgent, "81.2.3.4", "-"),

                // Search suggestions while typing are not page views
                Entry(WikiZoneId, time.AddSeconds(40), "/wiki/search/suggestions?q=nuc", ChromeAgent, "81.2.3.4",
                    $"https://wiki.revolutionarygamesstudio.com/wiki/Organelle_{suffix}"),
                Entry(WikiZoneId, time.AddSeconds(41), "/wiki/search/suggestions?q=nucl", ChromeAgent, "81.2.3.4",
                    $"https://wiki.revolutionarygamesstudio.com/wiki/Organelle_{suffix}"),
                Entry(WikiZoneId, time.AddSeconds(50), "/wiki/search?q=nucleus", ChromeAgent, "81.2.3.4",
                    $"https://wiki.revolutionarygamesstudio.com/wiki/Organelle_{suffix}"),

                // Another wiki only visitor
                Entry(WikiZoneId, time.AddMinutes(5), $"/wiki/Organelle_{suffix}/", FirefoxAgent, "82.2.3.4",
                    "https://www.google.com/"),
                Entry(WikiZoneId, time.AddMinutes(5).AddSeconds(1), "/wiki.css", FirefoxAgent, "82.2.3.4", "-"),
            };

            await CreateFetchJob(database, settings, classifier, mainEntries, WebsiteZoneId)
                .Execute(CancellationToken.None);
            await CreateFetchJob(database, settings, classifier, wikiEntries, WikiZoneId)
                .Execute(CancellationToken.None);

            var aggregation = new CdnStatisticsAggregation(database, settings, classifier);
            await new AggregateCDNDailyStatsJob(new XunitLogger<AggregateCDNDailyStatsJob>(output), database,
                settings, aggregation, Substitute.For<IBackgroundJobClient>()).Execute(CancellationToken.None);

            var date = DateOnly.FromDateTime(day);

            var mainDaily = await database.WebsiteDailyStats.AsNoTracking()
                .FirstAsync(s => s.PullZoneId == WebsiteZoneId && s.Date == date);
            var wikiDaily = await database.WebsiteDailyStats.AsNoTracking()
                .FirstAsync(s => s.PullZoneId == WikiZoneId && s.Date == date);

            Assert.Equal(1, mainDaily.Visitors);
            Assert.Equal(1, mainDaily.PageViews);
            Assert.Equal(2, wikiDaily.Visitors);
            Assert.Equal(3, wikiDaily.PageViews);

            // Wiki page views are matched to the wiki page and main site views to the main site page
            Assert.Equal(2, (await database.PageDailyViews.AsNoTracking()
                .FirstAsync(v => v.VersionedPageId == wikiPage.Id && v.PullZoneId == WikiZoneId)).Views);
            Assert.Equal(1, (await database.PageDailyViews.AsNoTracking()
                .FirstAsync(v => v.VersionedPageId == mainPage.Id && v.PullZoneId == WebsiteZoneId)).Views);
            Assert.False(await database.PageDailyViews.AnyAsync(v => v.VersionedPageId == conflictingPage.Id));

            // Main site is shown as a referrer of the wiki as it is a different site
            Assert.True(await database.WebsiteDailyDimensionStats.AnyAsync(d =>
                d.PullZoneId == WikiZoneId && d.Dimension == WebsiteStatDimension.ReferrerHost &&
                d.Key == "www.revolutionarygamesstudio.com"));

            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new WebsiteStatisticsController(
                new XunitLogger<WebsiteStatisticsController>(output), database, settings, aggregation, cache);

            // Separate comparison
            var comparison = (await controller.GetComparison(date, date)).Value;
            Assert.NotNull(comparison);
            Assert.Equal(2, comparison.Count);
            Assert.Equal(1, comparison.First(c => c.PullZoneId == WebsiteZoneId).Current.Visitors);
            Assert.Equal(2, comparison.First(c => c.PullZoneId == WikiZoneId).Current.Visitors);
            Assert.Equal("wiki.revolutionarygamesstudio.com",
                comparison.First(c => c.PullZoneId == WikiZoneId).Host);

            // Combined statistics
            var combined = (await controller.GetSummary(CdnZoneInfoDTO.AllWebsiteZonesId, date, date)).Value;
            Assert.NotNull(combined);
            Assert.Equal(3, combined.Current.Visitors);
            Assert.Equal(4, combined.Current.PageViews);
            Assert.Equal(4, combined.Series.Sum(p => p.PageViews));

            var combinedPages = (await controller.GetTop(CdnZoneInfoDTO.AllWebsiteZonesId,
                WebsiteStatDimension.Page, date, date)).Value;
            Assert.NotNull(combinedPages);
            Assert.Contains(combinedPages, p => p.Key == $"wiki.revolutionarygamesstudio.com/wiki/Organelle_{suffix}");
            Assert.Contains(combinedPages, p => p.Key == $"www.revolutionarygamesstudio.com/about-{suffix}");

            // Non-path lists are merged without prefixes
            var browsers = (await controller.GetTop(CdnZoneInfoDTO.AllWebsiteZonesId,
                WebsiteStatDimension.Browser, date, date)).Value;
            Assert.NotNull(browsers);
            Assert.Equal(2, browsers.First(b => b.Key == "Chrome").Visitors);

            var cmsPages = (await controller.GetPageViews(CdnZoneInfoDTO.AllWebsiteZonesId, date, date)).Value;
            Assert.NotNull(cmsPages);
            Assert.Contains(cmsPages, p => p.PageId == wikiPage.Id);
            Assert.Contains(cmsPages, p => p.PageId == mainPage.Id);

            var monthly = (await controller.GetMonthly(CdnZoneInfoDTO.AllWebsiteZonesId)).Value;
            Assert.NotNull(monthly);
            Assert.Equal(3, Assert.Single(monthly).Counters.Visitors);

            // The single zone views only contain their own data
            var wikiOnly = (await controller.GetSummary(WikiZoneId, date, date)).Value;
            Assert.NotNull(wikiOnly);
            Assert.Equal(2, wikiOnly.Current.Visitors);
        }
        finally
        {
            database.ChangeTracker.Clear();
            var ids = new[] { mainPage.Id, wikiPage.Id, conflictingPage.Id };
            await database.PageDailyViews.Where(v => ids.Contains(v.VersionedPageId)).ExecuteDeleteAsync();
            await database.VersionedPages.Where(p => ids.Contains(p.Id)).ExecuteDeleteAsync();
            await ClearCdnData(database);
        }
    }

    [Fact]
    public async Task SharedDownloadLink_CreatesAlert()
    {
        var database = fixture.Database;
        await ClearCdnData(database);

        try
        {
            var settings = CreateSettings(new CdnZoneSettings
            {
                Id = DownloadZoneId,
                Name = "downloads",
                Type = CdnZoneType.Download,
            });
            var classifier = new CdnLogClassifier(settings);

            const string sharedToken = "RThikIs5XB-g9FGYMpEPCGhxRq-y1Euedpx-MbSMKyw";
            const string normalToken = "Y0-ben1ZvXrwMHTm5tbv8GnVQ7L6HLUZDuMYS9gvWB8";
            const long fileSize = 811000;

            var time = DateTime.UtcNow.AddMinutes(-40);
            var expires = new DateTimeOffset(time.AddMinutes(15)).ToUnixTimeSeconds();
            var path = $"/Precompiled/1/1%3AWindows%3ANone%3A26.br?token={sharedToken}&expires={expires}";

            var entries = new List<BunnyLogEntry>();

            // Shared link used from 6 different networks
            for (int i = 0; i < 6; ++i)
            {
                var entry = Entry(DownloadZoneId, time.AddMinutes(i), path, "Thrive Scripts", $"81.2.{i}.4", "-");
                entry.BytesSent = fileSize + 400;
                entry.Asn = 1000 + i;
                entry.AsnOrganization = $"Network {i}";
                entries.Add(entry);
            }

            // Retries after expiry
            for (int i = 0; i < 6; ++i)
            {
                var entry = Entry(DownloadZoneId, time.AddMinutes(20 + i), path, "Thrive Scripts", "81.2.9.4", "-",
                    403);
                entry.BytesSent = 300;
                entries.Add(entry);
            }

            // Normal single download
            var normal = Entry(DownloadZoneId, time,
                $"/Precompiled/1/1%3ALinux%3ANone%3A26.br?token={normalToken}&expires={expires}", "Thrive Scripts",
                "82.2.3.4", "-");
            normal.BytesSent = fileSize + 400;
            entries.Add(normal);

            await CreateFetchJob(database, settings, classifier, entries).Execute(CancellationToken.None);

            Assert.Equal(entries.Count, await database.CdnRequestLogs.CountAsync(r => r.TokenHash != null));
            Assert.Equal(6, await database.CdnNetworks.CountAsync(n => n.Asn >= 1000 && n.Asn < 1010));

            var sharedHash = CdnLogClassifier.HashToken(sharedToken);

            var recorder = Substitute.For<IDownloadTokenRecorder>();
            recorder.GetIssuedTokens(Arg.Any<IReadOnlyCollection<string>>()).Returns(
                new Dictionary<string, IssuedDownloadTokenInfo>
                {
                    {
                        sharedHash, new IssuedDownloadTokenInfo
                        {
                            Address = "81.2.0.0",
                            FileSize = fileSize,
                            Path = "/Precompiled/1/1:Windows:None:26.br",
                            IssuedAt = time,
                            ExpiresAt = time.AddMinutes(15),
                        }
                    },
                });

            var jobClient = Substitute.For<IBackgroundJobClient>();
            var job = new CheckDownloadAbuseJob(new XunitLogger<CheckDownloadAbuseJob>(output), database, settings,
                recorder, jobClient, new ConfigurationBuilder().Build());

            await job.Execute(CancellationToken.None);

            var alert = await database.DownloadAbuseAlerts.AsNoTracking().SingleAsync();
            Assert.Equal(sharedHash, alert.TokenHash);
            Assert.Equal("/Precompiled/1/1:Windows:None:26.br", alert.Path);
            Assert.True(alert.Reasons.HasFlag(DownloadAbuseReason.TooManyDownloads));
            Assert.True(alert.Reasons.HasFlag(DownloadAbuseReason.TooManyAddresses));
            Assert.True(alert.Reasons.HasFlag(DownloadAbuseReason.TooManyNetworks));
            Assert.True(alert.Reasons.HasFlag(DownloadAbuseReason.UsedAfterExpiry));
            Assert.Equal(6, alert.ExpiredUses);
            Assert.Equal(7, alert.DistinctAddresses);
            Assert.Equal(fileSize, alert.FileSize);
            Assert.Equal("81.2.0.0", alert.IssuedToAddress);
            Assert.Contains("Network 3", alert.Networks);
            Assert.False(alert.Acknowledged);

            // Running again updates the existing alert
            await job.Execute(CancellationToken.None);
            Assert.Equal(1, await database.DownloadAbuseAlerts.CountAsync());

            // The daily job creates a log entry about the alerts
            await database.DownloadAbuseAlerts.ExecuteUpdateAsync(s =>
                s.SetProperty(a => a.CreatedAt, DateTime.UtcNow.Date.AddDays(-1).AddHours(1)));

            var aggregateJob = new AggregateCDNDailyStatsJob(new XunitLogger<AggregateCDNDailyStatsJob>(output),
                database, settings, new CdnStatisticsAggregation(database, settings, classifier),
                Substitute.For<IBackgroundJobClient>());
            await aggregateJob.Execute(CancellationToken.None);
            await aggregateJob.Execute(CancellationToken.None);

            var expectedMessage =
                $"1 download abuse alert(s) were generated on {DateTime.UtcNow.Date.AddDays(-1):yyyy-MM-dd}";
            Assert.Equal(1, await database.LogEntries.CountAsync(l => l.Message == expectedMessage));
            await database.LogEntries.Where(l => l.Message == expectedMessage).ExecuteDeleteAsync();
        }
        finally
        {
            database.ChangeTracker.Clear();
            await ClearCdnData(database);
        }
    }

    [Fact]
    public async Task OldData_IsDeleted()
    {
        var database = fixture.Database;
        await ClearCdnData(database);

        try
        {
            var settings = CreateSettings();
            var userAgent = new CdnUserAgent
            {
                Hash = CdnLogClassifier.HashUserAgent("old"),
                UserAgent = "old",
                FirstSeen = DateTime.UtcNow.AddDays(-60),
            };
            await database.CdnUserAgents.AddAsync(userAgent);

            await database.CdnRequestLogs.AddRangeAsync(new CdnRequestLog
            {
                RequestId = Guid.NewGuid(),
                PullZoneId = 1,
                Timestamp = DateTime.UtcNow.AddDays(-40),
                Path = "/",
                VisitorHash = new byte[16],
                UserAgent = userAgent,
            }, new CdnRequestLog
            {
                RequestId = Guid.NewGuid(),
                PullZoneId = 1,
                Timestamp = DateTime.UtcNow.AddDays(-1),
                Path = "/",
                VisitorHash = new byte[16],
                UserAgent = userAgent,
            });

            await database.CdnVisitorSalts.AddAsync(new CdnVisitorSalt(
                DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-10)), new byte[32]));

            await database.WebsiteDailyStats.AddAsync(new WebsiteDailyStats
            {
                PullZoneId = 1,
                Date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-800)),
            });
            await database.WebsiteMonthlyStats.AddAsync(new WebsiteMonthlyStats
            {
                PullZoneId = 1,
                Month = new DateOnly(2020, 1, 1),
            });

            await database.SaveChangesAsync();

            var job = new DeleteOldCDNStatisticsJob(new XunitLogger<DeleteOldCDNStatisticsJob>(output), database,
                settings);
            await job.Execute(CancellationToken.None);

            Assert.Equal(1, await database.CdnRequestLogs.CountAsync());

            // Still referenced by the newer request
            Assert.Equal(1, await database.CdnUserAgents.CountAsync());
            Assert.Equal(0, await database.CdnVisitorSalts.CountAsync());
            Assert.Equal(0, await database.WebsiteDailyStats.CountAsync());

            // Monthly data is kept forever
            Assert.Equal(1, await database.WebsiteMonthlyStats.CountAsync());
        }
        finally
        {
            database.ChangeTracker.Clear();
            await ClearCdnData(database);
        }
    }

    private static CdnLogSettings CreateSettings(params CdnZoneSettings[] zones)
    {
        var settings = CdnLogClassifierTests.CreateSettings();
        settings.Zones = zones.ToList();
        return settings;
    }

    private static BunnyLogEntry Entry(long zone, DateTime time, string path, string userAgent, string ip,
        string referrer, int status = 200)
    {
        // Firefox has its own TLS implementation, so it has a different fingerprint
        var ja4 = userAgent.Contains("Firefox") ?
            "t13d1715h2_5b57614c22b0_3d5424432f57" :
            "t13d1516h2_8daaf6152771_02713d6af862";

        return new BunnyLogEntry
        {
            Timestamp = new DateTimeOffset(time),
            PullZoneId = zone,
            RequestId = Guid.NewGuid().ToString("N"),
            CacheStatus = "HIT",
            StatusCode = status,
            BytesSent = 5000,
            RemoteIp = ip,
            CountryCode = "PT",
            EdgeLocation = "ES",
            Scheme = "https",
            Host = "www.revolutionarygamesstudio.com",
            Path = path,
            UserAgent = userAgent,
            Referer = referrer,
            Ja4Fingerprint = ja4,
            Asn = 55256,
            AsnOrganization = "Netskope Inc",
        };
    }

    private static async Task ClearCdnData(ApplicationDbContext database)
    {
        await database.CdnRequestLogs.ExecuteDeleteAsync();
        await database.CdnUserAgents.ExecuteDeleteAsync();
        await database.CdnNetworks.ExecuteDeleteAsync();
        await database.CdnVisitorSalts.ExecuteDeleteAsync();
        await database.CdnLogFetchStates.ExecuteDeleteAsync();
        await database.WebsiteDailyStats.ExecuteDeleteAsync();
        await database.WebsiteHourlyStats.ExecuteDeleteAsync();
        await database.WebsiteDailyDimensionStats.ExecuteDeleteAsync();
        await database.WebsiteMonthlyStats.ExecuteDeleteAsync();
        await database.WebsiteMonthlyDimensionStats.ExecuteDeleteAsync();
        await database.PageDailyViews.ExecuteDeleteAsync();
        await database.DownloadAbuseAlerts.ExecuteDeleteAsync();
    }

    private FetchCDNLogsJob CreateFetchJob(ApplicationDbContext database, CdnLogSettings settings,
        CdnLogClassifier classifier, List<BunnyLogEntry> entries, long? onlyZone = null)
    {
        var api = Substitute.For<IBunnyLogAPI>();
        api.Configured.Returns(true);

        // Return everything only once per job to simulate the time windows
        bool returned = false;
        api.GetLogs(Arg.Any<long>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (returned || (onlyZone != null && call.ArgAt<long>(0) != onlyZone))
                return new List<BunnyLogEntry>();

            returned = true;
            return entries;
        });

        return new FetchCDNLogsJob(new XunitLogger<FetchCDNLogsJob>(output), database, settings, classifier, api,
            Substitute.For<IBackgroundJobClient>());
    }
}
