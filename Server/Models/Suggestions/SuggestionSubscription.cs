namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System;

/// <summary>
///   User subscription to get notifications about new comments and status changes on a suggestion
/// </summary>
public class SuggestionSubscription
{
    public long SuggestionId { get; set; }
    public Suggestion Suggestion { get; set; } = null!;

    public long UserId { get; set; }
    public User User { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
