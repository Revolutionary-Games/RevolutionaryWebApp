namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

/// <summary>
///   Data for the vote button partial
/// </summary>
/// <param name="ActionUrl">URL to post the vote toggle to</param>
/// <param name="Count">Current vote count</param>
/// <param name="Voted">True if the viewer has voted</param>
/// <param name="CanVote">False when voting is closed for the suggestion</param>
/// <param name="Csrf">CSRF token, null when the viewer can't vote (not logged in or restricted)</param>
/// <param name="SignInUrl">Where to go when not logged in</param>
/// <param name="ReturnTo">Where to return after voting without JavaScript</param>
/// <param name="Large">Use the large variant (on the suggestion page)</param>
public sealed record VoteBoxView(string ActionUrl, int Count, bool Voted, bool CanVote, string? Csrf,
    string? SignInUrl, string? ReturnTo, bool Large);
