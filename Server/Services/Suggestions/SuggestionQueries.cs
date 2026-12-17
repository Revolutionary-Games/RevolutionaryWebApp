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

        foreach (var tag in request.TagSlugs.Distinct().Take(10))
        {
            query = query.Where(s => s.Tags.Any(t => t.Slug == tag));
        }

        if (request.View == SuggestionListView.MyVotes)
        {
            if (viewer == null)
                return new SuggestionListResult([], 0, page, pageSize);

            var viewerId = viewer.Id;
            query = query.Where(s => s.Votes.Any(v => v.UserId == viewerId));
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
            .Include(s => s.Tags)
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
            SuggestionListView.Recent or SuggestionListView.MyVotes => query.OrderByDescending(s => s.CreatedAt)
                .ThenByDescending(s => s.Id),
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
