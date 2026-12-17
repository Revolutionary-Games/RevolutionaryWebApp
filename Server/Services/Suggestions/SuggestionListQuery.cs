namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System.Collections.Generic;
using Shared.Models.Enums;

/// <summary>
///   Parameters of a suggestion list query
/// </summary>
public sealed record SuggestionListQuery
{
    public const int DefaultPageSize = 25;

    public SuggestionListView View { get; init; } = SuggestionListView.Trending;

    /// <summary>
    ///   Statuses to show. Empty shows all non-closed suggestions.
    /// </summary>
    public IReadOnlyCollection<SuggestionStatus> Statuses { get; init; } = [];

    /// <summary>
    ///   Tag slugs that all need to be present on the shown suggestions
    /// </summary>
    public IReadOnlyCollection<string> TagSlugs { get; init; } = [];

    /// <summary>
    ///   Full text search. When set, results are ordered by relevance instead of the view's order.
    /// </summary>
    public string? Search { get; init; }

    /// <summary>
    ///   Zero-based page number
    /// </summary>
    public int Page { get; init; }

    public int PageSize { get; init; } = DefaultPageSize;
}
