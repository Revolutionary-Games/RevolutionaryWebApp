namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Models;
using Shared.Models.Enums;

/// <summary>
///   Runs <see cref="CdnDayAggregator"/> on raw request logs stored in the database
/// </summary>
public class CdnStatisticsAggregation
{
    private readonly ApplicationDbContext database;
    private readonly CdnLogSettings settings;
    private readonly CdnLogClassifier classifier;

    public CdnStatisticsAggregation(ApplicationDbContext database, CdnLogSettings settings,
        CdnLogClassifier classifier)
    {
        this.database = database;
        this.settings = settings;
        this.classifier = classifier;
    }

    /// <summary>
    ///   Aggregates all request logs of a zone in a time range
    /// </summary>
    /// <param name="pullZoneId">Zone to aggregate</param>
    /// <param name="zoneType">Type of the zone</param>
    /// <param name="from">Start time (inclusive)</param>
    /// <param name="to">End time (exclusive)</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>The aggregated statistics</returns>
    public async Task<CdnAggregationResult> AggregateRange(long pullZoneId, CdnZoneType zoneType, DateTime from,
        DateTime to, CancellationToken cancellationToken)
    {
        var rows = database.CdnRequestLogs.AsNoTracking()
            .Where(r => r.PullZoneId == pullZoneId && r.Timestamp >= from && r.Timestamp < to);

        var suspiciousFingerprints = new HashSet<string>();

        if (settings.DetectFingerprintMismatch)
        {
            var fingerprintBrowsers = await rows
                .Where(r => r.Ja4 != null && r.UserAgent.ClientType == CdnClientType.Browser)
                .Select(r => new { r.Ja4, r.UserAgent.Name, r.UserAgent.OperatingSystem })
                .Distinct()
                .ToListAsync(cancellationToken);

            suspiciousFingerprints = CdnLogClassifier.FindMismatchedFingerprints(
                fingerprintBrowsers.Select(f => (f.Ja4!, f.Name, f.OperatingSystem)));
        }

        var userAgentIds = rows.Select(r => r.UserAgentId).Distinct();
        var userAgents = await database.CdnUserAgents.AsNoTracking().Where(u => userAgentIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        var asns = rows.Where(r => r.Asn != null).Select(r => r.Asn!.Value).Distinct();
        var networks = await database.CdnNetworks.AsNoTracking().Where(n => asns.Contains(n.Asn))
            .ToDictionaryAsync(n => n.Asn, n => n.Name, cancellationToken);

        var aggregator = new CdnDayAggregator(classifier, settings, zoneType, null, userAgents, networks,
            suspiciousFingerprints);

        var stream = rows.OrderBy(r => r.VisitorHash).ThenBy(r => r.Timestamp)
            .Select(r => new CdnAggregationRow(r.Timestamp, r.StatusCode, r.CacheStatus, r.BytesSent, r.Path,
                r.Referrer, r.CountryCode, r.Asn, r.Ja4, r.VisitorHash, r.UserAgentId, r.Kind, r.ClientType))
            .AsAsyncEnumerable();

        await foreach (var row in stream.WithCancellation(cancellationToken))
        {
            aggregator.Add(row);
        }

        return aggregator.Finish();
    }
}
