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
                Host = z.DisplayHost,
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

    /// <summary>
    ///   Gets the statistics overview of a zone (or with <see cref="CdnZoneInfoDTO.AllWebsiteZonesId"/> all
    ///   website zones combined)
    /// </summary>
    [HttpGet("{zoneId:long}/summary")]
    public async Task<ActionResult<WebsiteStatsSummaryDTO>> GetSummary([Required] long zoneId,
        [Required] DateOnly from, [Required] DateOnly to)
    {
        var zones = ResolveZones(zoneId);
        if (zones == null)
            return NotFound("Unknown zone");

        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        var days = to.DayNumber - from.DayNumber + 1;
        var (previousFrom, previousTo) = GetPreviousRange(from, to);

        var result = new WebsiteStatsSummaryDTO
        {
            PullZoneId = zoneId,
            From = from,
            To = to,
            Hourly = days == 1,
        };

        var current = CreateEmptyDays(from, to);
        var previous = CreateEmptyDays(previousFrom, previousTo);
        List<WebsiteStatsPointDTO>? hourly = null;
        List<WebsiteStatsPointDTO>? previousHourly = null;

        foreach (var zone in zones)
        {
            var (zoneCurrent, zoneLive) = await GetDailyData(zone, from, to);
            var (zonePrevious, _) = await GetDailyData(zone, previousFrom, previousTo);

            MergeDays(current, zoneCurrent);
            MergeDays(previous, zonePrevious);

            if (zoneLive.Count > 0)
                result.IncludesLiveData = true;

            if (days == 1)
            {
                hourly = SumSeries(hourly, await GetHourlySeries(zone, from, zoneLive.GetValueOrDefault(from)));
                previousHourly = SumSeries(previousHourly, await GetHourlySeries(zone, previousFrom, null));
            }
        }

        result.DaysWithData = current.Count(d => d.Value != null);
        result.Current = SumDays(current);
        result.Previous = SumDays(previous);

        if (days == 1)
        {
            result.Series = hourly ?? new List<WebsiteStatsPointDTO>();
            result.PreviousSeries = previousHourly ?? new List<WebsiteStatsPointDTO>();
        }
        else
        {
            result.Series = current.Select(d => ToPoint(d.Key, d.Value)).ToList();
            result.PreviousSeries = previous.Select(d => ToPoint(d.Key, d.Value)).ToList();
        }

        return result;
    }

    /// <summary>
    ///   Gets the main statistics of each website zone separately so that they can be compared
    /// </summary>
    [HttpGet("comparison")]
    public async Task<ActionResult<List<WebsiteStatsZoneComparisonDTO>>> GetComparison([Required] DateOnly from,
        [Required] DateOnly to)
    {
        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        var (previousFrom, previousTo) = GetPreviousRange(from, to);

        var result = new List<WebsiteStatsZoneComparisonDTO>();

        foreach (var zone in settings.Zones.Where(z => z.Type == CdnZoneType.Website))
        {
            var (current, live) = await GetDailyData(zone, from, to);
            var (previous, _) = await GetDailyData(zone, previousFrom, previousTo);

            result.Add(new WebsiteStatsZoneComparisonDTO
            {
                PullZoneId = zone.Id,
                Name = string.IsNullOrWhiteSpace(zone.Name) ? zone.DisplayHost : zone.Name,
                Host = zone.DisplayHost,
                Current = SumDays(current),
                Previous = SumDays(previous),
                IncludesLiveData = live.Count > 0,
            });
        }

        return result;
    }

    /// <summary>
    ///   Gets a top list. When getting combined statistics of multiple zones, paths are prefixed with the zone
    ///   host to tell them apart.
    /// </summary>
    [HttpGet("{zoneId:long}/top")]
    public async Task<ActionResult<List<WebsiteStatsTopEntryDTO>>> GetTop([Required] long zoneId,
        [Required] WebsiteStatDimension dimension, [Required] DateOnly from, [Required] DateOnly to,
        [Range(1, 250)] int count = 20)
    {
        var zones = ResolveZones(zoneId);
        if (zones == null)
            return NotFound("Unknown zone");

        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        bool prefixWithHost = zones.Count > 1 && IsPathDimension(dimension);
        var zoneIds = zones.Select(z => z.Id).ToList();

        var stored = await database.WebsiteDailyDimensionStats.AsNoTracking()
            .Where(s => zoneIds.Contains(s.PullZoneId) && s.Dimension == dimension && s.Date >= from &&
                s.Date <= to)
            .GroupBy(s => new { s.PullZoneId, s.Key })
            .Select(g => new
            {
                g.Key.PullZoneId,
                g.Key.Key,
                Count = g.Sum(s => s.Count),
                Visitors = g.Sum(s => s.Visitors),
            })
            .ToListAsync();

        var entries = new Dictionary<string, WebsiteStatsTopEntryDTO>();

        foreach (var row in stored)
        {
            var zone = zones.First(z => z.Id == row.PullZoneId);
            AddTopEntry(entries, prefixWithHost ? zone.DisplayHost + row.Key : row.Key, row.Count, row.Visitors);
        }

        foreach (var zone in zones)
        {
            foreach (var (_, live) in await GetLiveDays(zone, from, to))
            {
                if (!live.Dimensions.TryGetValue(dimension, out var values))
                    continue;

                foreach (var (key, value) in values)
                    AddTopEntry(entries, prefixWithHost ? zone.DisplayHost + key : key, value.Count, value.Visitors);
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
        var zones = ResolveZones(zoneId);
        if (zones == null)
            return NotFound("Unknown zone");

        var rangeError = CheckRange(from, to);
        if (rangeError != null)
            return BadRequest(rangeError);

        var zoneIds = zones.Select(z => z.Id).ToList();

        var views = await database.PageDailyViews.AsNoTracking()
            .Where(v => zoneIds.Contains(v.PullZoneId) && v.Date >= from && v.Date <= to)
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
        var zones = ResolveZones(zoneId);
        if (zones == null)
            return NotFound("Unknown zone");

        var zoneIds = zones.Select(z => z.Id).ToList();

        var months = await database.WebsiteMonthlyStats.AsNoTracking().Where(m => zoneIds.Contains(m.PullZoneId))
            .ToListAsync();

        return months.GroupBy(m => m.Month).OrderByDescending(g => g.Key).Select(g =>
        {
            var dto = new WebsiteMonthlyStatsDTO
            {
                Month = g.Key,
                Days = g.Max(m => m.Days),
            };

            foreach (var month in g)
                dto.Counters.Add(ToDTO(month));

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

    /// <summary>
    ///   A single day is compared to the same weekday on the previous week, longer ranges to the previous period
    /// </summary>
    private static (DateOnly From, DateOnly To) GetPreviousRange(DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        var previousFrom = days == 1 ? from.AddDays(-7) : from.AddDays(-days);
        return (previousFrom, previousFrom.AddDays(days - 1));
    }

    private static bool IsPathDimension(WebsiteStatDimension dimension)
    {
        return dimension is WebsiteStatDimension.Page or WebsiteStatDimension.EntryPage or
            WebsiteStatDimension.ExitPage or WebsiteStatDimension.NotFoundPath;
    }

    private static void AddTopEntry(Dictionary<string, WebsiteStatsTopEntryDTO> entries, string key, long count,
        long visitors)
    {
        if (!entries.TryGetValue(key, out var entry))
        {
            entry = new WebsiteStatsTopEntryDTO { Key = key };
            entries[key] = entry;
        }

        entry.Count += count;
        entry.Visitors += visitors;
    }

    private static SortedDictionary<DateOnly, WebsiteStatsCountersDTO?> CreateEmptyDays(DateOnly from, DateOnly to)
    {
        var result = new SortedDictionary<DateOnly, WebsiteStatsCountersDTO?>();

        for (var day = from; day <= to; day = day.AddDays(1))
            result[day] = null;

        return result;
    }

    private static void MergeDays(SortedDictionary<DateOnly, WebsiteStatsCountersDTO?> target,
        SortedDictionary<DateOnly, WebsiteStatsCountersDTO?> source)
    {
        foreach (var (day, stats) in source)
        {
            if (stats == null)
                continue;

            var existing = target.GetValueOrDefault(day);
            if (existing == null)
            {
                existing = new WebsiteStatsCountersDTO();
                target[day] = existing;
            }

            existing.Add(stats);
        }
    }

    private static WebsiteStatsCountersDTO SumDays(SortedDictionary<DateOnly, WebsiteStatsCountersDTO?> days)
    {
        var result = new WebsiteStatsCountersDTO();

        foreach (var (_, stats) in days)
        {
            if (stats != null)
                result.Add(stats);
        }

        return result;
    }

    private static List<WebsiteStatsPointDTO> SumSeries(List<WebsiteStatsPointDTO>? target,
        List<WebsiteStatsPointDTO> source)
    {
        if (target == null)
            return source;

        for (int i = 0; i < target.Count && i < source.Count; ++i)
        {
            target[i].PageViews += source[i].PageViews;
            target[i].Visitors += source[i].Visitors;
            target[i].Requests += source[i].Requests;
            target[i].BytesSent += source[i].BytesSent;
            target[i].BotRequests += source[i].BotRequests;
        }

        return target;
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
    ///   Gets the zones to show statistics for
    /// </summary>
    /// <returns>The zones or null if the ID is not valid</returns>
    private List<CdnZoneSettings>? ResolveZones(long zoneId)
    {
        if (zoneId == CdnZoneInfoDTO.AllWebsiteZonesId)
        {
            var websites = settings.Zones.Where(z => z.Type == CdnZoneType.Website).ToList();
            return websites.Count > 0 ? websites : null;
        }

        var zone = settings.GetZone(zoneId);
        return zone == null ? null : [zone];
    }

    /// <summary>
    ///   Gets per day counters for a range. Days that are not aggregated yet are calculated live.
    /// </summary>
    /// <returns>Data for each day (null if no data) and the live calculated days</returns>
    private async Task<(SortedDictionary<DateOnly, WebsiteStatsCountersDTO?> Days,
        Dictionary<DateOnly, CdnAggregationResult> Live)> GetDailyData(CdnZoneSettings zone, DateOnly from,
        DateOnly to)
    {
        var result = CreateEmptyDays(from, to);

        var stored = await database.WebsiteDailyStats.AsNoTracking()
            .Where(s => s.PullZoneId == zone.Id && s.Date >= from && s.Date <= to).ToListAsync();

        foreach (var day in stored)
            result[day.Date] = ToDTO(day);

        var live = await GetLiveDays(zone, from, to);

        foreach (var (day, data) in live)
            result[day] = ToDTO(data.Counters);

        return (result, live);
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

                return await aggregation.AggregateRange(zone, start, start.AddDays(1), CancellationToken.None);
            });

            if (data != null)
                result[day] = data;
        }

        return result;
    }
}
