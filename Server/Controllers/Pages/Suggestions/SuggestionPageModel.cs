namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System;
using System.Collections.Generic;
using Shared.Models.Enums;

public sealed class SuggestionPageModel : SuggestionsLayoutModel
{
    public required long Id { get; init; }
    public required string Slug { get; init; }
    public required string SuggestionTitle { get; init; }
    public required string DescriptionHtml { get; init; }
    public required SuggestionStatus Status { get; init; }
    public required IReadOnlyList<SuggestionTagView> Tags { get; init; }
    public required int TotalVotes { get; init; }
    public required SuggestionAuthorView? Author { get; init; }
    public required DateTime CreatedAt { get; init; }
    public DateTime? EditedAt { get; init; }

    public bool Voted { get; init; }
    public bool CanVote { get; init; }
    public bool Subscribed { get; init; }
    public bool CanEdit { get; init; }
    public bool CanDelete { get; init; }
    public bool Hidden { get; init; }

    /// <summary>
    ///   True when only developers can add comments
    /// </summary>
    public bool CommentsLocked { get; init; }

    /// <summary>
    ///   True when the viewer can add a new comment
    /// </summary>
    public bool CanComment { get; init; }

    /// <summary>
    ///   Only set when the viewer can edit
    /// </summary>
    public string? RawMarkdown { get; init; }

    public string? ResponseHtml { get; init; }
    public string? ResponseMarkdown { get; init; }
    public SuggestionAuthorView? Responder { get; init; }
    public DateTime? RespondedAt { get; init; }

    public long? DuplicateOfId { get; init; }
    public string? DuplicateOfTitle { get; init; }
    public string? DuplicateOfUrl { get; init; }

    /// <summary>
    ///   Some of the voters to show (most recent first)
    /// </summary>
    public IReadOnlyList<SuggestionAuthorView> Voters { get; init; } = [];

    public required IReadOnlyList<SuggestionCommentView> Comments { get; init; }

    /// <summary>
    ///   All tags (for the developer manage form)
    /// </summary>
    public IReadOnlyList<SuggestionTagView> AllTags { get; init; } = [];

    /// <summary>
    ///   Comment draft to restore after a failed comment post
    /// </summary>
    public string? CommentDraft { get; set; }

    public string PageUrl => SuggestionsBase + Id + "/" + Slug;
}
