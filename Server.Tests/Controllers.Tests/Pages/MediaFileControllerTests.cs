namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using DevCenterCommunication.Models;
using Fixtures;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using RevolutionaryWebApp.Server.Controllers.Pages;
using RevolutionaryWebApp.Server.Jobs.Pages;
using RevolutionaryWebApp.Server.Models;
using RevolutionaryWebApp.Server.Models.Pages;
using RevolutionaryWebApp.Server.Services;
using RevolutionaryWebApp.Shared.Models.Enums;
using RevolutionaryWebApp.Shared.Models.Pages;
using Shared;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using TestUtilities.Utilities;
using Utilities;
using Xunit;
using Xunit.Abstractions;

public sealed class MediaFileControllerTests : IDisposable
{
    private static byte[]? tinyPngBytes;

    private readonly XunitLogger<MediaFileController> logger;

    public MediaFileControllerTests(ITestOutputHelper output)
    {
        logger = new XunitLogger<MediaFileController>(output);
    }

    /// <summary>
    ///   Generates a 1x1 transparent PNG byte array on the first call and then returns it (uses ImageSharp).
    /// </summary>
    /// <returns>Raw data for a PNG file</returns>
    public static byte[] TinyPngBytes()
    {
        if (tinyPngBytes != null)
            return tinyPngBytes;

        // 1x1 valid PNG (transparent)
        var pixels = new Argb32[] { new(255, 255, 255, 0) };
        var image = Image.LoadPixelData(pixels, 1, 1);

        using var memoryStream = new MemoryStream();
        image.SaveAsPng(memoryStream);

        return tinyPngBytes = memoryStream.ToArray();
    }

    [Theory]
    [InlineData(null, "photo #1.png", true)]
    [InlineData(null, null, false)]
    [InlineData(null, "Photo #1.png", false)]
    [InlineData(GroupType.User, "photo #1.png", true)]
    [InlineData(GroupType.User, "photo #123.png", false)]
    [InlineData(GroupType.User, null, false)]
    [InlineData(GroupType.Developer, null, true)]
    [InlineData(GroupType.Developer, "photo #1.png", true)]
    [InlineData(GroupType.Developer, "photo #123.png", true)]
    public async Task MediaFile_RedirectToViewAcceptsExactNameOrMetadataAccess(GroupType? group, string? name,
        bool expectRedirect)
    {
        await using var db = CreateDatabase(nameof(MediaFile_RedirectToViewAcceptsExactNameOrMetadataAccess));
        await AddFolderForFiles(db);
        var file = new MediaFile("photo #1.png", Guid.NewGuid(), folderId: 1, uploadedById: 2)
        {
            Processed = true,
            MetadataVisibility = GroupType.Developer,
            OriginalFileSize = 100,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MediaStorage:Download:URL"] = "https://cdn.example/",
            })
            .Build();
        var httpContext = new DefaultHttpContext();
        User? user = null;
        if (group is { } userGroup)
        {
            user = CreateUser(3, userGroup);
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(user));
            httpContext.Items[AppInfo.CurrentUserMiddlewareKey] = user;
        }

        var controller = new MediaFileController(logger, cfg, db, Substitute.For<IUploadFileStorage>(),
            new EphemeralDataProtectionProvider(), Substitute.For<IBackgroundJobClient>())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };
        var quota = Substitute.For<IDownloadQuota>();
        quota.TryReserveAsync(user, null, file.OriginalFileSize).Returns(true);

        var action = await controller.RedirectToView(file.Id, quota, name);

        if (expectRedirect)
        {
            var redirect = Assert.IsType<RedirectResult>(action.Result);
            Assert.Equal($"https://cdn.example/{file.GlobalId}/photo%20%231.png", redirect.Url);
            await quota.Received(1).TryReserveAsync(user, null, file.OriginalFileSize);
        }
        else
        {
            Assert.IsType<NotFoundResult>(action.Result);
            Assert.Empty(quota.ReceivedCalls());
        }
    }

    [Fact]
    public async Task MediaFile_DeleteChecksCurrentReferencesAndBlocksOriginalDownloadUntilRestored()
    {
        await using var db =
            CreateDatabase(nameof(MediaFile_DeleteChecksCurrentReferencesAndBlocksOriginalDownloadUntilRestored));
        var user = CreateUser(4, GroupType.User);
        await AddFolderForFiles(db);
        var file = new MediaFile("example.png", Guid.NewGuid(), folderId: 1, uploadedById: user.Id)
        {
            Processed = true,
            OriginalFileSize = 100,
        };
        var page = new VersionedPage("Current page")
        {
            LatestContent = $"![Example](media:png:{file.GlobalId:N})",
        };

        await db.MediaFiles.AddAsync(file);
        await db.VersionedPages.AddAsync(page);
        await db.SaveChangesAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MediaStorage:Download:URL"] = "https://cdn.example/",
        }).Build();
        var controller = new MediaFileController(logger, configuration, db, Substitute.For<IUploadFileStorage>(),
            new EphemeralDataProtectionProvider(), Substitute.For<IBackgroundJobClient>())
        {
            ControllerContext = new ControllerContext
                { HttpContext = HttpContextMockHelpers.CreateContextWithUser(user) },
        };

        var pageConflict = Assert.IsType<ConflictObjectResult>(await controller.MarkDeleted(file.Id));
        Assert.Contains(page.Title, Assert.IsType<string>(pageConflict.Value), StringComparison.Ordinal);
        Assert.False(file.Deleted);

        var part = new SiteLayoutPart(null, "Sidebar image", SiteLayoutPartType.Sidebar) { ImageId = file.GlobalId };
        await db.SiteLayoutParts.AddAsync(part);
        await db.MediaFileUsages.AddAsync(new MediaFileUsage
        {
            MediaFileGuid = file.GlobalId,
            UsedByResource = page.Id,
            Usage = MediaFileUsage.UsageType.Page,
        });
        page.LatestContent = "Image removed";
        await db.SaveChangesAsync();

        var siteConflict = Assert.IsType<ConflictObjectResult>(await controller.MarkDeleted(file.Id));
        Assert.Contains(part.AltText, Assert.IsType<string>(siteConflict.Value), StringComparison.Ordinal);
        Assert.False(file.Deleted);

        db.SiteLayoutParts.Remove(part);
        await db.SaveChangesAsync();

        Assert.IsType<OkResult>(await controller.MarkDeleted(file.Id));
        Assert.NotNull(file.DeletedAt);
        var quota = Substitute.For<IDownloadQuota>();
        var response = await controller.RedirectToView(file.Id, quota, file.Name);
        var deleted = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status410Gone, deleted.StatusCode);
        Assert.Empty(quota.ReceivedCalls());

        Assert.IsType<OkResult>(await controller.RestoreDeleted(file.Id));
        Assert.False(file.Deleted);
        Assert.Null(file.DeletedAt);
    }

    [Fact]
    public async Task MediaFile_MakeLosslessRequiresWriteAccessAndOnlyQueuesOnce()
    {
        await using var db = CreateDatabase(nameof(MediaFile_MakeLosslessRequiresWriteAccessAndOnlyQueuesOnce));
        var uploader = CreateUser(4, GroupType.Developer);
        var otherUser = CreateUser(5, GroupType.User);
        await AddFolderForFiles(db);
        var file = new MediaFile("example.png", Guid.NewGuid(), folderId: 1, uploadedById: uploader.Id)
        {
            MetadataVisibility = GroupType.User,
            ModifyAccess = GroupType.Developer,
            Processed = true,
            AllowLossyWebpPreviews = true,
        };
        await db.MediaFiles.AddAsync(file);
        await db.SaveChangesAsync();

        var jobs = Substitute.For<IBackgroundJobClient>();
        var controller = new MediaFileController(logger, new ConfigurationBuilder().Build(), db,
            Substitute.For<IUploadFileStorage>(), new EphemeralDataProtectionProvider(), jobs)
        {
            ControllerContext = new ControllerContext
                { HttpContext = HttpContextMockHelpers.CreateContextWithUser(otherUser) },
        };

        Assert.IsType<NotFoundObjectResult>(await controller.MakeLossless(file.Id));
        Assert.True(file.AllowLossyWebpPreviews);
        Assert.True(file.GetInfo().AllowLossyWebpPreviews);
        Assert.True(file.GetDTO().AllowLossyWebpPreviews);
        Assert.Empty(jobs.ReceivedCalls());

        controller.ControllerContext.HttpContext = HttpContextMockHelpers.CreateContextWithUser(uploader);
        Assert.IsType<AcceptedResult>(await controller.MakeLossless(file.Id));
        db.ChangeTracker.Clear();
        var saved = await db.MediaFiles.SingleAsync();
        Assert.False(saved.AllowLossyWebpPreviews);
        Assert.False(saved.GetInfo().AllowLossyWebpPreviews);
        Assert.False(saved.GetDTO().AllowLossyWebpPreviews);

        Assert.IsType<ConflictObjectResult>(await controller.MakeLossless(file.Id));
        jobs.Received(1).Create(Arg.Is<Job>(job => job.Type == typeof(RegenerateLosslessMediaPreviewsJob) &&
            (long)job.Args[0] == file.Id), Arg.Any<EnqueuedState>());
    }

    [Theory]
    [InlineData("image.png", false, false)]
    [InlineData("image.png", true, true)]
    [InlineData("image.jpg", true, false)]
    public async Task MediaFile_StartUploadReturnsUrlAndSchedulesCleanup(string fileName, bool allowLossy,
        bool expectedLossy)
    {
        // Arrange
        await using var db = CreateDatabase(
            $"{nameof(MediaFile_StartUploadReturnsUrlAndSchedulesCleanup)}-{fileName}-{allowLossy}");

        var storage = Substitute.For<IUploadFileStorage>();
        storage.CreatePresignedUploadURL(Arg.Any<string>(), Arg.Any<TimeSpan>())
            .Returns(ci =>
            {
                var path = ci.ArgAt<string>(0);
                return $"https://example/upload/{path}";
            });

        var jobs = Substitute.For<IBackgroundJobClient>();

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Not used in these tests, but constructor requires it for view redirect endpoint
                ["MediaStorage:Download:URL"] = "https://cdn.example/",
            })
            .Build();

        var controller = new MediaFileController(logger, cfg, db, storage, new EphemeralDataProtectionProvider(), jobs);

        var user = CreateUser(42, GroupType.User, GroupType.Developer);
        await db.Users.AddAsync(user);
        var folder = new MediaFolder("TestFolder")
        {
            Id = 100,
            ContentWriteAccess = GroupType.User,
            ContentReadAccess = GroupType.User,
            OwnedById = user.Id,
            LastModifiedById = user.Id,
        };
        await db.MediaFolders.AddAsync(folder);
        await db.SaveChangesAsync();

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = HttpContextMockHelpers.CreateContextWithUser(user),
        };

        var request = new UploadMediaFileRequestForm
        {
            MediaFileId = Guid.NewGuid(),
            Name = fileName,
            Folder = folder.Id,
            Size = TinyPngBytes().Length,
            AllowLossyWebpPreviews = allowLossy,
            MetadataVisibility = GroupType.User,
            ModifyAccess = GroupType.User,
        };

        // Act
        var action = await controller.StartUpload(request);

        // Assert
        var ok = Assert.IsType<UploadRequestResponse>(Assert.IsType<ActionResult<UploadRequestResponse>>(action).Value);
        Assert.NotNull(ok.UploadUrl);
        Assert.False(string.IsNullOrWhiteSpace(ok.VerifyToken));

        // Ensure DB has created the file and updated quota
        var created = await db.MediaFiles.SingleAsync(m => m.GlobalId == request.MediaFileId);
        Assert.Equal(request.Name, created.Name);
        Assert.Equal(request.Size, created.OriginalFileSize);
        Assert.Equal(expectedLossy, created.AllowLossyWebpPreviews);

        var updatedUser = await db.Users.FindAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.Equal(request.Size, updatedUser.UploadQuotaUsed);

        // Verify storage was called with the upload path for the created media file
        var expectedPath = created.GetUploadPath();
        storage.Received(1).CreatePresignedUploadURL(expectedPath, AppInfo.RemoteStorageUploadExpireTime);

        // Verify a cleanup job was scheduled
        Assert.NotEmpty(jobs.ReceivedCalls());
    }

    [Fact]
    public async Task MediaFile_FinishUploadVerifiesStorage()
    {
        // Arrange
        var db = CreateDatabase(nameof(MediaFile_FinishUploadVerifiesStorage));
        var storage = Substitute.For<IUploadFileStorage>();
        var jobs = Substitute.For<IBackgroundJobClient>();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MediaStorage:Download:URL"] = "https://cdn.example/",
            })
            .Build();

        var dataProtection = new EphemeralDataProtectionProvider();

        var controller = new MediaFileController(logger, cfg, db, storage, dataProtection, jobs)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var user = CreateUser(55, GroupType.User, GroupType.Developer);
        await db.Users.AddAsync(user);
        var folder = new MediaFolder("FinishFolder")
        {
            Id = 200,
            ContentWriteAccess = GroupType.User,
            ContentReadAccess = GroupType.User,
            OwnedById = user.Id,
            LastModifiedById = user.Id,
        };
        await db.MediaFolders.AddAsync(folder);

        var file = new MediaFile("photo.png", Guid.NewGuid(), folder.Id, user.Id)
        {
            OriginalFileSize = TinyPngBytes().Length,
            MetadataVisibility = GroupType.User,
            ModifyAccess = GroupType.User,
        };
        await db.MediaFiles.AddAsync(file);
        await db.SaveChangesAsync();

        // Build a verification token as controller would return earlier
        var protector = dataProtection.CreateProtector("MediaFileController.Upload.v1").ToTimeLimitedDataProtector();
        var tokenJson =
            System.Text.Json.JsonSerializer.Serialize(
                new MediaFileController.UploadVerifyToken { TargetItem = file.Id });
        var token = protector.Protect(tokenJson, AppInfo.RemoteStorageUploadExpireTime);

        // Mock storage interactions
        var uploadPath = file.GetUploadPath();
        var processingPath = file.GetIntermediateProcessingPath();

        storage.GetObjectSize(uploadPath).Returns(file.OriginalFileSize);
        storage.MoveObject(uploadPath, processingPath).Returns(Task.CompletedTask);
        storage.GetObjectSize(processingPath).Returns(file.OriginalFileSize);

        // Provide a tiny valid PNG so Image.IdentifyAsync succeeds
        var pngBytes = TinyPngBytes();
        storage.GetObjectContent(processingPath)
            .Returns(_ => new MemoryStream(pngBytes, writable: false));

        // Act
        var result = await controller.ReportFinishedUpload(new TokenForm { Token = token });

        // This depends on ImageSharp working, which should work in all test environments
        Assert.IsAssignableFrom<OkResult>(result);

        // Validate calls to storage
        await storage.Received(1).GetObjectSize(uploadPath);
        await storage.Received(1).MoveObject(uploadPath, processingPath);
        await storage.Received(1).GetObjectSize(processingPath);
        await storage.Received(1).GetObjectContent(processingPath);

        // Verify something was scheduled
        Assert.NotEmpty(jobs.ReceivedCalls());
    }

    [Fact]
    public async Task MediaFile_FinishUploadErrorsOnSizeMismatch()
    {
        // Arrange
        var db = CreateDatabase(nameof(MediaFile_FinishUploadErrorsOnSizeMismatch));
        var storage = Substitute.For<IUploadFileStorage>();
        var jobs = Substitute.For<IBackgroundJobClient>();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MediaStorage:Download:URL"] = "https://cdn.example/",
            })
            .Build();

        var dataProtection = new EphemeralDataProtectionProvider();

        var controller = new MediaFileController(logger, cfg, db, storage, dataProtection, jobs);

        var user = CreateUser(77, GroupType.User, GroupType.Developer);
        await db.Users.AddAsync(user);
        var folder = new MediaFolder("MismatchFolder")
        {
            Id = 300,
            ContentWriteAccess = GroupType.User,
            ContentReadAccess = GroupType.User,
            OwnedById = user.Id,
            LastModifiedById = user.Id,
        };
        await db.MediaFolders.AddAsync(folder);

        var file = new MediaFile("mismatch.png", Guid.NewGuid(), folder.Id, user.Id)
        {
            OriginalFileSize = TinyPngBytes().Length,
            MetadataVisibility = GroupType.User,
            ModifyAccess = GroupType.User,
        };
        await db.MediaFiles.AddAsync(file);
        await db.SaveChangesAsync();

        // Build a verification token as controller would return earlier
        var protector = dataProtection.CreateProtector("MediaFileController.Upload.v1").ToTimeLimitedDataProtector();
        var tokenJson =
            System.Text.Json.JsonSerializer.Serialize(
                new MediaFileController.UploadVerifyToken { TargetItem = file.Id });
        var token = protector.Protect(tokenJson, AppInfo.RemoteStorageUploadExpireTime);

        // Mock storage interactions: first size check mismatches
        var uploadPath = file.GetUploadPath();
        storage.GetObjectSize(uploadPath).Returns(file.OriginalFileSize - 1);

        // Deleting partial upload should be attempted
        storage.DeleteObject(uploadPath).Returns(Task.CompletedTask);

        // Act
        var result = await controller.ReportFinishedUpload(new TokenForm { Token = token });

        // Assert: should be BadRequest and not proceed to move
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        var message = Assert.IsType<string>(bad.Value);
        Assert.Contains("partially successful", message, StringComparison.OrdinalIgnoreCase);

        await storage.Received(1).GetObjectSize(uploadPath);
        await storage.Received(1).DeleteObject(uploadPath);

        await storage.DidNotReceiveWithAnyArgs().MoveObject(string.Empty, string.Empty);
        await storage.DidNotReceiveWithAnyArgs().GetObjectContent(string.Empty);

        // No processing job should be scheduled
        Assert.Empty(jobs.ReceivedCalls());
    }

    [Fact]
    public async Task MediaFile_UploadEndToEndSucceeds()
    {
        // Arrange common services
        var db = CreateDatabase(nameof(MediaFile_UploadEndToEndSucceeds));
        var storage = Substitute.For<IUploadFileStorage>();
        var jobs = Substitute.For<IBackgroundJobClient>();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MediaStorage:Download:URL"] = "https://cdn.example/",
            })
            .Build();

        var dataProtection = new EphemeralDataProtectionProvider();

        var controller = new MediaFileController(logger, cfg, db, storage, dataProtection, jobs);

        var user = CreateUser(89, GroupType.User, GroupType.Developer);
        await db.Users.AddAsync(user);
        var folder = new MediaFolder("E2EFolder")
        {
            Id = 400,
            ContentWriteAccess = GroupType.Developer,
            ContentReadAccess = GroupType.User,
            OwnedById = user.Id,
            LastModifiedById = user.Id,
        };
        await db.MediaFolders.AddAsync(folder);
        await db.SaveChangesAsync();

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = HttpContextMockHelpers.CreateContextWithUser(user),
        };

        var size = TinyPngBytes().Length;
        var request = new UploadMediaFileRequestForm
        {
            MediaFileId = Guid.NewGuid(),
            Name = "end-to-end.png",
            Folder = folder.Id,
            Size = size,
            MetadataVisibility = GroupType.User,
            ModifyAccess = GroupType.Developer,
        };

        storage.CreatePresignedUploadURL(Arg.Any<string>(), Arg.Any<TimeSpan>())
            .Returns(ci =>
            {
                var path = ci.ArgAt<string>(0);
                return $"https://example/upload/{path}";
            });

        // Act 1: start upload
        var start = await controller.StartUpload(request);
        var startPayload =
            Assert.IsType<UploadRequestResponse>(Assert.IsType<ActionResult<UploadRequestResponse>>(start).Value);
        Assert.False(string.IsNullOrWhiteSpace(startPayload.VerifyToken));

        // Determine paths for finish stage
        var created = await db.MediaFiles.SingleAsync(m => m.GlobalId == request.MediaFileId);
        var uploadPath = created.GetUploadPath();
        var processingPath = created.GetIntermediateProcessingPath();

        // Set up storage to pass verify stage
        storage.GetObjectSize(uploadPath).Returns(size);
        storage.MoveObject(uploadPath, processingPath).Returns(Task.CompletedTask);
        storage.GetObjectSize(processingPath).Returns(size);
        storage.GetObjectContent(processingPath).Returns(_ => new MemoryStream(TinyPngBytes(), writable: false));

        // Act 2: finish upload
        var finish = await controller.ReportFinishedUpload(new TokenForm { Token = startPayload.VerifyToken });

        // Assert: success and calls made
        Assert.IsType<OkResult>(finish);
        await storage.Received(1).GetObjectSize(uploadPath);
        await storage.Received(1).MoveObject(uploadPath, processingPath);
        await storage.Received(1).GetObjectSize(processingPath);
        await storage.Received(1).GetObjectContent(processingPath);

        // Ensure a processing job was scheduled
        Assert.NotEmpty(jobs.ReceivedCalls());

        // Get the file from the DB to check
        var file = await db.MediaFiles.SingleAsync(m => m.GlobalId == request.MediaFileId);
        Assert.Equal(request.Name, file.Name);
        Assert.Equal(request.Size, file.OriginalFileSize);
        Assert.Equal(request.MetadataVisibility, file.MetadataVisibility);
        Assert.Equal(request.ModifyAccess, file.ModifyAccess);
    }

    public void Dispose()
    {
        logger.Dispose();
    }

    /// <summary>
    ///   Adds folder 1 (if missing) that files can be placed in, as file permission checks need the parent folder
    /// </summary>
    private static async Task AddFolderForFiles(NotificationsEnabledDb db)
    {
        // Some theory tests share the same in-memory database
        if (await db.MediaFolders.AnyAsync(f => f.Id == 1))
            return;

        await db.MediaFolders.AddAsync(new MediaFolder("Files")
        {
            Id = 1,
            ContentReadAccess = GroupType.Developer,
            ContentWriteAccess = GroupType.Developer,
        });
        await db.SaveChangesAsync();
    }

    private static NotificationsEnabledDb CreateDatabase(string name)
    {
        var notifications = Substitute.For<IModelUpdateNotificationSender>();
        var database = new EditableInMemoryDatabaseFixtureWithNotifications(notifications, name);

        return database.NotificationsEnabledDatabase;
    }

    private static User CreateUser(long id, params GroupType[] groups)
    {
        var user = new User($"user{id}@example.com", $"User{id}")
        {
            Id = id,
            Local = true,
            Groups = new List<UserGroup>(),
        };

        // This bypasses the database, but that is acceptable for in-memory testing purposes
        user.ForceResolveGroupsForTesting(new RevolutionaryWebApp.Shared.Models.CachedUserGroups(groups));

        return user;
    }
}
