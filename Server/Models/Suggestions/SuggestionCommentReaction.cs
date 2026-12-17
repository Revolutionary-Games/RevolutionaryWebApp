namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System;
using Shared.Models.Enums;

/// <summary>
///   An emoji reaction from a user on a suggestion comment. A user can place each type of reaction once.
/// </summary>
public class SuggestionCommentReaction
{
    public long CommentId { get; set; }
    public SuggestionComment Comment { get; set; } = null!;

    public long UserId { get; set; }
    public User User { get; set; } = null!;

    public CommentReaction Reaction { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
