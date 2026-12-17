namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System.Collections.Generic;
using Shared.Models.Enums;

public sealed class RoadmapModel : SuggestionsLayoutModel
{
    public required string IntroHtml { get; init; }

    public required IReadOnlyList<(SuggestionStatus Status, IReadOnlyList<SuggestionListItemView> Items,
        int TotalCount)> Columns { get; init; }
}
