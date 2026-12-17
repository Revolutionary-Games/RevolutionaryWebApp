namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System;
using System.Collections.Generic;

public sealed class SuggestionCommentView
{
    public required long Id { get; init; }
    public required SuggestionAuthorView? Author { get; init; }
    public required DateTime CreatedAt { get; init; }
    public DateTime? EditedAt { get; init; }
    public required string Html { get; init; }

    /// <summary>
    ///   Only set when the viewer can edit this comment
    /// </summary>
    public string? RawMarkdown { get; init; }

    public bool CanEdit { get; init; }
    public bool CanDelete { get; init; }

    /// <summary>
    ///   True when only shown to developers (hidden by moderation)
    /// </summary>
    public bool Hidden { get; init; }

    public IReadOnlyList<SuggestionReactionView> Reactions { get; init; } = [];
}
