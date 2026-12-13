namespace RevolutionaryWebApp.Server.Tests.Models.Tests.Pages;

using Shared.Models.Enums;
using Xunit;
using static Utilities.MediaAccessTestHelpers;
using static Utilities.UserUtilities;

public class MediaFolderPermissionTests
{
    private const MediaFolderPermissions ReadWrite = MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent;

    [Fact]
    public void MediaFolder_BasicGroupsGivePermissions()
    {
        var folder = CreateDeveloperFolder();

        Assert.Equal(ReadWrite, folder.ComputePermissions(CreateUserWithGroups(1, GroupType.Developer)));
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(CreateUserWithGroups(2, GroupType.User)));
        Assert.Equal(MediaFolderPermissions.None,
            folder.ComputePermissions(CreateUserWithGroups(3, GroupType.User, GroupType.WikiEditor)));
        Assert.Equal(MediaFolderPermissions.All, folder.ComputePermissions(CreateUserWithGroups(4, GroupType.Admin)));
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(null));
    }

    [Fact]
    public void MediaFolder_NotLoggedInCanOnlyReadPublicFolders()
    {
        var folder = CreateDeveloperFolder();
        folder.ContentReadAccess = GroupType.NotLoggedIn;

        Assert.Equal(MediaFolderPermissions.Read, folder.ComputePermissions(null));
    }

    [Fact]
    public void MediaFolder_OwnerCanReadAndWrite()
    {
        var folder = CreateDeveloperFolder();
        folder.OwnedById = 5;

        Assert.Equal(ReadWrite, folder.ComputePermissions(CreateUserWithGroups(5, GroupType.User)));
    }

    [Fact]
    public void MediaFolder_AllowRuleForGroupAddsPermissions()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.WikiEditor, ReadWrite, AccessRuleType.Allow));

        Assert.Equal(ReadWrite,
            folder.ComputePermissions(CreateUserWithGroups(1, GroupType.User, GroupType.WikiEditor)));
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(CreateUserWithGroups(2, GroupType.User)));
    }

    [Fact]
    public void MediaFolder_AllowRuleForAccessLevelAppliesToHigherLevels()
    {
        var folder = CreateDeveloperFolder();
        folder.ContentReadAccess = GroupType.Admin;
        folder.ContentWriteAccess = GroupType.Admin;
        folder.AccessRules.Add(GroupRule(GroupType.User, MediaFolderPermissions.Read, AccessRuleType.Allow));

        Assert.Equal(MediaFolderPermissions.Read, folder.ComputePermissions(CreateUserWithGroups(1, GroupType.User)));
        Assert.Equal(MediaFolderPermissions.Read,
            folder.ComputePermissions(CreateUserWithGroups(2, GroupType.Developer)));
    }

    [Fact]
    public void MediaFolder_AllowRuleForUserOnlyAppliesToThatUser()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(UserRule(7,
            MediaFolderPermissions.Read | MediaFolderPermissions.ModifySubFolders, AccessRuleType.Allow));

        Assert.Equal(MediaFolderPermissions.Read | MediaFolderPermissions.ModifySubFolders,
            folder.ComputePermissions(CreateUserWithGroups(7, GroupType.User)));
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(CreateUserWithGroups(8, GroupType.User)));
    }

    [Fact]
    public void MediaFolder_WriteAndModifyImplyRead()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(UserRule(1, MediaFolderPermissions.WriteContent, AccessRuleType.Allow));
        folder.AccessRules.Add(UserRule(2, MediaFolderPermissions.ModifyFolder, AccessRuleType.Allow));
        folder.AccessRules.Add(UserRule(3, MediaFolderPermissions.ModifySubFolders, AccessRuleType.Allow));

        Assert.Equal(ReadWrite, folder.ComputePermissions(CreateUserWithGroups(1, GroupType.User)));
        Assert.Equal(MediaFolderPermissions.Read | MediaFolderPermissions.ModifyFolder,
            folder.ComputePermissions(CreateUserWithGroups(2, GroupType.User)));

        // Subfolder modify doesn't allow seeing the folder, so it is useless on its own
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(CreateUserWithGroups(3, GroupType.User)));
    }

    [Fact]
    public void MediaFolder_DenyRuleOverridesGroupsAndAllowRules()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.WikiEditor, ReadWrite, AccessRuleType.Allow));
        folder.AccessRules.Add(GroupRule(GroupType.ContentModerator, MediaFolderPermissions.WriteContent,
            AccessRuleType.Deny));

        // Group from the basic access is blocked
        Assert.Equal(MediaFolderPermissions.Read,
            folder.ComputePermissions(CreateUserWithGroups(1, GroupType.Developer, GroupType.ContentModerator)));

        // Group from an allow rule is blocked
        Assert.Equal(MediaFolderPermissions.Read,
            folder.ComputePermissions(CreateUserWithGroups(2, GroupType.User, GroupType.WikiEditor,
                GroupType.ContentModerator)));

        // Users without the denied group are not affected
        Assert.Equal(ReadWrite,
            folder.ComputePermissions(CreateUserWithGroups(3, GroupType.User, GroupType.WikiEditor)));
    }

    [Fact]
    public void MediaFolder_DenyingReadRemovesAllAccess()
    {
        var folder = CreateDeveloperFolder();
        folder.LastModifiedById = 1;
        folder.AccessRules.Add(UserRule(1, MediaFolderPermissions.Read, AccessRuleType.Deny));
        folder.AccessRules.Add(UserRule(1, MediaFolderPermissions.ModifyFolder, AccessRuleType.Allow));

        var user = CreateUserWithGroups(1, GroupType.Developer);
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(user));
        Assert.False(folder.IsReadableBy(user));
    }

    [Fact]
    public void MediaFolder_OwnerCannotBeLockedOutOfSeeingFolder()
    {
        var folder = CreateDeveloperFolder();
        folder.OwnedById = 1;
        folder.AccessRules.Add(GroupRule(GroupType.Developer,
            MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent, AccessRuleType.Deny));

        // The owner keeps read access, but other permissions can still be denied
        Assert.Equal(MediaFolderPermissions.Read,
            folder.ComputePermissions(CreateUserWithGroups(1, GroupType.Developer)));
        Assert.Equal(MediaFolderPermissions.None,
            folder.ComputePermissions(CreateUserWithGroups(2, GroupType.Developer)));
    }

    [Fact]
    public void MediaFolder_AdminsAreNotAffectedByDenyRules()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.Developer, MediaFolderPermissions.All, AccessRuleType.Deny));
        folder.AccessRules.Add(UserRule(4, MediaFolderPermissions.All, AccessRuleType.Deny));

        Assert.Equal(MediaFolderPermissions.All, folder.ComputePermissions(CreateUserWithGroups(4, GroupType.Admin)));
        Assert.Equal(MediaFolderPermissions.None,
            folder.ComputePermissions(CreateUserWithGroups(5, GroupType.Developer)));
    }
}
