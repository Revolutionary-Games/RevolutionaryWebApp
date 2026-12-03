namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Fixtures;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Server.Authorization;
using Server.Controllers;
using Server.Models;
using Server.Services;
using Utilities;
using Xunit;

public class LFSControllerTests
{
    [Fact]
    public void LFSController_LFSResultIsSerializedCorrectly()
    {
        var response = new LFSResponse
        {
            Objects = new List<LFSResponse.LFSObject>
            {
                new("an_oid", 123)
                {
                    Actions = new Dictionary<string, LFSResponse.LFSObject.Action>
                    {
                        {
                            "download", new LFSResponse.LFSObject.DownloadAction
                            {
                                Href = "https://example.com",
                                ExpiresIn = 30,
                            }
                        },
                    },
                },
            },
        };

        var serialized = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(
            @"{""transfer"":""basic"",""objects"":[{""oid"":""an_oid"",""size"":123,""authenticated""" +
            @":true,""actions"":{""download"":{""href"":""https://example.com"",""expires_in"":30,""" +
            @"header"":null}}}]}",
            serialized);
    }

    [Fact]
    public void LFSController_NewPathsUseEveryDigestCharacter()
    {
        var project = new LfsProject { Slug = "project" };
        var tail = new string('0', 60);
        var first = LfsDownloadUrls.OidStoragePath(project, "12ab" + tail);
        var second = LfsDownloadUrls.OidStoragePath(project, "13ac" + tail);

        Assert.Equal($"project/objs/v2/12/ab/{tail}", first);
        Assert.Equal($"project/objs/v2/13/ac/{tail}", second);
    }

    [Fact]
    public async Task PrivateBrowserDownloadsUseTheStoredLegacyPath()
    {
        using var fixture = new EditableInMemoryDatabaseFixture(Guid.NewGuid().ToString());
        var db = fixture.Database;
        var project = new LfsProject { Slug = "project", Name = "Private project", Public = false };
        var oid = new string('a', 64);
        var item = new LfsObject
        {
            LfsProject = project,
            LfsOid = oid,
            StoragePath = "project/objs/a/a/legacy",
            Size = 123,
        };
        var file = new ProjectGitFile
        {
            LfsProject = project,
            LfsOid = oid.ToUpperInvariant(),
            Name = "asset.bin",
            Path = "/",
        };
        await db.LfsObjects.AddAsync(item);
        await db.ProjectGitFiles.AddAsync(file);
        await db.SaveChangesAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Lfs:Download:URL"] = "https://cdn.example.test/",
            ["Lfs:Download:Key"] = "test-key",
        }).Build();
        var quota = Substitute.For<IDownloadQuota>();
        quota.TryReserveAsync(Arg.Any<User?>(), Arg.Any<IPAddress?>(), item.Size).Returns(true);
        var developer = UserUtilities.CreateDeveloperUser(1);
        var controller = new LFSFileDownloadController(db, new LfsDownloadUrls(configuration), quota)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = HttpContextMockHelpers.CreateContextWithUser(developer,
                    scopeRestriction: AuthenticationScopeRestriction.LauncherOnly),
            },
        };

        Assert.IsType<NotFoundObjectResult>(await controller.Download(project.Id, file.Path, file.Name));

        controller.ControllerContext.HttpContext = HttpContextMockHelpers.CreateContextWithUser(developer);
        var redirect = Assert.IsType<RedirectResult>(await controller.Download(project.Id, file.Path, file.Name));
        Assert.Equal("/" + item.StoragePath, new Uri(redirect.Url).AbsolutePath);
    }
}
