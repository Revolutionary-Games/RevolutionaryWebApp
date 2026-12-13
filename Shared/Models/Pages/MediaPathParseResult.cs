namespace RevolutionaryWebApp.Shared.Models.Pages;

using Enums;

public class MediaPathParseResult
{
    public MediaFolderDTO? ParentFolder { get; set; }

    /// <summary>
    ///   The effective permissions the requesting user has on <see cref="ParentFolder"/> (including access rules)
    /// </summary>
    public MediaFolderPermissions CurrentUserPermissions { get; set; }

    /// <summary>
    ///   Permissions given to the requesting user by the folder allow rules (all permissions for admins). These also
    ///   apply to the media files in the folder.
    /// </summary>
    public MediaFolderPermissions CurrentUserRuleAllowedPermissions { get; set; }

    /// <summary>
    ///   Permissions removed from the requesting user by the folder deny rules. These also apply to the media files
    ///   in the folder.
    /// </summary>
    public MediaFolderPermissions CurrentUserRuleDeniedPermissions { get; set; }
}
