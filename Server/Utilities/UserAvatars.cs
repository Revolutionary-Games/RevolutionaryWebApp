namespace RevolutionaryWebApp.Server.Utilities;

using Models;
using Shared.Models;

/// <summary>
///   Creates avatar info for users. This is the single place to add support for real avatar images once users can
///   set them (currently everyone gets a letter avatar).
/// </summary>
public static class UserAvatars
{
    public static string DisplayName(User user)
    {
        return string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName : user.DisplayName;
    }

    public static UserAvatarInfo For(User user)
    {
        // TODO: return the avatar image URL here once user avatars are implemented
        return UserAvatarInfo.LetterOnly(DisplayName(user));
    }

    /// <summary>
    ///   Avatar for imported content whose author is not a user of this site
    /// </summary>
    public static UserAvatarInfo ForImported(string name)
    {
        return UserAvatarInfo.LetterOnly(string.IsNullOrWhiteSpace(name) ? "Unknown" : name);
    }
}
