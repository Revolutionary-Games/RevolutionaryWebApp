namespace RevolutionaryWebApp.Shared.Models.Pages;

using Enums;

/// <summary>
///   Media file permission logic shared by the server (which enforces it) and the client (which uses it to show
///   only the actions that will work)
/// </summary>
public static class MediaFileAccess
{
    /// <summary>
    ///   Checks if a user can see a media file's metadata (for example in folder listings)
    /// </summary>
    /// <param name="file">The file to check</param>
    /// <param name="userId">The user's id, null if not logged in</param>
    /// <param name="groups">The user's groups, null if not logged in</param>
    /// <param name="ruleAllowed">
    ///   What the access rules of the file's folder allow for the user (all permissions for admins). Only the rules
    ///   of the folder apply to files, not the basic folder access groups.
    /// </param>
    /// <param name="ruleDenied">What the access rules of the file's folder deny from the user</param>
    /// <returns>True if visible</returns>
    public static bool CanView(IMediaFileAccessData file, long? userId, IUserGroupData? groups,
        MediaFolderPermissions ruleAllowed, MediaFolderPermissions ruleDenied)
    {
        // Access rules can't target not logged-in users
        if (userId == null || groups == null)
            return file.MetadataVisibility == GroupType.NotLoggedIn;

        // Not being allowed to read the folder hides all files inside it
        if ((ruleDenied & MediaFolderPermissions.Read) != 0)
            return false;

        if ((ruleAllowed & (MediaFolderPermissions.Read | MediaFolderPermissions.ModifyContent)) != 0)
            return true;

        return userId == file.UploadedById || userId == file.LastModifiedById ||
            groups.HasGroup(file.MetadataVisibility) || groups.HasGroup(file.ModifyAccess);
    }

    /// <summary>
    ///   Checks if a user can modify (or delete / restore) a media file
    /// </summary>
    /// <returns>True if the user can modify the file</returns>
    /// <inheritdoc cref="CanView"/>
    public static bool CanModify(IMediaFileAccessData file, long? userId, IUserGroupData? groups,
        MediaFolderPermissions ruleAllowed, MediaFolderPermissions ruleDenied)
    {
        if (userId == null || groups == null)
            return false;

        if ((ruleDenied & (MediaFolderPermissions.Read | MediaFolderPermissions.ModifyContent)) != 0)
            return false;

        if ((ruleAllowed & MediaFolderPermissions.ModifyContent) != 0)
            return true;

        return userId == file.UploadedById || userId == file.LastModifiedById ||
            (groups.HasGroup(file.MetadataVisibility) && groups.HasGroup(file.ModifyAccess));
    }
}
