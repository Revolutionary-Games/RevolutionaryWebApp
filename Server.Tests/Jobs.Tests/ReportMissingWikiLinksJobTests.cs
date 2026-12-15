namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Server.Jobs;
using Server.Jobs.RegularlyScheduled;
using Server.Models;
using Server.Models.Pages;
using Server.Services;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

public class ReportMissingWikiLinksJobTests
{
    [Fact]
    public async Task ReportsPagesAndCategoriesWithMissingLinks()
    {
        await using var database = CreateDatabase();
        database.WikiCategories.AddRange(
            new WikiCategory { Id = 1, Name = "Stages", Permalink = "Stages", Introduction = "[A](wiki:Missing)" },
            new WikiCategory { Id = 2, Name = "Fine", Permalink = "Fine", Introduction = "[A](wiki:Ascension)" });
        database.WikiRedirects.Add(new WikiRedirect("Old_Name", "Ascension"));
        var hidden = MakeArticle(3, "Hidden", "[A](wiki:Hidden_Missing)");
        hidden.Visibility = PageVisibility.VisibleToDevelopers;
        database.VersionedPages.AddRange(
            MakeArticle(1, "Ascension", "[God Tools](wiki:God_Tools), [again](wiki:God_Tools) and " +
                "[web](wiki:Web_Only), [redirect](wiki:Old_Name), [Fine](wiki:Category:Fine), [x](wiki:Nope)"),
            MakeArticle(2, "Web_Only", "[Main page](wiki:Ascension)"), hidden);
        await database.SaveChangesAsync();
        var jobs = Substitute.For<IBackgroundJobClient>();
        var job = new ReportMissingWikiLinksJob(database, Configuration("configured"), CreateContent(), jobs);

        await job.Execute(CancellationToken.None);

        jobs.Received(1).Create(Arg.Is<Job>(queued =>
            queued.Type == typeof(SendDiscordWebhookMessageJob) &&
            (string)queued.Args[0] == "WikiWarnings" &&
            (string)queued.Args[1] == "Wiki pages with links to missing pages: 2\n" +
            "- Category: Stages <https://cdn.example/wiki/Category:Stages>: Missing\n" +
            "- Ascension <https://cdn.example/wiki/Ascension>: God_Tools, Nope"), Arg.Any<EnqueuedState>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotReportWithoutProblemsOrWebhook(bool configured)
    {
        await using var database = CreateDatabase();
        database.VersionedPages.Add(MakeArticle(1, "Ascension",
            configured ? "[Self](wiki:Ascension)" : "[Missing](wiki:Missing)"));
        await database.SaveChangesAsync();
        var jobs = Substitute.For<IBackgroundJobClient>();
        var job = new ReportMissingWikiLinksJob(database, Configuration(configured ? "configured" : null),
            CreateContent(), jobs);

        await job.Execute(CancellationToken.None);

        jobs.DidNotReceiveWithAnyArgs().Create(null!, null!);
    }

    private static VersionedPage MakeArticle(long id, string slug, string markdown)
    {
        return new VersionedPage(slug.Replace('_', ' '))
        {
            Id = id,
            Permalink = slug,
            Type = PageType.WikiPage,
            Visibility = PageVisibility.Public,
            LatestContent = markdown,
        };
    }

    private static WikiContentService CreateContent()
    {
        var configuration = new ConfigurationManager
        {
            ["BaseUrl"] = "https://origin.example/",
            ["CDN:WikiUrl"] = "https://cdn.example/wiki/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        };
        var markdown = new MarkdownService(new HtmlSanitizerService(),
            new MarkdownBbCodeService(new MediaLinkConverter(configuration)));
        return new WikiContentService(markdown, configuration);
    }

    private static ApplicationDbContext CreateDatabase()
    {
        return new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    }

    private static IConfiguration Configuration(string? webhook)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Discord:WikiWarnings"] = webhook,
        }).Build();
    }
}
