namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System.Collections.Generic;

/// <summary>
///   Existing suggestions similar to a title being entered for a new suggestion
/// </summary>
public sealed record SimilarSuggestionsView(string SuggestionsBase, IReadOnlyList<SuggestionListItemView> Items);
