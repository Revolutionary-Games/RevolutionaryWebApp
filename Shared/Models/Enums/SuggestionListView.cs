namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Sort orders / views of the suggestions list
/// </summary>
public enum SuggestionListView
{
    Trending,
    Recent,
    MostWanted,
    MostDiscussed,

    /// <summary>
    ///   Suggestions the current user has voted on (requires login)
    /// </summary>
    MyVotes,

    /// <summary>
    ///   Suggestions posted by the current user (requires login)
    /// </summary>
    MyPosts,
}
