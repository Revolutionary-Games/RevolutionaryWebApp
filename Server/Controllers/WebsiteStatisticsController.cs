namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Models;
using Models.CdnStatistics;
using Services.CdnStatistics;
using Shared.Models;
using Shared.Models.Enums;

/// <summary>
///   Website (CDN) traffic statistics
/// </summary>
[APIKeyScope(APIKeyScope.Pages)]
[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
public class WebsiteStatisticsController : Controller
{
    /// <summary>
    ///   Max number of days that can be queried at once
    /// </summary>
    private const int MaxRangeDays = 800;

    /// <summary>
    ///   How many of the latest days are calculated live from the raw logs if they haven't been aggregated yet
    /// </summary>
    private const int MaxLiveDays = 2;

    private static readonly TimeSpan LiveDataCacheTime = TimeSpan.FromMinutes(5);

    private readonly ILogger<WebsiteStatisticsController> logger;
    private readonly ApplicationDbContext database;
    private readonly CdnLogSettings settings;
    private readonly CdnStatisticsAggregation aggregation;
    private readonly IMemoryCache cache;

    public WebsiteStatisticsController(ILogger<WebsiteStatisticsController> logger, ApplicationDbContext database,
        CdnLogSettings settings, CdnStatisticsAggregation aggregation, IMemoryCache cache)
    {
        this.logger = logger;
        this.database = database;
        this.settings = settings;
        this.aggregation = aggregation;
        this.cache = cache;
    }

    [HttpGet("zones")]
    public async Task<List<CdnZoneInfoDTO>> GetZones()
    {
        var ids = settings.Zones.Select(z => z.Id).ToList();

        var states = await database.CdnLogFetchStates.AsNoTracking().Where(s => ids.Contains(s.PullZoneId))
            .ToDictionaryAsync(s => s.PullZoneId);

        var latestDays = await database.WebsiteDailyStats.AsNoTracking().Where(s => ids.Contains(s.PullZoneId))
            .GroupBy(s => s.PullZoneId).Select(g => new { ZoneId = g.Key, Latest = g.Max(s => s.Date) })
            .ToDictionaryAsync(s => s.ZoneId, s => s.Latest);

        bool admin = HttpContext.HasAuthenticatedUserWithGroup(GroupType.Admin, AuthenticationScopeRestriction.None);

        return settings.Zones.Select(z =>
        {
            states.TryGetValue(z.Id, out var state);

            return new CdnZoneInfoDTO
            {
                PullZoneId = z.Id,
                Name = string.IsNullOrWhiteSpace(z.Name) ? z.Id.ToString() : z.Name,
                ZoneType = z.Type,
                FetchedUntil = state?.FetchedUntil,
                LastSuccessAt = state?.LastSuccessAt,
                LastErrorAt = state?.LastErrorAt,
                LastError = admin ? state?.LastError : null,
                TotalFetchedRequests = state?.TotalFetchedRequests ?? 0,
                LatestAggregatedDay = latestDays.TryGetValue(z.Id, out var latest) ? latest : null,
            };
        }).ToList();
    }

    [HttpGet("{zoneId:long}/summary")]
    public async Task<ActionResult<WebsiteStatsSummaryDTO>> GetSummary([Required] long zoneId,
        [Required] DateOnly from, [Required] DateOnly to)
    {
        var zone = settings.GetZone(zoneId);
        if (zone == null)
            return NotFound("Unknown zone");

        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        var days = to.DayNumber - from.DayNumber + 1;

        // A single day is compared to the same weekday on the previous week, longer ranges to the previous period
        var previousFrom = days == 1 ? from.AddDays(-7) : from.AddDays(-days);
        var previousTo = previousFrom.AddDays(days - 1);

        var result = new WebsiteStatsSummaryDTO
        {
            PullZoneId = zoneId,
            From = from,
            To = to,
            Hourly = days == 1,
        };

        var (current, currentDays) = await GetDailyData(zone, from, to);
        var (previous, _) = await GetDailyData(zone, previousFrom, previousTo);

        result.DaysWithData = current.Count(d => d.Value != null);
        result.IncludesLiveData = currentDays.Any(d => d.Value != null);

        foreach (var (_, stats) in current)
        {
            if (stats != null)
                result.Current.Add(stats);
        }

        foreach (var (_, stats) in previous)
        {
            if (stats != null)
                result.Previous.Add(stats);
        }

        if (days == 1)
        {
            result.Series = await GetHourlySeries(zone, from, currentDays.GetValueOrDefault(from));
            result.PreviousSeries = await GetHourlySeries(zone, previousFrom, null);
        }
        else
        {
            result.Series = current.Select(d => ToPoint(d.Key, d.Value)).ToList();
            result.PreviousSeries = previous.Select(d => ToPoint(d.Key, d.Value)).ToList();
        }

        return result;
    }

    [HttpGet("{zoneId:long}/top")]
    public async Task<ActionResult<List<WebsiteStatsTopEntryDTO>>> GetTop([Required] long zoneId,
        [Required] WebsiteStatDimension dimension, [Required] DateOnly from, [Required] DateOnly to,
        [Range(1, 250)] int count = 20)
    {
        var zone = settings.GetZone(zoneId);
        if (zone == null)
            return NotFound("Unknown zone");

        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        var entries = await database.WebsiteDailyDimensionStats.AsNoTracking()
            .Where(s => s.PullZoneId == zoneId && s.Dimension == dimension && s.Date >= from && s.Date <= to)
            .GroupBy(s => s.Key)
            .Select(g => new WebsiteStatsTopEntryDTO
            {
                Key = g.Key,
                Count = g.Sum(s => s.Count),
                Visitors = g.Sum(s => s.Visitors),
            })
            .ToDictionaryAsync(e => e.Key);

        foreach (var (_, live) in await GetLiveDays(zone, from, to))
        {
            if (!live.Dimensions.TryGetValue(dimension, out var values))
                continue;

            foreach (var (key, value) in values)
            {
                if (!entries.TryGetValue(key, out var entry))
                {
                    entry = new WebsiteStatsTopEntryDTO { Key = key };
                    entries[key] = entry;
                }

                entry.Count += value.Count;
                entry.Visitors += value.Visitors;
            }
        }

        return entries.Values.OrderByDescending(e => e.Count).ThenByDescending(e => e.Visitors)
            .ThenBy(e => e.Key, StringComparer.Ordinal).Take(count).ToList();
    }

    /// <summary>
    ///   View counts of CMS pages. Only available for aggregated days.
    /// </summary>
    [HttpGet("{zoneId:long}/pages")]
    public async Task<ActionResult<List<PageViewStatDTO>>> GetPageViews([Required] long zoneId,
        [Required] DateOnly from, [Required] DateOnly to, [Range(1, 500)] int count = 50)
    {
        var zone = settings.GetZone(zoneId);
        if (zone == null)
            return NotFound("Unknown zone");

        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        var views = await database.PageDailyViews.AsNoTracking()
            .Where(v => v.PullZoneId == zoneId && v.Date >= from && v.Date <= to)
            .GroupBy(v => v.VersionedPageId)
            .Select(g => new
            {
                PageId = g.Key,
                Views = g.Sum(v => v.Views),
                Visitors = g.Sum(v => v.Visitors),
            })
            .OrderByDescending(v => v.Views)
            .Take(count)
            .ToListAsync();

        var pageIds = views.Select(v => v.PageId).ToList();
        var pages = await database.VersionedPages.AsNoTracking().Where(p => pageIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.Permalink, p.Type })
            .ToDictionaryAsync(p => p.Id);

        return views.Where(v => pages.ContainsKey(v.PageId)).Select(v =>
        {
            var page = pages[v.PageId];
            return new PageViewStatDTO
            {
                PageId = v.PageId,
                Title = page.Title,
                Permalink = page.Permalink,
                Type = page.Type,
                Views = v.Views,
                Visitors = v.Visitors,
            };
        }).ToList();
    }

    [HttpGet("{zoneId:long}/monthly")]
    public async Task<ActionResult<List<WebsiteMonthlyStatsDTO>>> GetMonthly([Required] long zoneId)
    {
        if (settings.GetZone(zoneId) == null)
            return NotFound("Unknown zone");

        var months = await database.WebsiteMonthlyStats.AsNoTracking().Where(m => m.PullZoneId == zoneId)
            .OrderByDescending(m => m.Month).ToListAsync();

        return months.Select(m =>
        {
            var dto = new WebsiteMonthlyStatsDTO
            {
                Month = m.Month,
                Days = m.Days,
            };

            m.CopyCountersTo(dto.Counters);
            return dto;
        }).ToList();
    }

    private static string? CheckRange(DateOnly from, DateOnly to)
    {
        if (to < from)
            return "End of range is before the start";

        if (to.DayNumber - from.DayNumber + 1 > MaxRangeDays)
            return $"Range is too long, max is {MaxRangeDays} days";

        return null;
    }

    private static WebsiteStatsPointDTO ToPoint(DateOnly day, WebsiteStatsCountersDTO? stats)
    {
        return new WebsiteStatsPointDTO
        {
            Time = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            PageViews = stats?.PageViews ?? 0,
            Visitors = stats?.Visitors ?? 0,
            Requests = stats?.Requests ?? 0,
            BytesSent = stats?.BytesSent ?? 0,
            BotRequests = stats?.BotRequests ?? 0,
        };
    }

    private static WebsiteStatsCountersDTO ToDTO(WebsiteStatsCounters counters)
    {
        var dto = new WebsiteStatsCountersDTO();
        counters.CopyCountersTo(dto);
        return dto;
    }

    /// <summary>
    ///   Gets per day counters for a range. Days that are not aggregated yet are calculated live.
    /// </summary>
    /// <returns>Data for each day (null if no data) and the live calculated days</returns>
    private async Task<(SortedDictionary<DateOnly, WebsiteStatsCountersDTO?> Days,
        Dictionary<DateOnly, CdnAggregationResult?> Live)> GetDailyData(CdnZoneSettings zone, DateOnly from,
        DateOnly to)
    {
        var result = new SortedDictionary<DateOnly, WebsiteStatsCountersDTO?>();

        for (var day = from; day <= to; day = day.AddDays(1))
            result[day] = null;

        var stored = await database.WebsiteDailyStats.AsNoTracking()
            .Where(s => s.PullZoneId == zone.Id && s.Date >= from && s.Date <= to).ToListAsync();

        foreach (var day in stored)
            result[day.Date] = ToDTO(day);

        var live = await GetLiveDays(zone, from, to);

        foreach (var (day, data) in live)
            result[day] = ToDTO(data.Counters);

        return (result, live.ToDictionary(p => p.Key, p => (CdnAggregationResult?)p.Value));
    }

    private async Task<List<WebsiteStatsPointDTO>> GetHourlySeries(CdnZoneSettings zone, DateOnly day,
        CdnAggregationResult? live)
    {
        var start = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = start.AddDays(1);

        Dictionary<DateTime, WebsiteHourlyStats> hours;

        if (live != null)
        {
            hours = live.Hours;
        }
        else
        {
            hours = await database.WebsiteHourlyStats.AsNoTracking()
                .Where(h => h.PullZoneId == zone.Id && h.Hour >= start && h.Hour < end)
                .ToDictionaryAsync(h => h.Hour);
        }

        var result = new List<WebsiteStatsPointDTO>();

        for (var hour = start; hour < end; hour = hour.AddHours(1))
        {
            hours.TryGetValue(hour, out var stats);

            result.Add(new WebsiteStatsPointDTO
            {
                Time = hour,
                PageViews = stats?.PageViews ?? 0,
                Visitors = stats?.Visitors ?? 0,
                Requests = stats?.Requests ?? 0,
                BytesSent = stats?.BytesSent ?? 0,
                BotRequests = stats?.BotRequests ?? 0,
            });
        }

        return result;
    }

    /// <summary>
    ///   Calculates statistics live for the latest days in a range that have not been aggregated yet
    /// </summary>
    private async Task<Dictionary<DateOnly, CdnAggregationResult>> GetLiveDays(CdnZoneSettings zone, DateOnly from,
        DateOnly to)
    {
        var result = new Dictionary<DateOnly, CdnAggregationResult>();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var firstLiveDay = today.AddDays(-MaxLiveDays + 1);

        if (to < firstLiveDay || from > today)
            return result;

        var latestAggregated = await database.WebsiteDailyStats.AsNoTracking()
            .Where(s => s.PullZoneId == zone.Id).MaxAsync(s => (DateOnly?)s.Date);

        for (var day = from > firstLiveDay ? from : firstLiveDay; day <= to && day <= today; day = day.AddDays(1))
        {
            if (day <= latestAggregated)
                continue;

            var data = await cache.GetOrCreateAsync($"cdnLiveStats:{zone.Id}:{day.DayNumber}", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = LiveDataCacheTime;

                var start = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                logger.LogDebug("Calculating live CDN statistics for zone {ZoneId} for {Day}", zone.Id, day);

                return await aggregation.AggregateRange(zone.Id, zone.Type, start, start.AddDays(1),
                    CancellationToken.None);
            });

            if (data != null)
                result[day] = data;
        }

        return result;
    }
}
