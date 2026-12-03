namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Threading.Tasks;
using DevCenterCommunication.Models;
using DevCenterCommunication.Models.Enums;
using Fixtures;
using Hangfire;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;
using Server.Controllers;
using Server.Filters;
using Server.Models;
using Server.Services;
using Server.Utilities;
using Shared;
using Shared.Models;
using Utilities;
using Xunit;
using FileAccess = DevCenterCommunication.Models.Enums.FileAccess;

public class DevBuildSecurityTests(RealUnitTestDatabaseFixture fixture) : IClassFixture<RealUnitTestDatabaseFixture>
{
    [Fact]
    public async Task SecureReplacementBlocksDownloadsUntilTheReplacementHashIsVerified()
    {
        var connection = new NpgsqlConnectionStringBuilder(fixture.GetConnectionStringForAdditionalDatabase())
        {
            Database = $"devbuild_security_{Guid.NewGuid():N}",
        };

        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection.ConnectionString)
            .UseSnakeCaseNamingConvention().Options;
        await using var db = new NotificationsEnabledDb(options, Substitute.For<IModelUpdateNotificationSender>());
        await db.Database.EnsureCreatedAsync();

        try
        {
            var root = new StorageItem { Name = "DevBuild files", Ftype = FileType.Folder, AllowParentless = true };
            var folder = new StorageItem { Name = "Dehydrated", Ftype = FileType.Folder, Parent = root };
            var item = new StorageItem
            {
                Name = "build.7z", Parent = folder, Special = true, ReadAccess = FileAccess.Patron,
            };
            var objectItem = new StorageItem { Name = "object.gz", Parent = folder, ReadAccess = FileAccess.Patron };
            var build = new DevBuild
            {
                BuildHash = "test-commit",
                Platform = "Linux/X11",
                Branch = "master",
                BuildZipHash = "original-hash",
                Anonymous = true,
                StorageItem = item,
                DehydratedObjects = [new DehydratedObject { Sha3 = "object-hash", StorageItem = objectItem }],
            };
            await db.DevBuilds.AddAsync(build);
            await db.SaveChangesAsync();

            foreach (var oldItem in new[] { item, objectItem })
            {
                var oldVersion = await oldItem.CreateNextVersion(db, null);
                var oldFile = await oldVersion.CreateStorageFile(db, DateTime.UtcNow.AddMinutes(1), 123);
                oldFile.OnVersionUploadFinished(oldVersion);
            }

            await db.SaveChangesAsync();

            var remote = Substitute.For<IGeneralRemoteStorage>();
            remote.Configured.Returns(true);
            remote.CreatePresignedUploadURL(Arg.Any<string>(), Arg.Any<TimeSpan>())
                .Returns("https://storage.example.test/upload");
            remote.TokenMatchesFile(Arg.Any<StorageUploadVerifyToken>(), Arg.Any<StorageFile>()).Returns(true);
            remote.HandleFinishedUploadToken(db, Arg.Any<StorageUploadVerifyToken>()).Returns(call =>
                call.Arg<ApplicationDbContext>().StorageFiles.Include(file => file.StorageItemVersions)
                    .ThenInclude(version => version.StorageItem)
                    .SingleAsync(f => f.Id == call.Arg<StorageUploadVerifyToken>().FileId));
            remote.PerformFileUploadSuccessActions(Arg.Any<StorageFile>(), db).Returns(call =>
                BaseRemoteStorage.DoPerformFileUploadSuccessActionsBase(call.Arg<StorageFile>(),
                    call.Arg<ApplicationDbContext>()));
            remote.ComputeSha3OfObject(Arg.Any<string>()).Returns("mismatched-hash", "trusted-hash");

            var upload = new DevBuildUploadController(NullLogger<DevBuildUploadController>.Instance, db,
                Substitute.For<IBackgroundJobClient>(), remote, new EphemeralDataProtectionProvider())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = HttpContextMockHelpers.CreateContextWithUser(UserUtilities.CreateDeveloperUser(12)),
                },
            };
            upload.HttpContext.Items[AppInfo.AccessKeyMiddlewareKey] =
                new AccessKey { KeyType = AccessKeyType.DevBuilds };

            var offer = await upload.StartDevBuildUpload(new DevBuildUploadRequest
            {
                BuildHash = build.BuildHash, BuildPlatform = build.Platform, BuildBranch = build.Branch,
                BuildSize = 123,
                BuildZipHash = "trusted-hash", RequiredDehydratedObjects = ["object-hash"],
            });
            Assert.False(build.Anonymous);
            Assert.True(build.ConvertingToSecure);

            var downloads = Substitute.For<IGeneralRemoteDownloadUrls>();
            downloads.Configured.Returns(true);
            downloads.CreateDownloadFor(Arg.Any<StorageFile>(), Arg.Any<TimeSpan>())
                .Returns("https://storage.example.test/download");
            var launcher = new LauncherController(NullLogger<LauncherController>.Instance, db, downloads)
            {
                ControllerContext = upload.ControllerContext,
            };
            var generic = new DownloadController(NullLogger<DownloadController>.Instance, db, downloads,
                Substitute.For<IDownloadQuota>()) { ControllerContext = upload.ControllerContext };

            Assert.IsType<ConflictObjectResult>((await launcher.DownloadBuild(build.Id)).Result);
            Assert.IsType<ConflictObjectResult>(await generic.DownloadStorageItem(objectItem.Id, null));
            var objectRequest = new DevBuildDehydratedObjectDownloadRequest
            {
                Objects = [new DehydratedObjectIdentification("object-hash")],
            };
            var blocked =
                await Assert.ThrowsAsync<HttpResponseException>(() => launcher.DownloadDehydrated(objectRequest));
            Assert.Equal(StatusCodes.Status409Conflict, blocked.Status);

            var finish = new TokenForm { Token = Assert.IsType<DevBuildUploadResult>(offer.Value).VerifyToken };
            Assert.IsType<BadRequestObjectResult>(await upload.FinishUpload(finish));
            Assert.IsType<ConflictObjectResult>((await launcher.DownloadBuild(build.Id)).Result);

            Assert.IsType<OkResult>(await upload.FinishUpload(finish));
            Assert.False(build.ConvertingToSecure);
            Assert.Equal("trusted-hash", build.BuildZipHash);
            Assert.NotNull((await launcher.DownloadBuild(build.Id)).Value);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task BuildOfTheDayRejectsAnUnverifiedAnonymousSiblingBeforeChangingThePreviousPromotion()
    {
        await using var db = new NotificationsEnabledDb(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, Substitute.For<IModelUpdateNotificationSender>());
        var previous = new DevBuild { BuildHash = "yesterday", Branch = "master", BuildOfTheDay = true };
        var selected = new DevBuild
        {
            BuildHash = "today", Branch = "master", Platform = "Linux/X11", Description = "Today's build",
        };
        var sibling = new DevBuild
        {
            BuildHash = "today", Branch = "master", Platform = "Windows Desktop", Anonymous = true,
        };
        await db.DevBuilds.AddRangeAsync(previous, selected, sibling);
        await db.SaveChangesAsync();

        using var controller = new DevBuildsController(NullLogger<DevBuildsController>.Instance, db, null!);
        var result = Assert.IsType<BadRequestObjectResult>(await controller.SetBuildOfTheDay(selected.Id));

        Assert.Contains("Verify all sibling builds", Assert.IsType<string>(result.Value));
        Assert.True(previous.BuildOfTheDay);
        Assert.False(selected.BuildOfTheDay);
        Assert.False(sibling.BuildOfTheDay);
        Assert.False(sibling.Verified);
    }
}
