namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.CdnStatistics;
using Services.CdnStatistics;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   Aggregates the raw CDN request logs into daily (and monthly) statistics after a UTC day has ended
/// </summary>
[DisableConcurrentExecution(3600)]
public class AggregateCDNDailyStatsJob : IJob
{
    /// <summary>
    ///   If the logs are not fetched far enough yet, this job is retried. Retrying stops after this time of day to
    ///   not pile up retries if fetching is broken (the next day's run will then catch up).
    /// </summary>
    private static readonly TimeSpan StopRetryingAfter = TimeSpan.FromHours(6);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(15);

    private readonly ILogger<AggregateCDNDailyStatsJob> logger;
    private readonly ApplicationDbContext database;
    private readonly CdnLogSettings settings;
    private readonly CdnStatisticsAggregation aggregation;
    private readonly IBackgroundJobClient jobClient;

    public AggregateCDNDailyStatsJob(ILogger<AggregateCDNDailyStatsJob> logger, ApplicationDbContext database,
        CdnLogSettings settings, CdnStatisticsAggregation aggregation, IBackgroundJobClient jobClient)
    {
        this.logger = logger;
        this.database = database;
        this.settings = settings;
        this.aggregation = aggregation;
        this.jobClient = jobClient;
    }

    /// <summary>
    ///   Builds a lookup from (normalized, lowercase) page path to CMS page ID
    /// </summary>
    /// <param name="basePath">Path the pages are under</param>
    /// <param name="pages">Pages with their permalinks</param>
    /// <returns>The lookup</returns>
    public static Dictionary<string, long> BuildPagePathLookup(string basePath,
        IEnumerable<(long Id, string Permalink)> pages)
    {
        if (!basePath.StartsWith('/'))
            basePath = "/" + basePath;

        if (!basePath.EndsWith('/'))
            basePath += "/";

        var result = new Dictionary<string, long>(StringComparer.Ordinal);

        // The index page is preferred for the base path as that is what is shown there (if it exists)
        foreach (var (id, permalink) in pages.OrderByDescending(p => p.Permalink == AppInfo.IndexPermalinkName))
        {
            result.TryAdd(CdnLogClassifier.NormalizePagePath(basePath + permalink).ToLowerInvariant(), id);

            if (permalink is AppInfo.IndexPermalinkName or AppInfo.WikiMainPagePermalink)
                result.TryAdd(CdnLogClassifier.NormalizePagePath(basePath).ToLowerInvariant(), id);
        }

        return result;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.Zones.Count < 1)
            return;

        // Aggregating a full day can take a while
        database.Database.SetCommandTimeout(TimeSpan.FromMinutes(15));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        bool needsRetry = false;

        foreach (var zone in settings.Zones)
        {
            if (!await AggregatePendingDays(zone, today, cancellationToken))
                needsRetry = true;
        }

        await ReportAlerts(today.AddDays(-1), cancellationToken);

        if (needsRetry && DateTime.UtcNow.TimeOfDay < StopRetryingAfter)
        {
            logger.LogInformation("CDN logs are not yet fetched far enough for daily aggregation, retrying later");
            jobClient.Schedule<AggregateCDNDailyStatsJob>(x => x.Execute(CancellationToken.None), RetryDelay);
        }
    }

    /// <summary>
    ///   Aggregates (or re-aggregates) a single day of statistics
    /// </summary>
    public async Task AggregateDay(CdnZoneSettings zone, DateOnly day, CancellationToken cancellationToken)
    {
        var dayStart = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);

        var result = await aggregation.AggregateRange(zone, dayStart, dayEnd, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.WebsiteDailyStats.Where(s => s.PullZoneId == zone.Id && s.Date == day)
            .ExecuteDeleteAsync(cancellationToken);
        await database.WebsiteHourlyStats
            .Where(s => s.PullZoneId == zone.Id && s.Hour >= dayStart && s.Hour < dayEnd)
            .ExecuteDeleteAsync(cancellationToken);
        await database.WebsiteDailyDimensionStats.Where(s => s.PullZoneId == zone.Id && s.Date == day)
            .ExecuteDeleteAsync(cancellationToken);
        await database.PageDailyViews.Where(s => s.PullZoneId == zone.Id && s.Date == day)
            .ExecuteDeleteAsync(cancellationToken);

        var daily = result.Counters;
        daily.PullZoneId = zone.Id;
        daily.Date = day;
        daily.CreatedAt = DateTime.UtcNow;
        await database.WebsiteDailyStats.AddAsync(daily, cancellationToken);

        foreach (var hour in result.Hours.Values)
        {
            hour.PullZoneId = zone.Id;
            await database.WebsiteHourlyStats.AddAsync(hour, cancellationToken);
        }

        var topCount = Math.Max(1, settings.TopEntriesPerDimension);

        foreach (var dimension in result.Dimensions.Keys)
        {
            foreach (var (key, value) in result.GetTop(dimension, topCount))
            {
                await database.WebsiteDailyDimensionStats.AddAsync(new WebsiteDailyDimensionStat
                {
                    PullZoneId = zone.Id,
                    Date = day,
                    Dimension = dimension,
                    Key = key,
                    Count = value.Count,
                    Visitors = value.Visitors,
                }, cancellationToken);
            }
        }

        await AddPageViews(zone, day, result, cancellationToken);

        await database.SaveChangesAsync(cancellationToken);

        await RecomputeMonth(zone, new DateOnly(day.Year, day.Month, 1), cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        database.ChangeTracker.Clear();

        logger.LogInformation(
            "Aggregated CDN statistics for zone {ZoneId} for {Day}: {Requests} requests, {Visitors} visitors",
            zone.Id, day, daily.Requests, daily.Visitors);
    }

    /// <returns>False if there is a day to aggregate but the logs are not fetched far enough yet</returns>
    private async Task<bool> AggregatePendingDays(CdnZoneSettings zone, DateOnly today,
        CancellationToken cancellationToken)
    {
        var state = await database.CdnLogFetchStates.AsNoTracking()
            .FirstOrDefaultAsync(s => s.PullZoneId == zone.Id, cancellationToken);

        if (state == null)
            return true;

        var lastAggregated = await database.WebsiteDailyStats.Where(s => s.PullZoneId == zone.Id)
            .MaxAsync(s => (DateOnly?)s.Date, cancellationToken);

        DateOnly start;
        if (lastAggregated != null)
        {
            start = lastAggregated.Value.AddDays(1);
        }
        else
        {
            var firstLog = await database.CdnRequestLogs.Where(r => r.PullZoneId == zone.Id)
                .MinAsync(r => (DateTime?)r.Timestamp, cancellationToken);

            if (firstLog == null)
                return true;

            start = DateOnly.FromDateTime(firstLog.Value);
        }

        // Raw logs don't exist for older days
        var oldestWithData = today.AddDays(-Math.Max(1, settings.RawRetentionDays) + 1);
        if (start < oldestWithData)
            start = oldestWithData;

        for (var day = start; day < today; day = day.AddDays(1))
        {
            var dayEnd = day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

            if (state.FetchedUntil < dayEnd)
                return false;

            cancellationToken.ThrowIfCancellationRequested();
            await AggregateDay(zone, day, cancellationToken);
        }

        return true;
    }

    private async Task AddPageViews(CdnZoneSettings zone, DateOnly day, CdnAggregationResult result,
        CancellationToken cancellationToken)
    {
        var mappings = zone.PageMappings.Where(m => m.PageTypes.Count > 0).ToList();

        if (mappings.Count < 1 || !result.Dimensions.TryGetValue(WebsiteStatDimension.Page, out var pageCounts))
            return;

        var types = mappings.SelectMany(m => m.PageTypes).Distinct().ToList();

        // Only a single query is needed to map all the paths to pages
        var pages = await database.VersionedPages.AsNoTracking()
            .Where(p => !p.Deleted && p.Permalink != null && types.Contains(p.Type))
            .Select(p => new { p.Id, p.Permalink, p.Type }).ToListAsync(cancellationToken);

        var lookup = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var mapping in mappings)
        {
            var mappingLookup = BuildPagePathLookup(mapping.BasePath,
                pages.Where(p => mapping.PageTypes.Contains(p.Type)).Select(p => (p.Id, p.Permalink!)));

            foreach (var (path, id) in mappingLookup)
                lookup.TryAdd(path, id);
        }

        var views = new Dictionary<long, PageDailyViews>();

        foreach (var (path, count) in pageCounts)
        {
            if (!lookup.TryGetValue(path.ToLowerInvariant(), out var pageId))
                continue;

            if (!views.TryGetValue(pageId, out var entry))
            {
                entry = new PageDailyViews
                {
                    VersionedPageId = pageId,
                    PullZoneId = zone.Id,
                    Date = day,
                };
                views[pageId] = entry;
            }

            entry.Views += count.Count;
            entry.Visitors += count.Visitors;
        }

        await database.PageDailyViews.AddRangeAsync(views.Values, cancellationToken);
    }

    private async Task RecomputeMonth(CdnZoneSettings zone, DateOnly month, CancellationToken cancellationToken)
    {
        var monthEnd = month.AddMonths(1);

        var days = await database.WebsiteDailyStats.AsNoTracking()
            .Where(s => s.PullZoneId == zone.Id && s.Date >= month && s.Date < monthEnd)
            .ToListAsync(cancellationToken);

        var monthly = await database.WebsiteMonthlyStats.FirstOrDefaultAsync(
            s => s.PullZoneId == zone.Id && s.Month == month, cancellationToken);

        if (monthly == null)
        {
            monthly = new WebsiteMonthlyStats
            {
                PullZoneId = zone.Id,
                Month = month,
            };

            await database.WebsiteMonthlyStats.AddAsync(monthly, cancellationToken);
        }
        else
        {
            monthly.ResetCounters();
        }

        foreach (var day in days)
            monthly.AddCountersFrom(day);

        monthly.Days = days.Count;
        monthly.UpdatedAt = DateTime.UtcNow;

        await database.WebsiteMonthlyDimensionStats.Where(s => s.PullZoneId == zone.Id && s.Month == month)
            .ExecuteDeleteAsync(cancellationToken);

        var dimensionTotals = await database.WebsiteDailyDimensionStats.AsNoTracking()
            .Where(s => s.PullZoneId == zone.Id && s.Date >= month && s.Date < monthEnd)
            .GroupBy(s => new { s.Dimension, s.Key })
            .Select(g => new
            {
                g.Key.Dimension, g.Key.Key, Count = g.Sum(s => s.Count), Visitors = g.Sum(s => s.Visitors),
            })
            .ToListAsync(cancellationToken);

        var topCount = Math.Max(1, settings.TopEntriesPerDimension);

        foreach (var group in dimensionTotals.GroupBy(d => d.Dimension))
        {
            foreach (var entry in group.OrderByDescending(e => e.Count).ThenByDescending(e => e.Visitors)
                         .ThenBy(e => e.Key, StringComparer.Ordinal).Take(topCount))
            {
                await database.WebsiteMonthlyDimensionStats.AddAsync(new WebsiteMonthlyDimensionStat
                {
                    PullZoneId = zone.Id,
                    Month = month,
                    Dimension = entry.Dimension,
                    Key = entry.Key,
                    Count = entry.Count,
                    Visitors = entry.Visitors,
                }, cancellationToken);
            }
        }

        await database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    ///   Creates a single server log entry per day if there were download abuse alerts so that they are noticed
    /// </summary>
    private async Task ReportAlerts(DateOnly day, CancellationToken cancellationToken)
    {
        var start = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = start.AddDays(1);

        var count = await database.DownloadAbuseAlerts.CountAsync(a => a.CreatedAt >= start && a.CreatedAt < end,
            cancellationToken);

        if (count < 1)
            return;

        var message = $"{count} download abuse alert(s) were generated on {day:yyyy-MM-dd}";

        // This job may run multiple times per day, so avoid duplicate log entries
        if (await database.LogEntries.AnyAsync(l => l.Message == message, cancellationToken))
            return;

        var unacknowledged = await database.DownloadAbuseAlerts.CountAsync(a => !a.Acknowledged, cancellationToken);

        await database.LogEntries.AddAsync(new LogEntry(message,
            $"There are {unacknowledged} unacknowledged download abuse alert(s) in total. " +
            "See the website statistics page for details."), cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
    }
}
