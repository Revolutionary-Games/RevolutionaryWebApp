namespace RevolutionaryWebApp.Server.Tests.Utilities;

using Server.Models.Pages;
using Shared.Models.Enums;

/// <summary>
///   Helpers for creating media folders and access rules for permission tests
/// </summary>
public static class MediaAccessTestHelpers
{
    public const long TestFolderId = 1;

    /// <summary>
    ///   Creates a folder readable and writable by developers and modifiable by admins
    /// </summary>
    /// <returns>The folder (not saved to any database)</returns>
    public static MediaFolder CreateDeveloperFolder()
    {
        return new MediaFolder("Test")
        {
            Id = TestFolderId,
            ContentReadAccess = GroupType.Developer,
            ContentWriteAccess = GroupType.Developer,
            SubFolderModifyAccess = GroupType.Admin,
            FolderModifyAccess = GroupType.Admin,
        };
    }

    public static MediaFolderAccessRule GroupRule(GroupType group, MediaFolderPermissions permissions,
        AccessRuleType type)
    {
        return new MediaFolderAccessRule
        {
            FolderId = TestFolderId,
            Group = group,
            Permissions = permissions,
            Type = type,
        };
    }

    public static MediaFolderAccessRule UserRule(long userId, MediaFolderPermissions permissions,
        AccessRuleType type)
    {
        return new MediaFolderAccessRule
        {
            FolderId = TestFolderId,
            UserId = userId,
            Permissions = permissions,
            Type = type,
        };
    }
}
