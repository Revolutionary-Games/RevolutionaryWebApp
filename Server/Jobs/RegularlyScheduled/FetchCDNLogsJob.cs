namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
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
using SharedBase.Utilities;

/// <summary>
///   Fetches new request logs from the CDN for all configured pull zones
/// </summary>
[DisableConcurrentExecution(1800)]
public class FetchCDNLogsJob : IJob
{
    private static readonly TimeSpan MaxSliceLength = TimeSpan.FromHours(1);

    private readonly ILogger<FetchCDNLogsJob> logger;
    private readonly ApplicationDbContext database;
    private readonly CdnLogSettings settings;
    private readonly CdnLogClassifier classifier;
    private readonly IBunnyLogAPI logAPI;
    private readonly IBackgroundJobClient jobClient;

    private readonly Dictionary<string, long> userAgentIds = new();
    private readonly Dictionary<long, CdnClientType> userAgentTypes = new();
    private readonly Dictionary<DateOnly, byte[]> salts = new();
    private readonly HashSet<int> knownNetworks = new();

    public FetchCDNLogsJob(ILogger<FetchCDNLogsJob> logger, ApplicationDbContext database, CdnLogSettings settings,
        CdnLogClassifier classifier, IBunnyLogAPI logAPI, IBackgroundJobClient jobClient)
    {
        this.logger = logger;
        this.database = database;
        this.settings = settings;
        this.classifier = classifier;
        this.logAPI = logAPI;
        this.jobClient = jobClient;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.Zones.Count < 1)
            return;

        if (!logAPI.Configured)
        {
            logger.LogWarning("CDN log fetching is enabled but no Bunny API key is configured");
            return;
        }

        database.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

        bool newDownloadData = false;

        foreach (var zone in settings.Zones)
        {
            try
            {
                var added = await FetchZone(zone, cancellationToken);

                if (added > 0 && zone.Type == CdnZoneType.Download)
                    newDownloadData = true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Failed to fetch CDN logs for zone {ZoneId}", zone.Id);
                await RecordError(zone, e);
            }
        }

        if (newDownloadData)
            jobClient.Enqueue<CheckDownloadAbuseJob>(x => x.Execute(CancellationToken.None));
    }

    /// <summary>
    ///   Converts and stores fetched log entries. Doesn't save the changes.
    /// </summary>
    /// <returns>The number of new entries</returns>
    public async Task<int> StoreEntries(CdnZoneSettings zone, IReadOnlyCollection<BunnyLogEntry> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count < 1)
            return 0;

        var parsed = new Dictionary<Guid, BunnyLogEntry>();

        foreach (var entry in entries)
        {
            if (!Guid.TryParse(entry.RequestId, out var requestId))
            {
                logger.LogWarning("Skipping CDN log entry with invalid request ID: {RequestId}",
                    entry.RequestId.Truncate(50));
                continue;
            }

            parsed.TryAdd(requestId, entry);
        }

        var ids = parsed.Keys.ToList();
        var existing = await database.CdnRequestLogs.Where(r => ids.Contains(r.RequestId)).Select(r => r.RequestId)
            .ToListAsync(cancellationToken);

        foreach (var id in existing)
            parsed.Remove(id);

        if (parsed.Count < 1)
            return 0;

        await EnsureUserAgentsExist(parsed.Values.Select(e => e.UserAgent ?? string.Empty), cancellationToken);
        await EnsureNetworksExist(parsed.Values, cancellationToken);

        var newRows = new List<CdnRequestLog>();

        foreach (var (requestId, entry) in parsed)
        {
            var timestamp = entry.Timestamp.UtcDateTime;
            var userAgent = entry.UserAgent ?? string.Empty;
            var path = CdnLogClassifier.ParsePath(entry.Path, out var tokenHash, out var tokenExpires);
            var ipPrefix = CdnLogClassifier.GetIpPrefix(entry.RemoteIp);
            var countryCode = string.IsNullOrWhiteSpace(entry.CountryCode) ? null : entry.CountryCode.Truncate(8);
            var ja4 = string.IsNullOrWhiteSpace(entry.Ja4Fingerprint) ?
                null :
                entry.Ja4Fingerprint.Truncate(AppInfo.MaxCdnJa4Length);

            var salt = await GetSalt(DateOnly.FromDateTime(timestamp), cancellationToken);
            var userAgentId = userAgentIds[CdnLogClassifier.HashUserAgent(userAgent)];

            newRows.Add(new CdnRequestLog
            {
                RequestId = requestId,
                PullZoneId = zone.Id,
                Timestamp = timestamp,
                StatusCode = entry.StatusCode,
                CacheStatus = string.IsNullOrEmpty(entry.CacheStatus) ?
                    null :
                    entry.CacheStatus.Truncate(AppInfo.MaxCdnCacheStatusLength),
                BytesSent = entry.BytesSent,
                Path = path,
                TokenHash = zone.Type == CdnZoneType.Download ? tokenHash : null,
                TokenExpires = zone.Type == CdnZoneType.Download ? tokenExpires : null,
                Referrer = CdnLogClassifier.NormalizeReferrer(entry.Referer),
                CountryCode = countryCode,
                Asn = entry.Asn,
                Ja4 = ja4,

                // Address info is only kept for download zones where it is needed for abuse detection
                IpPrefix = zone.Type == CdnZoneType.Download ? ipPrefix : null,
                VisitorHash = CdnLogClassifier.ComputeVisitorHash(salt, zone.Id, ipPrefix, entry.Asn, countryCode,
                    ja4, userAgent),
                UserAgentId = userAgentId,
                Kind = classifier.ClassifyRequest(zone.Type, path, entry.StatusCode),
                ClientType = userAgentTypes[userAgentId],
            });
        }

        await database.CdnRequestLogs.AddRangeAsync(newRows, cancellationToken);
        return newRows.Count;
    }

    private async Task<int> FetchZone(CdnZoneSettings zone, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var state = await GetOrCreateState(zone, now, cancellationToken);

        var end = now - TimeSpan.FromMinutes(Math.Max(0, settings.FetchLagMinutes));
        var oldestAllowed = now - AppInfo.MaxCdnLogFetchAge;

        var start = state.FetchedUntil - TimeSpan.FromMinutes(Math.Max(0, settings.FetchOverlapMinutes));

        if (state.FetchedUntil < oldestAllowed)
        {
            logger.LogWarning("CDN logs for zone {ZoneId} have not been fetched since {FetchedUntil}, data is lost",
                zone.Id, state.FetchedUntil);

            var message = $"CDN request logs for zone {zone.Name} ({zone.Id}) between {state.FetchedUntil:u} and " +
                $"{oldestAllowed:u} could not be fetched as they are older than the CDN log retention period";

            await database.LogEntries.AddAsync(new LogEntry(message), cancellationToken);

            start = oldestAllowed;
        }

        if (start < oldestAllowed)
            start = oldestAllowed;

        int totalAdded = 0;

        while (start < end)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var sliceEnd = start + MaxSliceLength;
            if (sliceEnd > end)
                sliceEnd = end;

            var entries = await logAPI.GetLogs(zone.Id, start, sliceEnd, settings.FetchPageSize, cancellationToken);

            var added = await StoreEntries(zone, entries, cancellationToken);
            totalAdded += added;

            if (sliceEnd > state.FetchedUntil)
                state.FetchedUntil = sliceEnd;

            state.LastSuccessAt = DateTime.UtcNow;
            state.TotalFetchedRequests += added;

            await database.SaveChangesAsync(cancellationToken);

            // Don't keep all the inserted log rows tracked
            database.ChangeTracker.Clear();
            state = await database.CdnLogFetchStates.FirstAsync(s => s.PullZoneId == zone.Id, cancellationToken);

            start = sliceEnd;
        }

        if (totalAdded > 0)
        {
            logger.LogInformation("Fetched {Count} new CDN log entries for zone {ZoneId}", totalAdded, zone.Id);
        }

        return totalAdded;
    }

    private async Task<CdnLogFetchState> GetOrCreateState(CdnZoneSettings zone, DateTime now,
        CancellationToken cancellationToken)
    {
        var state = await database.CdnLogFetchStates.FirstOrDefaultAsync(s => s.PullZoneId == zone.Id,
            cancellationToken);

        if (state == null)
        {
            // Start a bit in the past for new zones to get some initial data
            state = new CdnLogFetchState(zone.Id)
            {
                ZoneType = zone.Type,
                FetchedUntil = now - TimeSpan.FromHours(1),
            };

            await database.CdnLogFetchStates.AddAsync(state, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
        }
        else if (state.ZoneType != zone.Type)
        {
            state.ZoneType = zone.Type;
        }

        return state;
    }

    private async Task RecordError(CdnZoneSettings zone, Exception exception)
    {
        try
        {
            database.ChangeTracker.Clear();

            var state = await database.CdnLogFetchStates.FirstOrDefaultAsync(s => s.PullZoneId == zone.Id);
            if (state == null)
                return;

            state.LastErrorAt = DateTime.UtcNow;
            state.LastError = exception.Message.Truncate(AppInfo.MaxCdnLogFetchErrorLength);
            await database.SaveChangesAsync();
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to save CDN log fetch error state");
        }
    }

    private async Task EnsureUserAgentsExist(IEnumerable<string> userAgents, CancellationToken cancellationToken)
    {
        var missing = new Dictionary<string, string>();

        foreach (var userAgent in userAgents)
        {
            var hash = CdnLogClassifier.HashUserAgent(userAgent);

            if (!userAgentIds.ContainsKey(hash))
                missing.TryAdd(hash, userAgent);
        }

        if (missing.Count < 1)
            return;

        var hashes = missing.Keys.ToList();

        var existing = await database.CdnUserAgents.AsNoTracking().Where(u => hashes.Contains(u.Hash))
            .Select(u => new { u.Id, u.Hash, u.ClientType }).ToListAsync(cancellationToken);

        foreach (var userAgent in existing)
        {
            userAgentIds[userAgent.Hash] = userAgent.Id;
            userAgentTypes[userAgent.Id] = userAgent.ClientType;
            missing.Remove(userAgent.Hash);
        }

        if (missing.Count < 1)
            return;

        var created = missing.Values.Select(classifier.ParseUserAgent).ToList();

        await database.CdnUserAgents.AddRangeAsync(created, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);

        foreach (var userAgent in created)
        {
            userAgentIds[userAgent.Hash] = userAgent.Id;
            userAgentTypes[userAgent.Id] = userAgent.ClientType;
        }
    }

    private async Task EnsureNetworksExist(IEnumerable<BunnyLogEntry> entries, CancellationToken cancellationToken)
    {
        var seen = new Dictionary<int, string>();

        foreach (var entry in entries)
        {
            if (entry.Asn == null || string.IsNullOrWhiteSpace(entry.AsnOrganization) ||
                knownNetworks.Contains(entry.Asn.Value))
            {
                continue;
            }

            seen.TryAdd(entry.Asn.Value, entry.AsnOrganization.Trim());
        }

        if (seen.Count < 1)
            return;

        var asns = seen.Keys.ToList();

        var existing = await database.CdnNetworks.AsNoTracking().Where(n => asns.Contains(n.Asn))
            .Select(n => n.Asn).ToListAsync(cancellationToken);

        foreach (var asn in existing)
        {
            knownNetworks.Add(asn);
            seen.Remove(asn);
        }

        foreach (var (asn, name) in seen)
        {
            await database.CdnNetworks.AddAsync(new CdnNetwork(asn, name.Truncate(AppInfo.MaxCdnNetworkNameLength)),
                cancellationToken);
            knownNetworks.Add(asn);
        }
    }

    private async Task<byte[]> GetSalt(DateOnly date, CancellationToken cancellationToken)
    {
        if (salts.TryGetValue(date, out var salt))
            return salt;

        var existing = await database.CdnVisitorSalts.AsNoTracking().FirstOrDefaultAsync(s => s.Date == date,
            cancellationToken);

        if (existing != null)
        {
            salts[date] = existing.Salt;
            return existing.Salt;
        }

        salt = RandomNumberGenerator.GetBytes(32);

        // Saved immediately to make sure the salt is not lost if processing fails afterwards
        var newSalt = new CdnVisitorSalt(date, salt);
        await database.CdnVisitorSalts.AddAsync(newSalt, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);

        salts[date] = salt;
        return salt;
    }
}
