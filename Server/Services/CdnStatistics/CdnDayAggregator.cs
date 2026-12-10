namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;
using System.Linq;
using Models.CdnStatistics;
using Shared;
using Shared.Models.Enums;
using SharedBase.Utilities;

/// <summary>
///   Aggregates the raw request logs of a single zone (usually for a single day) into statistics. Rows need to be
///   added ordered by the visitor hash and then by timestamp so that each visitor can be processed at once without
///   needing to keep all of the data in memory.
/// </summary>
public class CdnDayAggregator
{
    public const string UnknownKey = "(unknown)";

    private readonly CdnLogClassifier classifier;
    private readonly CdnLogSettings settings;
    private readonly CdnZoneType zoneType;
    private readonly IReadOnlyCollection<string> zoneHosts;
    private readonly IReadOnlyDictionary<long, CdnUserAgent> userAgents;
    private readonly IReadOnlyDictionary<int, string> networks;
    private readonly IReadOnlySet<string> suspiciousFingerprints;
    private readonly TimeSpan sessionTimeout;

    private readonly CdnAggregationResult result = new();
    private readonly List<CdnAggregationRow> currentVisitorRows = new();

    private bool finished;

    /// <summary>
    ///   Creates a new aggregator
    /// </summary>
    /// <param name="classifier">Classifier for checking hosts and browsers</param>
    /// <param name="settings">Configuration</param>
    /// <param name="zoneType">Type of the zone the data is from</param>
    /// <param name="zoneHosts">Hosts of the zone (for detecting internal referrers)</param>
    /// <param name="userAgents">Info about all user agents referenced by the rows</param>
    /// <param name="networks">ASN names</param>
    /// <param name="suspiciousFingerprints">
    ///   TLS fingerprints that are used by clients pretending to be different browsers, these are considered bots
    /// </param>
    public CdnDayAggregator(CdnLogClassifier classifier, CdnLogSettings settings, CdnZoneType zoneType,
        IReadOnlyCollection<string> zoneHosts, IReadOnlyDictionary<long, CdnUserAgent> userAgents,
        IReadOnlyDictionary<int, string> networks, IReadOnlySet<string> suspiciousFingerprints)
    {
        this.classifier = classifier;
        this.settings = settings;
        this.zoneType = zoneType;
        this.zoneHosts = zoneHosts;
        this.userAgents = userAgents;
        this.networks = networks;
        this.suspiciousFingerprints = suspiciousFingerprints;
        sessionTimeout = TimeSpan.FromMinutes(Math.Max(1, settings.SessionTimeoutMinutes));
    }

    public void Add(CdnAggregationRow row)
    {
        if (finished)
            throw new InvalidOperationException("Aggregation is already finished");

        if (currentVisitorRows.Count > 0 && !currentVisitorRows[0].VisitorHash.AsSpan().SequenceEqual(row.VisitorHash))
        {
            ProcessVisitor();
            currentVisitorRows.Clear();
        }

        currentVisitorRows.Add(row);
    }

    public CdnAggregationResult Finish()
    {
        if (!finished)
        {
            if (currentVisitorRows.Count > 0)
                ProcessVisitor();

            currentVisitorRows.Clear();
            finished = true;
        }

        return result;
    }

    private static bool IsCacheHit(string? cacheStatus)
    {
        return cacheStatus is "HIT" or "STALE" or "UPDATING" or "REVALIDATED";
    }

    private static DateTime GetHour(DateTime time)
    {
        return new DateTime(time.Year, time.Month, time.Day, time.Hour, 0, 0, DateTimeKind.Utc);
    }

    private void ProcessVisitor()
    {
        var rows = currentVisitorRows;

        // Make sure the rows are in time order even if the caller only sorted by visitor
        rows.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

        userAgents.TryGetValue(rows[0].UserAgentId, out var userAgent);

        var clientType = rows[0].ClientType;

        int pageViews = 0;
        int assets = 0;
        int feedRequests = 0;
        bool suspiciousFingerprint = false;

        foreach (var row in rows)
        {
            switch (row.Kind)
            {
                case CdnRequestKind.Page:
                    ++pageViews;
                    break;
                case CdnRequestKind.Asset:
                    ++assets;
                    break;
                case CdnRequestKind.Feed:
                    ++feedRequests;
                    break;
            }

            if (row.Ja4 != null && suspiciousFingerprints.Contains(row.Ja4))
                suspiciousFingerprint = true;
        }

        if (clientType == CdnClientType.Browser)
        {
            if (suspiciousFingerprint || classifier.IsTooOldBrowser(userAgent?.Name, userAgent?.MajorVersion) ||
                (pageViews >= settings.CrawlerPageViewsWithoutAssets && assets == 0))
            {
                clientType = CdnClientType.SuspectedBot;
            }
        }

        bool isBot = clientType is CdnClientType.DeclaredBot or CdnClientType.SuspectedBot;
        bool isHuman = clientType == CdnClientType.Browser;

        var counters = result.Counters;

        foreach (var row in rows)
        {
            ++counters.Requests;
            counters.BytesSent += row.BytesSent;

            if (IsCacheHit(row.CacheStatus))
                ++counters.CachedRequests;

            switch (row.StatusCode)
            {
                case >= 200 and < 300:
                    ++counters.SuccessResponses;
                    break;
                case >= 300 and < 400:
                    ++counters.RedirectResponses;
                    break;
                case >= 400 and < 500:
                    ++counters.ClientErrorResponses;
                    break;
                case >= 500:
                    ++counters.ServerErrorResponses;
                    break;
            }

            var hour = result.GetHour(GetHour(row.Timestamp));
            ++hour.Requests;
            hour.BytesSent += row.BytesSent;

            if (isBot)
            {
                ++counters.BotRequests;
                ++hour.BotRequests;
            }

            if (row.Kind == CdnRequestKind.Feed)
                ++counters.FeedRequests;

            if (row.Kind == CdnRequestKind.NotFound)
            {
                ++counters.NotFoundRequests;

                // Bots scanning for vulnerable software cause a ton of 404s, so those are skipped to keep the
                // broken link info useful
                if (!isBot)
                {
                    result.AddDimension(WebsiteStatDimension.NotFoundPath, row.Path, 1, 0);

                    if (row.Referrer != null)
                        result.AddDimension(WebsiteStatDimension.NotFoundReferrer, row.Referrer, 1, 0);
                }
            }

            if (row.Kind == CdnRequestKind.Download && row.StatusCode == 200)
                ++counters.Downloads;
        }

        if (feedRequests > 0)
        {
            ++counters.FeedReaders;
            result.AddDimension(WebsiteStatDimension.FeedClient, userAgent?.Name ?? UnknownKey, feedRequests, 1);
        }

        if (isBot)
        {
            ++counters.BotVisitors;
            counters.BotPageViews += pageViews;

            var botName = clientType == CdnClientType.SuspectedBot ?
                $"(suspected) {userAgent?.Name ?? UnknownKey}" :
                userAgent?.Name ?? UnknownKey;

            result.AddDimension(WebsiteStatDimension.Bot, botName, rows.Count, 1);
        }

        if (zoneType == CdnZoneType.Download)
        {
            // In download zones all clients are counted as (most are launchers and scripts that aren't browsers)
            ProcessDownloadVisitor(rows, userAgent);
        }
        else if (isHuman && pageViews > 0)
        {
            ProcessHumanVisitor(rows, userAgent, pageViews);
        }
    }

    private void ProcessDownloadVisitor(List<CdnAggregationRow> rows, CdnUserAgent? userAgent)
    {
        var counters = result.Counters;
        ++counters.Visitors;

        var seenPaths = new HashSet<string>();
        var seenHours = new HashSet<DateTime>();

        foreach (var row in rows)
        {
            if (row.Kind != CdnRequestKind.Download || row.StatusCode is not (200 or 206))
                continue;

            result.AddDimension(WebsiteStatDimension.Page, row.Path, 1, seenPaths.Add(row.Path) ? 1 : 0);

            if (seenHours.Add(GetHour(row.Timestamp)))
                ++result.GetHour(GetHour(row.Timestamp)).Visitors;
        }

        AddVisitorDimensions(rows[0], userAgent, rows.Count);
    }

    private void ProcessHumanVisitor(List<CdnAggregationRow> rows, CdnUserAgent? userAgent, int pageViews)
    {
        var counters = result.Counters;
        ++counters.Visitors;
        counters.PageViews += pageViews;

        var seenPaths = new HashSet<string>();
        var seenHours = new HashSet<DateTime>();

        foreach (var row in rows)
        {
            if (row.Kind != CdnRequestKind.Page)
                continue;

            var path = CdnLogClassifier.NormalizePagePath(row.Path);
            result.AddDimension(WebsiteStatDimension.Page, path, 1, seenPaths.Add(path) ? 1 : 0);

            var hourStart = GetHour(row.Timestamp);
            var hour = result.GetHour(hourStart);
            ++hour.PageViews;

            if (seenHours.Add(hourStart))
                ++hour.Visitors;
        }

        AddVisitorDimensions(rows[0], userAgent, pageViews);

        // Split into sessions
        int sessionStart = 0;
        for (int i = 1; i <= rows.Count; ++i)
        {
            if (i == rows.Count || rows[i].Timestamp - rows[i - 1].Timestamp > sessionTimeout)
            {
                ProcessSession(rows, sessionStart, i);
                sessionStart = i;
            }
        }
    }

    private void AddVisitorDimensions(CdnAggregationRow row, CdnUserAgent? userAgent, int count)
    {
        result.AddDimension(WebsiteStatDimension.Country, row.CountryCode ?? UnknownKey, count, 1);
        result.AddDimension(WebsiteStatDimension.Browser, userAgent?.Name ?? UnknownKey, count, 1);
        result.AddDimension(WebsiteStatDimension.OperatingSystem, userAgent?.OperatingSystem ?? UnknownKey, count,
            1);
        result.AddDimension(WebsiteStatDimension.DeviceType,
            (userAgent?.DeviceType ?? CdnDeviceType.Unknown).ToString(), count, 1);

        string network;
        if (row.Asn == null)
        {
            network = UnknownKey;
        }
        else
        {
            network = networks.TryGetValue(row.Asn.Value, out var name) ? name : $"AS{row.Asn.Value}";
        }

        result.AddDimension(WebsiteStatDimension.Network, network, count, 1);
    }

    /// <param name="rows">All rows of the visitor</param>
    /// <param name="start">First row in the session</param>
    /// <param name="end">One past the last row in the session</param>
    private void ProcessSession(List<CdnAggregationRow> rows, int start, int end)
    {
        CdnAggregationRow? firstPage = null;
        CdnAggregationRow? lastPage = null;
        int pageViews = 0;

        for (int i = start; i < end; ++i)
        {
            if (rows[i].Kind != CdnRequestKind.Page)
                continue;

            firstPage ??= rows[i];
            lastPage = rows[i];
            ++pageViews;
        }

        if (firstPage == null || lastPage == null)
            return;

        var counters = result.Counters;
        ++counters.Sessions;

        if (pageViews == 1)
        {
            ++counters.BouncedSessions;
        }
        else
        {
            counters.TotalSessionSeconds += (long)(rows[end - 1].Timestamp - rows[start].Timestamp).TotalSeconds;
        }

        result.AddDimension(WebsiteStatDimension.EntryPage, CdnLogClassifier.NormalizePagePath(firstPage.Path), 1,
            1);
        result.AddDimension(WebsiteStatDimension.ExitPage, CdnLogClassifier.NormalizePagePath(lastPage.Path), 1, 1);

        var referrerHost = CdnLogClassifier.GetReferrerHost(firstPage.Referrer);

        if (firstPage.Referrer == null)
        {
            result.AddDimension(WebsiteStatDimension.ReferrerHost, CdnLogClassifier.DirectReferrer, 1, 1);
        }
        else if (classifier.IsOwnHost(referrerHost, zoneHosts))
        {
            result.AddDimension(WebsiteStatDimension.ReferrerHost, CdnLogClassifier.InternalReferrer, 1, 1);
        }
        else
        {
            result.AddDimension(WebsiteStatDimension.ReferrerHost, referrerHost ?? firstPage.Referrer, 1, 1);
            result.AddDimension(WebsiteStatDimension.ReferrerUrl, firstPage.Referrer, 1, 1);
        }
    }
}

/// <summary>
///   Result of aggregating CDN request logs
/// </summary>
public class CdnAggregationResult
{
    public WebsiteDailyStats Counters { get; } = new();

    public Dictionary<DateTime, WebsiteHourlyStats> Hours { get; } = new();

    /// <summary>
    ///   All dimension values (not limited to top entries)
    /// </summary>
    public Dictionary<WebsiteStatDimension, Dictionary<string, DimensionCount>> Dimensions { get; } = new();

    public WebsiteHourlyStats GetHour(DateTime hour)
    {
        if (!Hours.TryGetValue(hour, out var stats))
        {
            stats = new WebsiteHourlyStats { Hour = hour };
            Hours[hour] = stats;
        }

        return stats;
    }

    public void AddDimension(WebsiteStatDimension dimension, string key, long count, long visitors)
    {
        if (!Dimensions.TryGetValue(dimension, out var values))
        {
            values = new Dictionary<string, DimensionCount>();
            Dimensions[dimension] = values;
        }

        key = key.Truncate(AppInfo.MaxCdnDimensionKeyLength);

        if (!values.TryGetValue(key, out var existing))
        {
            existing = new DimensionCount();
            values[key] = existing;
        }

        existing.Count += count;
        existing.Visitors += visitors;
    }

    /// <summary>
    ///   Gets the top entries of a dimension
    /// </summary>
    public IEnumerable<KeyValuePair<string, DimensionCount>> GetTop(WebsiteStatDimension dimension, int count)
    {
        if (!Dimensions.TryGetValue(dimension, out var values))
            return [];

        return values.OrderByDescending(p => p.Value.Count).ThenByDescending(p => p.Value.Visitors)
            .ThenBy(p => p.Key, StringComparer.Ordinal).Take(count);
    }
}

public class DimensionCount
{
    public long Count { get; set; }
    public long Visitors { get; set; }
}
