namespace RevolutionaryWebApp.Server.Tests.Models.Tests.Pages;

using System;
using Server.Models.Pages;
using Shared.Models.Enums;
using Xunit;
using static Utilities.MediaAccessTestHelpers;
using static Utilities.UserUtilities;

public class MediaFilePermissionTests
{
    private const long UploaderId = 1;
    private const long OtherEditorId = 2;

    [Fact]
    public void MediaFile_FolderBasicAccessDoesNotApplyToFiles()
    {
        // Everyone can upload to this folder, but that shouldn't allow touching other people's files
        var folder = CreateDeveloperFolder();
        folder.ContentReadAccess = GroupType.User;
        folder.ContentWriteAccess = GroupType.User;
        var file = CreateFile(GroupType.Admin, GroupType.Admin);

        var other = CreateUserWithGroups(OtherEditorId, GroupType.User);
        Assert.True(folder.HasPermission(other, MediaFolderPermissions.WriteContent));
        Assert.False(file.IsVisibleTo(other, folder));
        Assert.False(file.CanBeModifiedBy(other, folder));

        // The uploader can still access their own file
        var uploader = CreateUserWithGroups(UploaderId, GroupType.User);
        Assert.True(file.IsVisibleTo(uploader, folder));
        Assert.True(file.CanBeModifiedBy(uploader, folder));
    }

    [Fact]
    public void MediaFile_FileSettingsStillWorkWithoutRules()
    {
        var folder = CreateDeveloperFolder();
        var file = CreateFile(GroupType.Developer, GroupType.Developer);

        Assert.True(file.CanBeModifiedBy(CreateUserWithGroups(5, GroupType.Developer), folder));
        Assert.False(file.IsVisibleTo(CreateUserWithGroups(OtherEditorId, GroupType.User, GroupType.WikiEditor),
            folder));
        Assert.False(file.CanBeModifiedBy(CreateUserWithGroups(OtherEditorId, GroupType.User, GroupType.WikiEditor),
            folder));
    }

    [Fact]
    public void MediaFile_FolderReadRuleShowsFilesButDoesNotAllowModifying()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.WikiEditor,
            MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent, AccessRuleType.Allow));
        var file = CreateFile(GroupType.Developer, GroupType.Developer);

        var other = CreateUserWithGroups(OtherEditorId, GroupType.User, GroupType.WikiEditor);
        Assert.True(file.IsVisibleTo(other, folder));
        Assert.False(file.CanBeModifiedBy(other, folder));
    }

    [Fact]
    public void MediaFile_FolderModifyContentRuleAllowsModifyingFilesOfOthers()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.WikiEditor,
            MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent | MediaFolderPermissions.ModifyContent,
            AccessRuleType.Allow));

        // Settings of a file uploaded by a wiki editor and of an imported wiki image
        var uploaded = CreateFile(GroupType.Developer, GroupType.Developer);
        var imported = CreateFile(GroupType.Developer, GroupType.WikiEditor);
        imported.UploadedById = null;

        var other = CreateUserWithGroups(OtherEditorId, GroupType.User, GroupType.WikiEditor);
        Assert.True(uploaded.IsVisibleTo(other, folder));
        Assert.True(uploaded.CanBeModifiedBy(other, folder));
        Assert.True(imported.IsVisibleTo(other, folder));
        Assert.True(imported.CanBeModifiedBy(other, folder));

        Assert.False(uploaded.CanBeModifiedBy(CreateUserWithGroups(7, GroupType.User), folder));
    }

    [Fact]
    public void MediaFile_ModifyContentImpliesFolderRead()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(UserRule(OtherEditorId, MediaFolderPermissions.ModifyContent, AccessRuleType.Allow));

        Assert.Equal(MediaFolderPermissions.Read | MediaFolderPermissions.ModifyContent,
            folder.ComputePermissions(CreateUserWithGroups(OtherEditorId, GroupType.User)));
    }

    [Fact]
    public void MediaFile_FolderDenyRulesApplyToFiles()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(UserRule(UploaderId, MediaFolderPermissions.ModifyContent, AccessRuleType.Deny));
        folder.AccessRules.Add(UserRule(5, MediaFolderPermissions.Read, AccessRuleType.Deny));
        var file = CreateFile(GroupType.Developer, GroupType.Developer);

        // Uploader can still see their file, but can't modify it anymore
        var uploader = CreateUserWithGroups(UploaderId, GroupType.Developer);
        Assert.True(file.IsVisibleTo(uploader, folder));
        Assert.False(file.CanBeModifiedBy(uploader, folder));

        // Read deny hides the file completely
        var blocked = CreateUserWithGroups(5, GroupType.Developer);
        Assert.False(file.IsVisibleTo(blocked, folder));
        Assert.False(file.CanBeModifiedBy(blocked, folder));
    }

    [Fact]
    public void MediaFile_AdminsCanAlwaysAccessFiles()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.Developer, MediaFolderPermissions.All, AccessRuleType.Deny));
        var file = CreateFile(GroupType.SystemOnly, GroupType.SystemOnly);

        var admin = CreateUserWithGroups(9, GroupType.Admin);
        Assert.True(file.IsVisibleTo(admin, folder));
        Assert.True(file.CanBeModifiedBy(admin, folder));
    }

    [Fact]
    public void MediaFile_NotLoggedInOnlySeesPublicFiles()
    {
        var folder = CreateDeveloperFolder();
        folder.AccessRules.Add(GroupRule(GroupType.User, MediaFolderPermissions.Read, AccessRuleType.Allow));

        Assert.False(CreateFile(GroupType.User, GroupType.Developer).IsVisibleTo(null, folder));
        Assert.True(CreateFile(GroupType.NotLoggedIn, GroupType.Developer).IsVisibleTo(null, folder));
    }

    [Fact]
    public void MediaFile_PermissionCheckRequiresCorrectFolder()
    {
        var file = CreateFile(GroupType.Developer, GroupType.Developer);
        var otherFolder = CreateDeveloperFolder();
        otherFolder.Id = 2;

        Assert.Throws<ArgumentException>(() => file.IsVisibleTo(null, otherFolder));
    }

    private static MediaFile CreateFile(GroupType metadataVisibility, GroupType modifyAccess)
    {
        return new MediaFile("image.png", Guid.NewGuid(), 1, UploaderId)
        {
            MetadataVisibility = metadataVisibility,
            ModifyAccess = modifyAccess,
        };
    }
}
