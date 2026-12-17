namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Pages;
using Utilities;

/// <summary>
///   Deletes user uploaded images (for example images added to suggestions or comments) that have not been used
///   anywhere for a while. This cleans up images that were uploaded but then not posted, or that were removed from
///   the content using them.
/// </summary>
[DisableConcurrentExecution(1800)]
public class DeleteOrphanedUserUploadsJob : IJob
{
    public static readonly TimeSpan UnusedTimeBeforeDelete = TimeSpan.FromHours(72);

    private readonly ApplicationDbContext database;
    private readonly IBackgroundJobClient jobClient;
    private readonly ILogger<DeleteOrphanedUserUploadsJob> logger;

    public DeleteOrphanedUserUploadsJob(ApplicationDbContext database, IBackgroundJobClient jobClient,
        ILogger<DeleteOrphanedUserUploadsJob> logger)
    {
        this.database = database;
        this.jobClient = jobClient;
        this.logger = logger;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow - UnusedTimeBeforeDelete;

        var candidates = await database.MediaFiles.AsNoTracking()
            .Where(file => file.FolderId == MediaFolder.UserUploadsId && !file.Deleted && !file.Usages.Any() &&
                (file.UnusedSince ?? file.CreatedAt) < cutoff)
            .OrderBy(file => file.Id).Select(file => file.Id).ToListAsync(cancellationToken);

        int deleted = 0;

        foreach (var id in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await DeleteIfUnused(id, cutoff, cancellationToken))
                ++deleted;
        }

        if (deleted > 0)
            logger.LogInformation("Deleted {Count} orphaned user uploaded media files", deleted);
    }

    private async Task<bool> DeleteIfUnused(long id, DateTime cutoff, CancellationToken cancellationToken)
    {
        await using var transaction = await MediaFileLifecycle.BeginTransaction(database, cancellationToken);

        var file = await MediaFileLifecycle.FindForUpdate(database, id, cancellationToken);
        if (file == null || file.Deleted || (file.UnusedSince ?? file.CreatedAt) >= cutoff)
            return false;

        if (await database.MediaFileUsages.AnyAsync(u => u.MediaFileGuid == file.GlobalId, cancellationToken))
            return false;

        // The usage table is updated in the background, so double-check the actual content
        var usage = await MediaFileLifecycle.FindUsage(database, file, cancellationToken);
        if (usage != null)
        {
            logger.LogWarning("User upload {Id} has no usage records but is used by {Usage}, not deleting it", id,
                usage);
            return false;
        }

        // The database stores microsecond precision and the purge job checks the exact deletion time
        var ticks = DateTime.UtcNow.Ticks;
        var now = new DateTime(ticks - ticks % 10, DateTimeKind.Utc);

        file.Deleted = true;
        file.DeletedAt = now;
        file.UpdatedAt = now;
        await database.SaveChangesAsync(cancellationToken);

        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        // The file has already been unused for a long time, so it is purged right away
        jobClient.Enqueue<PurgeMediaFileJob>(job => job.Execute(id, now, true, CancellationToken.None));
        return true;
    }
}
