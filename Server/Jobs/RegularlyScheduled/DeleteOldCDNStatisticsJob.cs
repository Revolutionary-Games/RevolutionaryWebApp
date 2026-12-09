namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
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

/// <summary>
///   Deletes old raw CDN request logs and old daily statistics. Monthly statistics are kept forever.
/// </summary>
[DisableConcurrentExecution(1800)]
public class DeleteOldCDNStatisticsJob : IJob
{
    private readonly ILogger<DeleteOldCDNStatisticsJob> logger;
    private readonly ApplicationDbContext database;
    private readonly CdnLogSettings settings;

    public DeleteOldCDNStatisticsJob(ILogger<DeleteOldCDNStatisticsJob> logger, ApplicationDbContext database,
        CdnLogSettings settings)
    {
        this.logger = logger;
        this.database = database;
        this.settings = settings;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        database.Database.SetCommandTimeout(TimeSpan.FromMinutes(15));

        var now = DateTime.UtcNow;
        var rawCutoff = now - TimeSpan.FromDays(Math.Max(1, settings.RawRetentionDays));

        var deletedRaw = await database.CdnRequestLogs.Where(r => r.Timestamp < rawCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        // User agents that are no longer referenced by any request
        var deletedUserAgents = await database.CdnUserAgents
            .Where(u => u.FirstSeen < rawCutoff && !u.Requests.Any())
            .ExecuteDeleteAsync(cancellationToken);

        var saltCutoff = DateOnly.FromDateTime(now - AppInfo.DeleteCdnVisitorSaltsAfter);
        await database.CdnVisitorSalts.Where(s => s.Date < saltCutoff).ExecuteDeleteAsync(cancellationToken);

        var dailyCutoffTime = now - AppInfo.DeleteDailyWebsiteStatisticsAfter;
        var dailyCutoff = DateOnly.FromDateTime(dailyCutoffTime);

        var deletedDaily = await database.WebsiteDailyStats.Where(s => s.Date < dailyCutoff)
            .ExecuteDeleteAsync(cancellationToken);
        await database.WebsiteHourlyStats.Where(s => s.Hour < dailyCutoffTime).ExecuteDeleteAsync(cancellationToken);
        await database.WebsiteDailyDimensionStats.Where(s => s.Date < dailyCutoff)
            .ExecuteDeleteAsync(cancellationToken);
        await database.PageDailyViews.Where(s => s.Date < dailyCutoff).ExecuteDeleteAsync(cancellationToken);

        var alertCutoff = now - AppInfo.DeleteDownloadAbuseAlertsAfter;
        await database.DownloadAbuseAlerts.Where(a => a.CreatedAt < alertCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        if (deletedRaw > 0 || deletedDaily > 0)
        {
            logger.LogInformation(
                "Deleted {Raw} old CDN request log(s), {UserAgents} user agent(s) and {Daily} daily statistic(s)",
                deletedRaw, deletedUserAgents, deletedDaily);
        }
    }
}
