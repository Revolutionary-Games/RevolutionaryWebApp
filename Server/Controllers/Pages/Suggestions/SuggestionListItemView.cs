namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System.Collections.Generic;
using Shared.Models.Enums;

public sealed record SuggestionListItemView(long Id, string Slug, string Title, string Excerpt, int TotalVotes,
    int CommentCount, SuggestionStatus Status, IReadOnlyList<SuggestionTagView> Tags, bool Voted, bool CanVote);
