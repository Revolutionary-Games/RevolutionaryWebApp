namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System.Collections.Generic;
using Models;
using Models.Suggestions;
using Shared.Models.Enums;

/// <summary>
///   Data needed to show a single suggestion page, loaded by <see cref="SuggestionQueries.LoadPage"/>
/// </summary>
public sealed class SuggestionPageData
{
    public required Suggestion Suggestion { get; init; }

    /// <summary>
    ///   Comments visible to the viewer in oldest first order
    /// </summary>
    public required List<SuggestionComment> Comments { get; init; }

    public required Dictionary<(long CommentId, CommentReaction Reaction), int> ReactionCounts { get; init; }

    /// <summary>
    ///   Reactions the viewer has made on the comments
    /// </summary>
    public required HashSet<(long CommentId, CommentReaction Reaction)> ViewerReactions { get; init; }

    /// <summary>
    ///   The most recent voters
    /// </summary>
    public required List<User> RecentVoters { get; init; }

    public bool ViewerVoted { get; init; }
    public bool ViewerSubscribed { get; init; }
}
