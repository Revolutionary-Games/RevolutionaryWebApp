namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System.Collections.Generic;
using Models.Suggestions;

public sealed record SuggestionListResult(IReadOnlyList<Suggestion> Items, int TotalCount, int Page, int PageSize)
{
    public int PageCount => TotalCount <= 0 ? 1 : (TotalCount + PageSize - 1) / PageSize;
}
