namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System;

/// <summary>
///   An upvote by a user on a suggestion
/// </summary>
public class SuggestionVote
{
    public long SuggestionId { get; set; }
    public Suggestion Suggestion { get; set; } = null!;

    public long UserId { get; set; }
    public User User { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
