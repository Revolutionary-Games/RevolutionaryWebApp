namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Models;
using Models.Pages;
using Shared.Models.Pages;

/// <summary>
///   Shared database queries for wiki articles, including full-text search
/// </summary>
internal static partial class WikiQueries
{
    private const string SearchConfiguration = "simple";
    private const string HeadlineOptions = "MinWords=8, MaxWords=24, ShortWord=1, StartSel=⟪, StopSel=⟫";

    public static IQueryable<VersionedPage> Articles(ApplicationDbContext database,
        PageVisibility visibility = PageVisibility.Public)
    {
        return database.VersionedPages.AsNoTracking().Where(p => p.Type == PageType.WikiPage && !p.Deleted &&
            p.Visibility == visibility && p.Permalink != null);
    }

    public static async Task<List<WikiSearchHit>> Search(ApplicationDbContext database, string? search,
        PageVisibility visibility, int limit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(search))
            return [];

        var words = SearchWord().Matches(search[..Math.Min(search.Length, 120)]).Select(m => m.Value)
            .Take(8).ToArray();
        if (words.Length == 0 || (words.Length == 1 && words[0].Length < 2))
            return [];

        var titlePrefix = string.Join(' ', words) + "%";
        var query = string.Join(" & ", words.Select(word => $"'{word}':*"));

        // False positive: these EF.Functions calls are translated to SQL (verified with ToQueryString)
        // ReSharper disable EntityFramework.ClientSideDbFunctionCall
        var candidates = Articles(database, visibility)
            .Where(p => p.WikiSearchVector!.Matches(EF.Functions.ToTsQuery(SearchConfiguration, query)))
            .OrderByDescending(p => EF.Functions.ILike(p.Title, titlePrefix))
            .ThenByDescending(p => p.WikiSearchVector!.Rank(EF.Functions.ToTsQuery(SearchConfiguration, query)))
            .ThenBy(p => p.Title).ThenBy(p => p.Id)
            .Take(limit);

        // ReSharper restore EntityFramework.ClientSideDbFunctionCall

        // Produce snippets after limiting the ranked results. Escape them as plain text in the HTML and JS clients.
        var matches = await candidates.Select(p => new WikiSearchHit(p.Title, p.Permalink!,
                EF.Functions.ToTsQuery(SearchConfiguration, query).GetResultHeadline(SearchConfiguration,
                    p.WikiSearchText ?? string.Empty, HeadlineOptions)))
            .ToListAsync(cancellationToken);
        return matches.Select(hit => hit with
        {
            Snippet = hit.Snippet.Replace("⟪", string.Empty).Replace("⟫", string.Empty),
        }).ToList();
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}]*", RegexOptions.CultureInvariant)]
    private static partial Regex SearchWord();
}

public sealed record WikiSearchHit(string Title, string Slug, string Snippet);
