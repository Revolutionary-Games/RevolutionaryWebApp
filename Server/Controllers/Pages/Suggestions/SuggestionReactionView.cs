namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using Shared.Models.Enums;

public sealed record SuggestionReactionView(CommentReaction Reaction, int Count, bool ReactedByViewer);
