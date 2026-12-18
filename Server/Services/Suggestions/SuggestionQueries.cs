namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Models;
using Models.Suggestions;
using Shared.Models.Enums;

/// <summary>
///   Read-only database queries for the suggestions pages
/// </summary>
public static partial class SuggestionQueries
{
    public const int MaxSearchLength = 120;
    public const int MaxSearchWords = 8;

    /// <summary>
    ///   Suggestions visible to the given viewer
    /// </summary>
    public static IQueryable<Suggestion> Visible(ApplicationDbContext database, User? viewer)
    {
        var query = database.Suggestions.AsNoTracking().Where(s => !s.Deleted);

        if (!SuggestionService.CanManage(viewer))
            query = query.Where(s => !s.Hidden);

        return query;
    }

    public static async Task<SuggestionListResult> List(ApplicationDbContext database, SuggestionListQuery request,
        User? viewer, CancellationToken cancellationToken)
    {
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var page = Math.Max(request.Page, 0);

        var query = Visible(database, viewer);

        if (request.Statuses.Count > 0)
        {
            var statuses = request.Statuses.Distinct().ToList();
            query = query.Where(s => statuses.Contains(s.Status));
        }
        else
        {
            query = query.Where(s => s.Status == SuggestionStatus.Open || s.Status == SuggestionStatus.Planned ||
                s.Status == SuggestionStatus.Started);
        }

        var includePrivateTags = SuggestionService.CanManage(viewer);
        foreach (var tag in request.TagSlugs.Distinct().Take(10))
        {
            query = query.Where(s => s.Tags.Any(t => t.Slug == tag && (includePrivateTags || !t.IsPrivate)));
        }

        if (request.View is SuggestionListView.MyVotes or SuggestionListView.MyPosts)
        {
            if (viewer == null)
                return new SuggestionListResult([], 0, page, pageSize);

            var viewerId = viewer.Id;
            query = request.View == SuggestionListView.MyVotes ?
                query.Where(s => s.Votes.Any(v => v.UserId == viewerId)) :
                query.Where(s => s.AuthorId == viewerId);
        }

        var tsQuery = BuildTextSearchQuery(request.Search);

        IQueryable<Suggestion> ordered;

        // False positive: these EF.Functions calls are translated to SQL
        // ReSharper disable EntityFramework.ClientSideDbFunctionCall
        if (tsQuery != null)
        {
            query = query.Where(s =>
                s.SearchVector!.Matches(EF.Functions.ToTsQuery(SuggestionModelConfiguration.SearchConfiguration,
                    tsQuery)));

            ordered = query.OrderByDescending(s =>
                    s.SearchVector!.Rank(EF.Functions.ToTsQuery(SuggestionModelConfiguration.SearchConfiguration,
                        tsQuery)))
                .ThenByDescending(s => s.VoteCount + s.ImportedVoteCount).ThenByDescending(s => s.Id);
        }

        // ReSharper restore EntityFramework.ClientSideDbFunctionCall
        else
        {
            ordered = ApplyViewOrder(query, request.View);
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await ordered.Skip(page * pageSize).Take(pageSize)
            .Include(s => s.Tags.Where(t => includePrivateTags || !t.IsPrivate))
            .Include(s => s.Author)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return new SuggestionListResult(items, total, page, pageSize);
    }

    /// <summary>
    ///   Finds existing suggestions similar to a title (for duplicate prevention when posting)
    /// </summary>
    public static async Task<List<Suggestion>> FindSimilar(ApplicationDbContext database, string title,
        User? viewer, int limit, CancellationToken cancellationToken)
    {
        var tsQuery = BuildTextSearchQuery(title, true);
        if (tsQuery == null)
            return [];

        // ReSharper disable EntityFramework.ClientSideDbFunctionCall
        return await Visible(database, viewer)
            .Where(s => s.SearchVector!.Matches(
                EF.Functions.ToTsQuery(SuggestionModelConfiguration.SearchConfiguration, tsQuery)))
            .OrderByDescending(s => s.SearchVector!.Rank(
                EF.Functions.ToTsQuery(SuggestionModelConfiguration.SearchConfiguration, tsQuery)))
            .ThenByDescending(s => s.VoteCount + s.ImportedVoteCount)
            .Take(limit)
            .ToListAsync(cancellationToken);

        // ReSharper restore EntityFramework.ClientSideDbFunctionCall
    }

    public static async Task<Dictionary<SuggestionStatus, int>> CountPerStatus(ApplicationDbContext database,
        User? viewer, CancellationToken cancellationToken)
    {
        var counts = await Visible(database, viewer).GroupBy(s => s.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);

        return counts.ToDictionary(c => c.Status, c => c.Count);
    }

    /// <summary>
    ///   Gets the tags that the viewer is allowed to see (private tags are only visible to developers)
    /// </summary>
    public static async Task<List<SuggestionTag>> GetTags(ApplicationDbContext database, User? viewer,
        CancellationToken cancellationToken)
    {
        var query = database.SuggestionTags.AsNoTracking();

        if (!SuggestionService.CanManage(viewer))
            query = query.Where(t => !t.IsPrivate);

        return await query.OrderBy(t => t.SortOrder).ThenBy(t => t.Name).ToListAsync(cancellationToken);
    }

    /// <summary>
    ///   Gets the URL slug of a suggestion
    /// </summary>
    /// <returns>The suggestion's slug or null if it doesn't exist</returns>
    public static async Task<string?> GetSlug(ApplicationDbContext database, long suggestionId,
        CancellationToken cancellationToken)
    {
        return await database.Suggestions.AsNoTracking().Where(s => s.Id == suggestionId).Select(s => s.Slug)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    ///   Gets the slug of a suggestion if the viewer can see it
    /// </summary>
    /// <returns>The slug or null if the suggestion doesn't exist or is not visible to the viewer</returns>
    public static async Task<string?> GetVisibleSlug(ApplicationDbContext database, long suggestionId, User? viewer,
        CancellationToken cancellationToken)
    {
        return await Visible(database, viewer).Where(s => s.Id == suggestionId).Select(s => s.Slug)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    ///   Gets the suggestion a comment is on
    /// </summary>
    /// <returns>The ID of the suggestion the comment is on or null if the comment doesn't exist</returns>
    public static async Task<long?> GetCommentSuggestionId(ApplicationDbContext database, long commentId,
        CancellationToken cancellationToken)
    {
        return await database.SuggestionComments.AsNoTracking().Where(c => c.Id == commentId)
            .Select(c => (long?)c.SuggestionId).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    ///   Finds which of the suggestions the viewer has voted on
    /// </summary>
    /// <returns>The subset of the suggestions the viewer has voted on</returns>
    public static async Task<HashSet<long>> GetVotedSuggestions(ApplicationDbContext database, User? viewer,
        IEnumerable<long> suggestionIds, CancellationToken cancellationToken)
    {
        if (viewer == null)
            return [];

        var ids = suggestionIds.ToList();
        var voted = await database.SuggestionVotes.AsNoTracking()
            .Where(v => v.UserId == viewer.Id && ids.Contains(v.SuggestionId)).Select(v => v.SuggestionId)
            .ToListAsync(cancellationToken);

        return voted.ToHashSet();
    }

    /// <summary>
    ///   Loads everything shown on a single suggestion's page
    /// </summary>
    /// <returns>The data or null if the suggestion doesn't exist or isn't visible to the viewer</returns>
    public static async Task<SuggestionPageData?> LoadPage(ApplicationDbContext database, long id, User? viewer,
        int maxVoters, CancellationToken cancellationToken)
    {
        var suggestion = await Visible(database, viewer).Include(s => s.Tags)
            .Include(s => s.Author).Include(s => s.RespondedBy).Include(s => s.DuplicateOf)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion == null)
            return null;

        var manager = SuggestionService.CanManage(viewer);

        if (!manager)
        {
            foreach (var tag in suggestion.Tags.Where(t => t.IsPrivate).ToList())
                suggestion.Tags.Remove(tag);
        }

        var commentQuery = database.SuggestionComments.AsNoTracking()
            .Where(c => c.SuggestionId == id && !c.Deleted);
        if (!manager)
            commentQuery = commentQuery.Where(c => !c.Hidden);

        var comments = await commentQuery.Include(c => c.Author).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var commentIds = comments.Select(c => c.Id).ToList();
        var reactionCounts = await database.SuggestionCommentReactions.AsNoTracking()
            .Where(r => commentIds.Contains(r.CommentId))
            .GroupBy(r => new { r.CommentId, r.Reaction })
            .Select(g => new { g.Key.CommentId, g.Key.Reaction, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var viewerReactions = new HashSet<(long CommentId, CommentReaction Reaction)>();
        bool voted = false;
        bool subscribed = false;

        if (viewer != null)
        {
            var reactions = await database.SuggestionCommentReactions.AsNoTracking()
                .Where(r => r.UserId == viewer.Id && commentIds.Contains(r.CommentId))
                .Select(r => new { r.CommentId, r.Reaction }).ToListAsync(cancellationToken);
            foreach (var reaction in reactions)
                viewerReactions.Add((reaction.CommentId, reaction.Reaction));

            voted = await database.SuggestionVotes.AnyAsync(v => v.SuggestionId == id && v.UserId == viewer.Id,
                cancellationToken);
            subscribed = await database.SuggestionSubscriptions.AnyAsync(s =>
                s.SuggestionId == id && s.UserId == viewer.Id, cancellationToken);
        }

        var voters = await database.SuggestionVotes.AsNoTracking().Where(v => v.SuggestionId == id)
            .OrderByDescending(v => v.CreatedAt).Take(maxVoters).Select(v => v.User)
            .ToListAsync(cancellationToken);

        return new SuggestionPageData
        {
            Suggestion = suggestion,
            Comments = comments,
            ReactionCounts = reactionCounts.ToDictionary(r => (r.CommentId, r.Reaction), r => r.Count),
            ViewerReactions = viewerReactions,
            RecentVoters = voters,
            ViewerVoted = voted,
            ViewerSubscribed = subscribed,
        };
    }

    /// <summary>
    ///   Builds a PostgreSQL tsquery string from user input. Only word characters are kept so the result is always
    ///   valid tsquery syntax.
    /// </summary>
    /// <param name="search">User entered search text</param>
    /// <param name="anyWord">
    ///   If true, matches suggestions with any of the words (used for similarity), otherwise all words need to
    ///   match
    /// </param>
    /// <returns>The query or null if there's nothing to search for</returns>
    public static string? BuildTextSearchQuery(string? search, bool anyWord = false)
    {
        if (string.IsNullOrWhiteSpace(search))
            return null;

        var words = SearchWord().Matches(search[..Math.Min(search.Length, MaxSearchLength)])
            .Select(m => m.Value.ToLowerInvariant()).Where(w => w.Length > 1 || char.IsDigit(w[0]))
            .Distinct().Take(MaxSearchWords).ToArray();

        if (words.Length == 0)
            return null;

        return string.Join(anyWord ? " | " : " & ", words.Select(word => $"'{word}':*"));
    }

    private static IQueryable<Suggestion> ApplyViewOrder(IQueryable<Suggestion> query, SuggestionListView view)
    {
        return view switch
        {
            SuggestionListView.Trending => query.OrderByDescending(s => s.TrendingScore)
                .ThenByDescending(s => s.Id),
            SuggestionListView.Recent or SuggestionListView.MyVotes or SuggestionListView.MyPosts => query
                .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id),
            SuggestionListView.MostWanted => query.OrderByDescending(s => s.VoteCount + s.ImportedVoteCount)
                .ThenByDescending(s => s.Id),
            SuggestionListView.MostDiscussed => query.OrderByDescending(s => s.CommentCount)
                .ThenByDescending(s => s.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, null),
        };
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}]*", RegexOptions.CultureInvariant)]
    private static partial Regex SearchWord();
}
