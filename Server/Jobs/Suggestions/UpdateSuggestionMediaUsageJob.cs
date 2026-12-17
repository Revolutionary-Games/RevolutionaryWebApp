namespace RevolutionaryWebApp.Server.Jobs.Suggestions;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Shared.Utilities;
using Utilities;

/// <summary>
///   Updates which media files a suggestion or a suggestion comment uses. This also maintains
///   <see cref="MediaFile.UnusedSince"/> so that orphaned user uploads can be cleaned up.
/// </summary>
[DisableConcurrentExecution(300)]
public class UpdateSuggestionMediaUsageJob
{
    private readonly ILogger<UpdateSuggestionMediaUsageJob> logger;
    private readonly ApplicationDbContext database;

    public UpdateSuggestionMediaUsageJob(ILogger<UpdateSuggestionMediaUsageJob> logger,
        ApplicationDbContext database)
    {
        this.logger = logger;
        this.database = database;
    }

    public static HashSet<Guid> FindMediaIds(params string?[] contents)
    {
        var result = new HashSet<Guid>();

        foreach (var content in contents)
        {
            if (string.IsNullOrEmpty(content))
                continue;

            foreach (var link in MediaLinkParser.FindDestinations(content))
            {
                if (Guid.TryParse(link.GlobalId, out var id))
                    result.Add(id);
            }
        }

        return result;
    }

    public async Task Execute(MediaFileUsage.UsageType usageType, long resourceId,
        CancellationToken cancellationToken)
    {
        HashSet<Guid> used;

        // Deleted content doesn't count as using media
        switch (usageType)
        {
            case MediaFileUsage.UsageType.Suggestion:
            {
                var suggestion = await database.Suggestions.AsNoTracking().Where(s => s.Id == resourceId)
                    .Select(s => new { s.Deleted, s.RawMarkdown, s.ResponseMarkdown })
                    .FirstOrDefaultAsync(cancellationToken);

                used = suggestion == null || suggestion.Deleted ?
                    [] :
                    FindMediaIds(suggestion.RawMarkdown, suggestion.ResponseMarkdown);
                break;
            }

            case MediaFileUsage.UsageType.SuggestionComment:
            {
                var comment = await database.SuggestionComments.AsNoTracking().Where(c => c.Id == resourceId)
                    .Select(c => new { c.Deleted, c.RawMarkdown }).FirstOrDefaultAsync(cancellationToken);

                used = comment == null || comment.Deleted ? [] : FindMediaIds(comment.RawMarkdown);
                break;
            }

            default:
                throw new ArgumentException("Unsupported usage type for suggestions", nameof(usageType));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        HashSet<Guid> existingMedia = used.Count == 0 ?
            [] :
            await MediaFileLifecycle.GetFilesForReference(database, [.. used]).AsNoTracking()
                .Where(file => !file.Deleted).Select(file => file.GlobalId).ToHashSetAsync(cancellationToken);

        var previous = await database.MediaFileUsages.AsNoTracking()
            .Where(u => u.UsedByResource == resourceId && u.Usage == usageType)
            .Select(u => u.MediaFileGuid).ToHashSetAsync(cancellationToken);

        var toAdd = existingMedia.Except(previous).ToList();
        var toRemove = previous.Except(existingMedia).ToList();

        if (toAdd.Count > 0)
        {
            await database.MediaFileUsages.AddRangeAsync(toAdd.Select(id => new MediaFileUsage
            {
                MediaFileGuid = id,
                UsedByResource = resourceId,
                Usage = usageType,
            }), cancellationToken);

            await database.SaveChangesAsync(cancellationToken);

            await database.MediaFiles.Where(file => toAdd.Contains(file.GlobalId) && file.UnusedSince != null)
                .ExecuteUpdateAsync(update => update.SetProperty(file => file.UnusedSince, (DateTime?)null),
                    cancellationToken);
        }

        if (toRemove.Count > 0)
        {
            await database.MediaFileUsages.Where(u => u.UsedByResource == resourceId && u.Usage == usageType &&
                toRemove.Contains(u.MediaFileGuid)).ExecuteDeleteAsync(cancellationToken);

            // Files that are no longer used anywhere start their unused period now
            var now = DateTime.UtcNow;
            await database.MediaFiles.Where(file => toRemove.Contains(file.GlobalId) && file.UnusedSince == null &&
                    !file.Usages.Any())
                .ExecuteUpdateAsync(update => update.SetProperty(file => file.UnusedSince, now), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        if (toAdd.Count > 0 || toRemove.Count > 0)
        {
            logger.LogInformation("Updated media usage of {Type} {Id}: {Added} added, {Removed} removed", usageType,
                resourceId, toAdd.Count, toRemove.Count);
        }
    }
}
