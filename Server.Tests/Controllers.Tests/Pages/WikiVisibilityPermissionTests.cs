namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Hubs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Server.Controllers.Pages;
using Server.Filters;
using Server.Models;
using Server.Models.Pages;
using Server.Services;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Shared.Services;
using TestUtilities.Utilities;
using Utilities;
using Xunit;
using Xunit.Abstractions;

public sealed class WikiVisibilityPermissionTests
{
    private readonly ITestOutputHelper output;

    public WikiVisibilityPermissionTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Theory]
    [InlineData(PageVisibility.Public)]
    [InlineData(PageVisibility.HiddenDraft)]
    public async Task DevelopersCannotMakePrivateWikiPageVisible(PageVisibility newVisibility)
    {
        var (controller, database, page) = await CreateSetup([GroupType.Developer, GroupType.WikiEditor]);

        var dto = page.GetDTO(1);
        dto.Visibility = newVisibility;

        var exception = await Assert.ThrowsAsync<HttpResponseException>(() => controller.UpdatePage(page.Id, dto));
        Assert.Equal(StatusCodes.Status403Forbidden, exception.Status);

        var unchanged = await database.Database.VersionedPages.FindAsync(page.Id);
        Assert.NotNull(unchanged);
        Assert.Equal(PageVisibility.VisibleToDevelopers, unchanged.Visibility);
    }

    [Fact]
    public async Task DevelopersCanStillEditPrivateWikiPageContent()
    {
        var (controller, _, page) = await CreateSetup([GroupType.Developer]);

        var dto = page.GetDTO(1);
        dto.LatestContent = "Updated private text";

        Assert.IsType<OkObjectResult>(await controller.UpdatePage(page.Id, dto));
        Assert.Equal(PageVisibility.VisibleToDevelopers, page.Visibility);
    }

    [Theory]
    [InlineData(PageVisibility.Public)]
    [InlineData(PageVisibility.HiddenDraft)]
    public async Task AdminsCanMakePrivateWikiPageVisible(PageVisibility newVisibility)
    {
        var (controller, _, page) = await CreateSetup([GroupType.Admin]);

        var dto = page.GetDTO(1);
        dto.Visibility = newVisibility;

        Assert.IsType<OkObjectResult>(await controller.UpdatePage(page.Id, dto));
        Assert.Equal(newVisibility, page.Visibility);
    }

    private async Task<(WikiPagesController Controller, EditableInMemoryDatabaseFixtureWithNotifications Database,
        VersionedPage Page)> CreateSetup(GroupType[] groups)
    {
        var database = new EditableInMemoryDatabaseFixtureWithNotifications(
            Substitute.For<IModelUpdateNotificationSender>(), $"WikiVisibility{Guid.NewGuid()}");

        var user = new User("developer@example.com", "developer")
        {
            Id = 1,
            Local = true,
        };
        user.ForceResolveGroupsForTesting(new CachedUserGroups(groups));

        await database.Database.Users.AddAsync(user);
        await database.Database.WikiCategories.AddAsync(new WikiCategory
        {
            Id = 1,
            Name = "Notes",
            Permalink = "Notes",
        });

        var page = new VersionedPage("Secret")
        {
            Permalink = "Secret",
            Type = PageType.WikiPage,
            Visibility = PageVisibility.VisibleToDevelopers,
            WikiCategoryId = 1,
            LatestContent = "Private text",
            PublishedAt = DateTime.UtcNow,
            CreatorId = user.Id,
            LastEditorId = user.Id,
        };
        await database.Database.VersionedPages.AddAsync(page);
        await database.Database.SaveChangesAsync();

        var configuration = new ConfigurationManager
        {
            ["BaseUrl"] = "https://origin.example/",
            ["CDN:WikiUrl"] = "https://cdn.example/wiki/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        };
        var markdown = new MarkdownService(new HtmlSanitizerService(),
            new MarkdownBbCodeService(new MediaLinkConverter(configuration)));

        var controller = new WikiPagesController(new XunitLogger<WikiPagesController>(output),
            database.NotificationsEnabledDatabase, Substitute.For<IBackgroundJobClient>(),
            Substitute.For<IHubContext<NotificationsHub, INotifications>>(), Substitute.For<IDistributedCache>(),
            new WikiContentService(markdown, configuration))
        {
            UsePageUpdateTransaction = false,
            ControllerContext = new ControllerContext
            {
                HttpContext = HttpContextMockHelpers.CreateContextWithUser(user),
            },
        };

        return (controller, database, page);
    }
}
