namespace RevolutionaryWebApp.Shared.Models;

using Utilities;

/// <summary>
///   Info needed to display a user's avatar. When <see cref="AvatarUrl"/> is null a letter avatar is shown
///   instead. This is the extension point for adding real avatar images later.
/// </summary>
/// <param name="DisplayName">Name of the user (also used for generating the letter avatar)</param>
/// <param name="AvatarUrl">URL to the avatar image, or null if the user doesn't have one</param>
public sealed record UserAvatarInfo(string DisplayName, string? AvatarUrl)
{
    public string Initials => LetterAvatar.GetInitials(DisplayName);

    public string BackgroundCss => LetterAvatar.GetCssColour(DisplayName);

    public static UserAvatarInfo LetterOnly(string displayName)
    {
        return new UserAvatarInfo(displayName, null);
    }
}
