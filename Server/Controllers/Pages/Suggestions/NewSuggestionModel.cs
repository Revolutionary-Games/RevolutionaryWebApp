namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System.Collections.Generic;

public sealed class NewSuggestionModel : SuggestionsLayoutModel
{
    public string SuggestionTitleValue { get; set; } = string.Empty;
    public string DescriptionValue { get; set; } = string.Empty;
    public IReadOnlyCollection<long> SelectedTagIds { get; set; } = [];
    public required IReadOnlyList<SuggestionTagView> SelectableTags { get; init; }
    public string? DescriptionHint { get; init; }

    /// <summary>
    ///   Existing suggestions similar to the entered title, shown to avoid duplicates
    /// </summary>
    public IReadOnlyList<SuggestionListItemView> Similar { get; set; } = [];

    /// <summary>
    ///   True when the user has seen the similar suggestions and can now submit
    /// </summary>
    public bool Previewed { get; set; }
}
