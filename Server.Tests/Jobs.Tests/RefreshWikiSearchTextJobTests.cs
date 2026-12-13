namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Controllers;
using Server.Jobs.Maintenance;
using Server.Models;
using Server.Models.Pages;
using Server.Services;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

public class RefreshWikiSearchTextJobTests
{
    [Fact]
    public async Task RegeneratesSearchTextOfOnlyWikiPages()
    {
        await using var database = CreateDatabase();
        var wikiContent = CreateWikiContent();
        database.VersionedPages.AddRange(new VersionedPage("Axon")
        {
            Id = 1,
            Type = PageType.WikiPage,
            LatestContent = "Long extensions of the cell body.",
            WikiSearchText = "axon Long extensions of the cell body.",
            LastEditorId = 5,
        }, new VersionedPage("Unchanged")
        {
            Id = 2,
            Type = PageType.WikiPage,
            LatestContent = "Already fine.",
            WikiSearchText = "Already fine.",
        }, new VersionedPage("News post")
        {
            Id = 3,
            Type = PageType.Post,
            LatestContent = "A post.",
        });
        var operation = new ExecutedMaintenanceOperation("refreshWikiSearchText");
        database.ExecutedMaintenanceOperations.Add(operation);
        await database.SaveChangesAsync();

        var job = new RefreshWikiSearchTextJob(NullLogger<RefreshWikiSearchTextJob>.Instance, database, database,
            wikiContent);
        await job.Execute(operation.Id, CancellationToken.None);

        Assert.Equal("Long extensions of the cell body.",
            (await database.VersionedPages.SingleAsync(p => p.Id == 1)).WikiSearchText);
        Assert.Null((await database.VersionedPages.SingleAsync(p => p.Id == 3)).WikiSearchText);
        Assert.Empty(await database.ModerationRevisions.ToListAsync());
        Assert.False(operation.Failed);
        Assert.NotNull(operation.FinishedAt);
        Assert.Equal("Updated search text for 1 out of 2 wiki page(s)", operation.ExtendedDescription);
    }

    [Fact]
    public void OperationIsAvailableToMaintenanceController()
    {
        using var database = CreateDatabase();
        var controller = new MaintenanceController(NullLogger<MaintenanceController>.Instance, database,
            Substitute.For<Hangfire.IBackgroundJobClient>());
        Assert.Contains(controller.GetAvailableMaintenanceOperations(),
            operation => operation.Name == "refreshWikiSearchText");
    }

    private static NotificationsEnabledDb CreateDatabase()
    {
        return new NotificationsEnabledDb(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, Substitute.For<IModelUpdateNotificationSender>());
    }

    private static WikiContentService CreateWikiContent()
    {
        var configuration = new ConfigurationManager
        {
            ["BaseUrl"] = "https://origin.example/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        };
        var converter = new MediaLinkConverter(configuration);
        var markdown = new MarkdownService(new HtmlSanitizerService(), new MarkdownBbCodeService(converter));
        return new WikiContentService(markdown, configuration);
    }
}
