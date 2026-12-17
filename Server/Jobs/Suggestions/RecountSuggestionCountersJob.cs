namespace RevolutionaryWebApp.Server.Jobs.Suggestions;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Models;
using Services.Suggestions;

/// <summary>
///   Recalculates the denormalized vote and comment counts of suggestions, for example after moderation removed
///   content of a user
/// </summary>
public class RecountSuggestionCountersJob
{
    private readonly ApplicationDbContext database;
    private readonly SuggestionPageCache pageCache;

    public RecountSuggestionCountersJob(ApplicationDbContext database, SuggestionPageCache pageCache)
    {
        this.database = database;
        this.pageCache = pageCache;
    }

    public async Task Execute(long[] suggestionIds, CancellationToken cancellationToken)
    {
        if (suggestionIds.Length < 1)
            return;

        await database.Suggestions.Where(s => suggestionIds.Contains(s.Id)).ExecuteUpdateAsync(update => update
            .SetProperty(s => s.VoteCount, s => s.Votes.Count)
            .SetProperty(s => s.CommentCount, s => s.Comments.Count(c => !c.Deleted && !c.Hidden)), cancellationToken);

        await pageCache.InvalidateAll();
    }
}
