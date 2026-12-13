namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using RevolutionaryWebApp.Server.Controllers.Pages;
using RevolutionaryWebApp.Server.Filters;
using RevolutionaryWebApp.Server.Models;
using RevolutionaryWebApp.Server.Models.Pages;
using RevolutionaryWebApp.Server.Services;
using RevolutionaryWebApp.Shared.Models.Enums;
using RevolutionaryWebApp.Shared.Models.Pages;
using Shared;
using TestUtilities.Utilities;
using Utilities;
using Xunit;
using Xunit.Abstractions;

public sealed class MediaFolderControllerTests : IDisposable
{
    private const long ParentFolderId = 100;

    private readonly XunitLogger<MediaFolderController> logger;
    private readonly ITestOutputHelper output;

    public MediaFolderControllerTests(ITestOutputHelper output)
    {
        this.output = output;
        logger = new XunitLogger<MediaFolderController>(output);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    public async Task MediaFolder_CreatedSubFolderInheritsAccessRulesByDefault(bool ignoreInherited,
        int expectedRules)
    {
        await using var db = CreateDatabase($"{nameof(MediaFolder_CreatedSubFolderInheritsAccessRulesByDefault)}-" +
            ignoreInherited);
        var admin = await AddUser(db, 1, GroupType.Admin);
        await AddParentFolder(db);

        var controller = CreateController(db, admin);

        var result = await controller.CreateSubFolder(new MediaFolderDTO
        {
            Name = "Child",
            ParentFolderId = ParentFolderId,
            ContentReadAccess = GroupType.Developer,
            ContentWriteAccess = GroupType.Developer,
            SubFolderModifyAccess = GroupType.Admin,
            FolderModifyAccess = GroupType.Admin,
        }, ignoreInherited);

        Assert.IsType<OkObjectResult>(result);

        var child = await db.MediaFolders.Include(f => f.AccessRules).SingleAsync(f => f.Name == "Child");
        Assert.Equal(expectedRules, child.AccessRules.Count);

        if (expectedRules > 0)
        {
            Assert.Contains(child.AccessRules, r => r is
            {
                Group: GroupType.WikiEditor, Type: AccessRuleType.Allow,
                Permissions: MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent,
            });
            Assert.Contains(child.AccessRules, r => r is { UserId: 3, Type: AccessRuleType.Deny });

            // Parent rules are copied, not moved
            Assert.Equal(2, await db.MediaFolderAccessRules.CountAsync(r => r.FolderId == ParentFolderId));
        }
    }

    [Fact]
    public async Task MediaFolder_SubFolderCreationCanBeAllowedByRule()
    {
        await using var db = CreateDatabase(nameof(MediaFolder_SubFolderCreationCanBeAllowedByRule));
        var developer = await AddUser(db, 2, GroupType.Developer);
        await AddParentFolder(db);

        var request = new MediaFolderDTO
        {
            Name = "Child",
            ParentFolderId = ParentFolderId,
            ContentReadAccess = GroupType.Developer,
            ContentWriteAccess = GroupType.Developer,
            SubFolderModifyAccess = GroupType.Admin,
            FolderModifyAccess = GroupType.Admin,
        };

        await AssertForbidden(() => CreateController(db, developer).CreateSubFolder(request));

        db.MediaFolderAccessRules.Add(new MediaFolderAccessRule
        {
            FolderId = ParentFolderId,
            UserId = developer.Id,
            Permissions = MediaFolderPermissions.ModifySubFolders,
            Type = AccessRuleType.Allow,
        });
        await db.SaveChangesAsync();

        var result = await CreateController(db, developer).CreateSubFolder(request);
        Assert.IsType<OkObjectResult>(result);

        // But only admins can skip inheriting the access rules
        request.Name = "Child2";
        await AssertForbidden(() => CreateController(db, developer).CreateSubFolder(request, true));
        Assert.False(await db.MediaFolders.AnyAsync(f => f.Name == "Child2"));
    }

    [Fact]
    public async Task MediaFolder_ParsePathReturnsPermissionsFromRules()
    {
        await using var db = CreateDatabase(nameof(MediaFolder_ParsePathReturnsPermissionsFromRules));
        var wikiEditor = await AddUser(db, 4, GroupType.User, GroupType.WikiEditor);
        var deniedDeveloper = await AddUser(db, 3, GroupType.Developer);
        var developer = await AddUser(db, 5, GroupType.Developer);
        await AddParentFolder(db);

        var result = await CreateController(db, wikiEditor).ParseMediaPath("Parent");
        Assert.NotNull(result.Value);
        Assert.Equal(ParentFolderId, result.Value.ParentFolder?.Id);
        Assert.Equal(MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent,
            result.Value.CurrentUserPermissions);
        Assert.Equal(MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent,
            result.Value.CurrentUserRuleAllowedPermissions);
        Assert.Equal(MediaFolderPermissions.None, result.Value.CurrentUserRuleDeniedPermissions);

        result = await CreateController(db, developer).ParseMediaPath("Parent");
        Assert.NotNull(result.Value);
        Assert.Equal(MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent,
            result.Value.CurrentUserPermissions);

        // The developer with a deny rule can't see the folder at all
        result = await CreateController(db, deniedDeveloper).ParseMediaPath("Parent");
        Assert.IsType<NotFoundObjectResult>(result.Result);

        var list = await CreateController(db, deniedDeveloper).ListFolderSubFolders("Name", SortDirection.Ascending);
        Assert.NotNull(list.Value);
        Assert.Empty(list.Value);

        list = await CreateController(db, wikiEditor).ListFolderSubFolders("Name", SortDirection.Ascending);
        Assert.NotNull(list.Value);
        Assert.Single(list.Value);
    }

    [Fact]
    public async Task MediaFolder_AccessRulesCanBeReplaced()
    {
        await using var db = CreateDatabase(nameof(MediaFolder_AccessRulesCanBeReplaced));
        var admin = await AddUser(db, 1, GroupType.Admin);
        var target = await AddUser(db, 6, GroupType.User);
        await AddParentFolder(db);

        var result = await CreateController(db, admin).UpdateAccessRules(ParentFolderId,
            new MediaFolderAccessRulesRequest
            {
                Rules =
                [
                    new MediaFolderAccessRuleDTO
                    {
                        UserId = target.Id,
                        Permissions = MediaFolderPermissions.Read,
                        Type = AccessRuleType.Allow,
                    },
                ],
            });

        Assert.IsType<OkResult>(result);

        var rules = await db.MediaFolderAccessRules.Where(r => r.FolderId == ParentFolderId).ToListAsync();
        var rule = Assert.Single(rules);
        Assert.Equal(target.Id, rule.UserId);
        Assert.Null(rule.Group);
        Assert.Single(await db.ActionLogEntries.ToListAsync());

        var fetched = await CreateController(db, admin).GetAccessRules(ParentFolderId);
        Assert.NotNull(fetched.Value);
        Assert.Single(fetched.Value);

        // The target user can read the folder but not see who else has access
        await AssertForbidden(() => CreateController(db, target).GetAccessRules(ParentFolderId));
    }

    [Fact]
    public async Task MediaFolder_AccessRulesCanOnlyBeEditedByAdmins()
    {
        await using var db = CreateDatabase(nameof(MediaFolder_AccessRulesCanOnlyBeEditedByAdmins));
        var developer = await AddUser(db, 5, GroupType.Developer);
        var folder = await AddParentFolder(db);

        // Even being able to otherwise modify the folder doesn't allow changing the rules, as that could be used to
        // remove deny rules or to give extra access to files
        folder.FolderModifyAccess = GroupType.Developer;
        await db.SaveChangesAsync();

        var rules = await CreateController(db, developer).GetAccessRules(ParentFolderId);
        Assert.NotNull(rules.Value);
        Assert.Equal(2, rules.Value.Count);

        await AssertForbidden(() => CreateController(db, developer).UpdateAccessRules(ParentFolderId,
            new MediaFolderAccessRulesRequest()));

        Assert.Equal(2, await db.MediaFolderAccessRules.CountAsync());
    }

    [Fact]
    public async Task MediaFolder_SystemFolderAccessRulesAreAdminOnly()
    {
        await using var db = CreateDatabase(nameof(MediaFolder_SystemFolderAccessRulesAreAdminOnly));
        var admin = await AddUser(db, 1, GroupType.Admin);
        var developer = await AddUser(db, 5, GroupType.Developer);
        var folder = await AddParentFolder(db);
        folder.FolderModifyAccess = GroupType.SystemOnly;

        // Give modify access through a rule, which still shouldn't allow editing a system folder
        folder.AccessRules.Add(new MediaFolderAccessRule
        {
            UserId = developer.Id,
            Permissions = MediaFolderPermissions.ModifyFolder,
            Type = AccessRuleType.Allow,
        });
        await db.SaveChangesAsync();

        await AssertForbidden(() => CreateController(db, developer).UpdateAccessRules(ParentFolderId,
            new MediaFolderAccessRulesRequest()));

        var result = await CreateController(db, admin).UpdateAccessRules(ParentFolderId,
            new MediaFolderAccessRulesRequest());
        Assert.IsType<OkResult>(result);
        Assert.Equal(0, await db.MediaFolderAccessRules.CountAsync());
    }

    [Theory]
    [InlineData(GroupType.Developer, 6L, MediaFolderPermissions.Read)]
    [InlineData(null, null, MediaFolderPermissions.Read)]
    [InlineData(GroupType.NotLoggedIn, null, MediaFolderPermissions.Read)]
    [InlineData(GroupType.SystemOnly, null, MediaFolderPermissions.Read)]
    [InlineData((GroupType)9999, null, MediaFolderPermissions.Read)]
    [InlineData(GroupType.WikiEditor, null, MediaFolderPermissions.None)]
    [InlineData(GroupType.WikiEditor, null, (MediaFolderPermissions)32)]
    [InlineData(null, 12345L, MediaFolderPermissions.Read)]
    public async Task MediaFolder_InvalidAccessRulesAreRejected(GroupType? group, long? userId,
        MediaFolderPermissions permissions)
    {
        await using var db = CreateDatabase($"{nameof(MediaFolder_InvalidAccessRulesAreRejected)}-{group}-" +
            $"{userId}-{(int)permissions}");
        var admin = await AddUser(db, 1, GroupType.Admin);
        await AddUser(db, 6, GroupType.User);
        await AddParentFolder(db);

        var result = await CreateController(db, admin).UpdateAccessRules(ParentFolderId,
            new MediaFolderAccessRulesRequest
            {
                Rules =
                [
                    new MediaFolderAccessRuleDTO
                    {
                        Group = group,
                        UserId = userId,
                        Permissions = permissions,
                        Type = AccessRuleType.Allow,
                    },
                ],
            });

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(2, await db.MediaFolderAccessRules.CountAsync());
    }

    [Theory]
    [InlineData(4L, true)]
    [InlineData(5L, true)]
    [InlineData(3L, false)]
    [InlineData(7L, false)]
    public async Task MediaFile_UploadPermissionUsesFolderAccessRules(long userId, bool allowed)
    {
        await using var db = CreateDatabase($"{nameof(MediaFile_UploadPermissionUsesFolderAccessRules)}-{userId}");
        var users = new Dictionary<long, User>
        {
            [3] = await AddUser(db, 3, GroupType.Developer),
            [4] = await AddUser(db, 4, GroupType.User, GroupType.WikiEditor),
            [5] = await AddUser(db, 5, GroupType.Developer),
            [7] = await AddUser(db, 7, GroupType.User),
        };
        await AddParentFolder(db);

        var storage = Substitute.For<IUploadFileStorage>();
        storage.CreatePresignedUploadURL(Arg.Any<string>(), Arg.Any<TimeSpan>()).Returns("https://example/upload");

        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MediaStorage:Download:URL"] = "https://cdn.example/",
        }).Build();

        using var fileLogger = new XunitLogger<MediaFileController>(output);
        var controller = new MediaFileController(fileLogger, cfg, db, storage,
            new EphemeralDataProtectionProvider(), Substitute.For<IBackgroundJobClient>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = HttpContextMockHelpers.CreateContextWithUser(users[userId]),
            },
        };

        var action = await controller.StartUpload(new UploadMediaFileRequestForm
        {
            MediaFileId = Guid.NewGuid(),
            Name = "image.png",
            Folder = ParentFolderId,
            Size = 100,
            MetadataVisibility = GroupType.Developer,
            ModifyAccess = GroupType.Developer,
        });

        if (allowed)
        {
            Assert.NotNull(action.Value);
        }
        else
        {
            Assert.IsType<BadRequestObjectResult>(action.Result);
            Assert.Empty(await db.MediaFiles.ToListAsync());
        }
    }

    [Theory]
    [InlineData(MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent, false)]
    [InlineData(MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent |
        MediaFolderPermissions.ModifyContent, true)]
    public async Task MediaFile_FolderRulesApplyToFilesUploadedByOthers(MediaFolderPermissions rulePermissions,
        bool canDelete)
    {
        await using var db = CreateDatabase($"{nameof(MediaFile_FolderRulesApplyToFilesUploadedByOthers)}-" +
            (int)rulePermissions);
        var uploader = await AddUser(db, 8, GroupType.User, GroupType.WikiEditor);
        var otherEditor = await AddUser(db, 4, GroupType.User, GroupType.WikiEditor);
        var folder = await AddParentFolder(db);
        folder.AccessRules.First(r => r.Group == GroupType.WikiEditor).Permissions = rulePermissions;

        // Settings the upload form uses by default for the folder
        var file = new MediaFile("image.png", Guid.NewGuid(), ParentFolderId, uploader.Id)
        {
            Processed = true,
            MetadataVisibility = GroupType.Developer,
            ModifyAccess = GroupType.Developer,
        };
        await db.MediaFiles.AddAsync(file);
        await db.SaveChangesAsync();

        // The other editor sees the file because of the folder read rule
        var list = await CreateController(db, otherEditor).ListFolderContents(ParentFolderId, "Name",
            SortDirection.Ascending, 1, 25);
        Assert.NotNull(list.Value);
        Assert.Single(list.Value.Results);

        using var fileLogger = new XunitLogger<MediaFileController>(output);
        var controller = new MediaFileController(fileLogger, new ConfigurationBuilder().Build(), db,
            Substitute.For<IUploadFileStorage>(), new EphemeralDataProtectionProvider(),
            Substitute.For<IBackgroundJobClient>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = HttpContextMockHelpers.CreateContextWithUser(otherEditor),
            },
        };

        var result = await controller.MarkDeleted(file.Id);

        if (canDelete)
        {
            Assert.IsType<OkResult>(result);
            Assert.True((await db.MediaFiles.SingleAsync()).Deleted);
        }
        else
        {
            Assert.IsType<NotFoundObjectResult>(result);
            Assert.False((await db.MediaFiles.SingleAsync()).Deleted);
        }
    }

    public void Dispose()
    {
        logger.Dispose();
    }

    private static async Task AssertForbidden(Func<Task> action)
    {
        var exception = await Assert.ThrowsAsync<HttpResponseException>(action);
        Assert.Equal(403, exception.Status);
    }

    private static NotificationsEnabledDb CreateDatabase(string name)
    {
        var notifications = Substitute.For<IModelUpdateNotificationSender>();
        return new EditableInMemoryDatabaseFixtureWithNotifications(notifications, name).NotificationsEnabledDatabase;
    }

    private static async Task<User> AddUser(NotificationsEnabledDb db, long id, params GroupType[] groups)
    {
        var user = UserUtilities.CreateUserWithGroups(id, groups);

        await db.Users.AddAsync(user);
        await db.SaveChangesAsync();
        return user;
    }

    /// <summary>
    ///   Creates a developer folder where wiki editors can also upload, and user 3 is blocked
    /// </summary>
    private static async Task<MediaFolder> AddParentFolder(NotificationsEnabledDb db)
    {
        var folder = new MediaFolder("Parent")
        {
            Id = ParentFolderId,
            ContentReadAccess = GroupType.Developer,
            ContentWriteAccess = GroupType.Developer,
            SubFolderModifyAccess = GroupType.Admin,
            FolderModifyAccess = GroupType.Admin,
        };

        folder.AccessRules.Add(new MediaFolderAccessRule
        {
            Group = GroupType.WikiEditor,
            Permissions = MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent,
            Type = AccessRuleType.Allow,
        });
        folder.AccessRules.Add(new MediaFolderAccessRule
        {
            UserId = 3,
            Permissions = MediaFolderPermissions.Read,
            Type = AccessRuleType.Deny,
        });

        await db.MediaFolders.AddAsync(folder);
        await db.SaveChangesAsync();
        return folder;
    }

    private MediaFolderController CreateController(NotificationsEnabledDb db, User user)
    {
        return new MediaFolderController(logger, db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = HttpContextMockHelpers.CreateContextWithUser(user),
            },
        };
    }
}
