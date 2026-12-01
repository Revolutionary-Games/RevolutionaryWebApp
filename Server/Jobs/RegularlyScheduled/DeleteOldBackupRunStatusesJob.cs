namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Shared;

/// <summary>
///   Deletes old backup run status reports. The legacy <see cref="Backup"/> records are intentionally not touched.
/// </summary>
[DisableConcurrentExecution(900)]
public class DeleteOldBackupRunStatusesJob : IJob
{
    private readonly ILogger<DeleteOldBackupRunStatusesJob> logger;
    private readonly ApplicationDbContext database;

    public DeleteOldBackupRunStatusesJob(ILogger<DeleteOldBackupRunStatusesJob> logger,
        ApplicationDbContext database)
    {
        this.logger = logger;
        this.database = database;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        var deleteCutoff = DateTime.UtcNow - AppInfo.DeleteBackupRunStatusesAfter;

        // See the comment in SessionCleanupJob
        database.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));

        var deleted = await database.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM backup_run_statuses WHERE finished_at < {deleteCutoff}", cancellationToken);

        if (deleted > 0)
            logger.LogInformation("Old backup run status clearing deleted: {Deleted} row(s)", deleted);
    }
}
