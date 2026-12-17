namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using Shared.Models;

/// <summary>
///   Info about the logged-in user viewing a suggestions page
/// </summary>
public sealed class SuggestionViewer
{
    /// <summary>
    ///   Name and avatar to show
    /// </summary>
    public required UserAvatarInfo Avatar { get; init; }

    /// <summary>
    ///   True if the user can post, comment, vote and react
    /// </summary>
    public required bool CanParticipate { get; init; }

    /// <summary>
    ///   True if the user is a developer that can manage suggestions
    /// </summary>
    public required bool CanManage { get; init; }

    /// <summary>
    ///   CSRF token for the HTML forms
    /// </summary>
    public required string Csrf { get; init; }
}
