namespace RevolutionaryWebApp.Server.Jobs;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Models;
using Models.CdnStatistics;
using Services;
using Services.CdnStatistics;
using Shared.Models.Enums;
using SharedBase.Utilities;
using Utilities;

/// <summary>
///   Checks the download zone request logs for download tokens that are used too much (for example, temporary
///   download links that were shared with other people)
/// </summary>
[DisableConcurrentExecution(600)]
public class CheckDownloadAbuseJob
{
    public const string DiscordHookName = "DownloadAbuseAlerts";

    private readonly ILogger<CheckDownloadAbuseJob> logger;
    private readonly ApplicationDbContext database;
    private readonly CdnLogSettings settings;
    private readonly IDownloadTokenRecorder tokenRecorder;
    private readonly IBackgroundJobClient jobClient;
    private readonly IConfiguration configuration;

    public CheckDownloadAbuseJob(ILogger<CheckDownloadAbuseJob> logger, ApplicationDbContext database,
        CdnLogSettings settings, IDownloadTokenRecorder tokenRecorder, IBackgroundJobClient jobClient,
        IConfiguration configuration)
    {
        this.logger = logger;
        this.database = database;
        this.settings = settings;
        this.tokenRecorder = tokenRecorder;
        this.jobClient = jobClient;
        this.configuration = configuration;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        var zones = settings.Zones.Where(z => z.Type == CdnZoneType.Download).Select(z => z.Id).ToList();
        if (!settings.Enabled || zones.Count < 1)
            return;

        var rules = settings.DownloadAbuse;
        var since = DateTime.UtcNow - TimeSpan.FromHours(Math.Max(1, rules.LookbackHours));

        database.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

        var tokenRows = database.CdnRequestLogs.AsNoTracking()
            .Where(r => zones.Contains(r.PullZoneId) && r.Timestamp >= since && r.TokenHash != null);

        // First find candidate tokens with cheap rules that are always at least as permissive as the real ones
        var candidates = await tokenRows.GroupBy(r => r.TokenHash)
            .Select(g => new
            {
                TokenHash = g.Key!,
                Requests = g.Count(),
                Addresses = g.Select(r => r.IpPrefix).Distinct().Count(),
                Networks = g.Select(r => r.Asn).Distinct().Count(),
                ExpiredUses = g.Count(r => r.StatusCode == 403 && r.TokenExpires != null &&
                    r.Timestamp > r.TokenExpires),
            })
            .Where(t => t.Requests > rules.MaxDownloads || t.Addresses > rules.MaxAddresses ||
                t.Networks > rules.MaxNetworks || t.ExpiredUses > rules.MaxExpiredUses)
            .Select(t => t.TokenHash)
            .ToListAsync(cancellationToken);

        if (candidates.Count < 1)
            return;

        var usages = await LoadUsages(candidates, since, cancellationToken);
        var issued = await tokenRecorder.GetIssuedTokens(candidates);

        var existingAlerts = await database.DownloadAbuseAlerts.Where(a => candidates.Contains(a.TokenHash))
            .ToDictionaryAsync(a => a.TokenHash, cancellationToken);

        var networkNames = await LoadNetworkNames(usages.Values, cancellationToken);

        var newAlerts = new List<DownloadAbuseAlert>();

        foreach (var usage in usages.Values)
        {
            issued.TryGetValue(usage.TokenHash, out var issuedInfo);

            var reasons = DownloadAbuseDetector.Evaluate(usage, issuedInfo?.FileSize, rules, out var estimated);

            existingAlerts.TryGetValue(usage.TokenHash, out var alert);

            if (reasons == DownloadAbuseReason.None && alert == null)
                continue;

            if (alert == null)
            {
                alert = new DownloadAbuseAlert
                {
                    TokenHash = usage.TokenHash,
                };

                await database.DownloadAbuseAlerts.AddAsync(alert, cancellationToken);
                newAlerts.Add(alert);
            }
            else if ((reasons & ~alert.Reasons) != DownloadAbuseReason.None && alert.Acknowledged)
            {
                // Re-open acknowledged alerts if new problems are found
                alert.Acknowledged = false;
                alert.AcknowledgedAt = null;
                alert.AcknowledgedById = null;
            }

            ApplyUsage(alert, usage, issuedInfo, reasons | alert.Reasons, estimated, networkNames);
        }

        await database.SaveChangesAsync(cancellationToken);

        if (newAlerts.Count > 0)
        {
            logger.LogWarning("Detected {Count} new potential download link abuse cases", newAlerts.Count);
            await NotifyAboutNewAlerts(newAlerts, cancellationToken);
        }
    }

    private static void ApplyUsage(DownloadAbuseAlert alert, DownloadTokenUsage usage,
        IssuedDownloadTokenInfo? issuedInfo, DownloadAbuseReason reasons, double estimated,
        IReadOnlyDictionary<int, string> networkNames)
    {
        alert.PullZoneId = usage.PullZoneId;
        alert.Path = usage.Path;
        alert.Reasons = reasons;
        alert.EstimatedDownloads = Math.Round(estimated, 2);
        alert.Requests = usage.Requests;
        alert.BytesSent = usage.BytesSent;
        alert.DistinctAddresses = DownloadAbuseDetector.CountDistinctAddresses(usage.Addresses);
        alert.DistinctNetworks = usage.Networks.Count;
        alert.DistinctCountries = usage.Countries.Count;
        alert.ExpiredUses = usage.ExpiredUses;
        alert.Addresses = string.Join(", ", usage.Addresses.Order()).Truncate(1000);
        alert.Countries = string.Join(", ", usage.Countries.Order()).Truncate(500);
        alert.Networks = string.Join(", ",
                usage.Networks.Order().Select(n => networkNames.TryGetValue(n, out var name) ? name : $"AS{n}"))
            .Truncate(1000);
        alert.FirstSeen = usage.FirstSeen;
        alert.LastSeen = usage.LastSeen;
        alert.TokenExpires = usage.TokenExpires ?? issuedInfo?.ExpiresAt;
        alert.UpdatedAt = DateTime.UtcNow;

        if (issuedInfo != null)
        {
            alert.UserId ??= issuedInfo.UserId;
            alert.IssuedToAddress ??= issuedInfo.Address;
            alert.IssuedAt ??= issuedInfo.IssuedAt;
            alert.FileSize ??= issuedInfo.FileSize;
        }
    }

    private async Task<Dictionary<string, DownloadTokenUsage>> LoadUsages(List<string> tokenHashes, DateTime since,
        CancellationToken cancellationToken)
    {
        var rows = await database.CdnRequestLogs.AsNoTracking()
            .Where(r => r.TokenHash != null && tokenHashes.Contains(r.TokenHash) && r.Timestamp >= since)
            .Select(r => new
            {
                r.TokenHash, r.PullZoneId, r.Timestamp, r.StatusCode, r.BytesSent, r.Path, r.TokenExpires,
                r.IpPrefix, r.Asn, r.CountryCode,
            })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<string, DownloadTokenUsage>();

        foreach (var row in rows)
        {
            if (!result.TryGetValue(row.TokenHash!, out var usage))
            {
                usage = new DownloadTokenUsage(row.TokenHash!)
                {
                    PullZoneId = row.PullZoneId,
                    Path = row.Path,
                    FirstSeen = row.Timestamp,
                    LastSeen = row.Timestamp,
                    TokenExpires = row.TokenExpires,
                };
                result[row.TokenHash!] = usage;
            }

            ++usage.Requests;
            usage.BytesSent += row.BytesSent;

            if (row.StatusCode == 200)
            {
                ++usage.FullResponses;
                if (usage.LargestFullResponse == null || row.BytesSent > usage.LargestFullResponse)
                    usage.LargestFullResponse = row.BytesSent;
            }

            if (row.StatusCode == 403 && row.TokenExpires != null && row.Timestamp > row.TokenExpires)
                ++usage.ExpiredUses;

            if (row.Timestamp < usage.FirstSeen)
                usage.FirstSeen = row.Timestamp;

            if (row.Timestamp > usage.LastSeen)
                usage.LastSeen = row.Timestamp;

            if (row.IpPrefix != null)
                usage.Addresses.Add(row.IpPrefix);

            if (row.Asn != null)
                usage.Networks.Add(row.Asn.Value);

            if (row.CountryCode != null)
                usage.Countries.Add(row.CountryCode);
        }

        return result;
    }

    private async Task<Dictionary<int, string>> LoadNetworkNames(IEnumerable<DownloadTokenUsage> usages,
        CancellationToken cancellationToken)
    {
        var asns = usages.SelectMany(u => u.Networks).Distinct().ToList();

        return await database.CdnNetworks.AsNoTracking().Where(n => asns.Contains(n.Asn))
            .ToDictionaryAsync(n => n.Asn, n => n.Name, cancellationToken);
    }

    private async Task NotifyAboutNewAlerts(List<DownloadAbuseAlert> alerts, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration[$"Discord:{DiscordHookName}"]))
            return;

        var userIds = alerts.Where(a => a.UserId != null).Select(a => a.UserId!.Value).Distinct().ToList();
        var userNames = await database.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.UserName, cancellationToken);

        var builder = new StringBuilder();
        builder.Append(alerts.Count == 1 ?
            "Potential download link abuse detected:\n" :
            $"{alerts.Count} potential download link abuse cases detected:\n");

        foreach (var alert in alerts.Take(10))
        {
            var user = alert.UserId != null && userNames.TryGetValue(alert.UserId.Value, out var name) ?
                name :
                "unknown or not logged in user";

            builder.Append(CultureInfo.InvariantCulture,
                $"- `{alert.Path.Truncate(100)}` issued to {user}: ~{alert.EstimatedDownloads:F1} downloads from " +
                $"{alert.DistinctAddresses} address(es), {alert.DistinctNetworks} network(s) ({alert.Countries}). " +
                $"Reasons: {alert.Reasons}\n");
        }

        if (alerts.Count > 10)
            builder.Append($"- and {alerts.Count - 10} more\n");

        builder.Append($"See: {new Uri(configuration.GetBaseUrl(), "statistics")}");

        var message = builder.ToString();
        jobClient.Enqueue<SendDiscordWebhookMessageJob>(job =>
            job.Execute(DiscordHookName, message, CancellationToken.None));
    }
}
