namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using Shared.Models;

/// <summary>
///   Author of a suggestion, comment or response
/// </summary>
/// <param name="Avatar">Name and avatar</param>
/// <param name="ProfileUrl">Link to the user's profile, null for imported authors</param>
/// <param name="Imported">True if this author was imported and is not linked to a user</param>
public sealed record SuggestionAuthorView(UserAvatarInfo Avatar, string? ProfileUrl, bool Imported)
{
    public string Name => Avatar.DisplayName;
}
