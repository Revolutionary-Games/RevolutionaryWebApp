namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System;
using System.Collections.Generic;
using System.Linq;
using Shared.Models.Enums;
using Shared.Models.Suggestions;

public sealed class SuggestionListModel : SuggestionsLayoutModel
{
    public required IReadOnlyList<SuggestionListItemView> Items { get; init; }
    public required SuggestionListView View { get; init; }
    public required IReadOnlyList<SuggestionStatus> Statuses { get; init; }
    public required IReadOnlyList<string> TagSlugs { get; init; }
    public required IReadOnlyList<SuggestionTagView> AllTags { get; init; }
    public required IReadOnlyDictionary<SuggestionStatus, int> StatusCounts { get; init; }
    public required int Page { get; init; }
    public required int PageCount { get; init; }
    public required int TotalCount { get; init; }

    public bool HasFilters => Statuses.Count > 0 || TagSlugs.Count > 0;

    /// <summary>
    ///   Builds a list URL with the current filters, replacing the given parts
    /// </summary>
    public string ListUrl(SuggestionListView? view = null, IEnumerable<SuggestionStatus>? statuses = null,
        IEnumerable<string>? tags = null, int? page = null, bool keepSearch = true)
    {
        var parameters = new List<string>();

        var newView = view ?? View;
        if (newView != SuggestionListView.Trending)
            parameters.Add("view=" + newView.GetSlug());

        var newStatuses = (statuses ?? Statuses).Distinct().ToList();
        if (newStatuses.Count > 0)
            parameters.Add("status=" + string.Join(',', newStatuses.Select(s => s.GetSlug())));

        var newTags = (tags ?? TagSlugs).Distinct().ToList();
        if (newTags.Count > 0)
            parameters.Add("tags=" + Uri.EscapeDataString(string.Join(',', newTags)));

        if (keepSearch && !string.IsNullOrWhiteSpace(SearchTerm))
            parameters.Add("q=" + Uri.EscapeDataString(SearchTerm));

        var newPage = page ?? 0;
        if (newPage > 0)
            parameters.Add("page=" + (newPage + 1));

        return parameters.Count > 0 ? SuggestionsBase + "?" + string.Join('&', parameters) : SuggestionsBase;
    }

    public string ToggleStatusUrl(SuggestionStatus status)
    {
        var statuses = Statuses.Contains(status) ? Statuses.Where(s => s != status) : Statuses.Append(status);
        return ListUrl(statuses: statuses.ToList());
    }

    public string ToggleTagUrl(string slug)
    {
        var tags = TagSlugs.Contains(slug) ? TagSlugs.Where(t => t != slug) : TagSlugs.Append(slug);
        return ListUrl(tags: tags.ToList());
    }

    public string SuggestionUrl(SuggestionListItemView item)
    {
        return SuggestionsBase + SuggestionRoutes.Suggestion(item.Id, item.Slug);
    }
}
