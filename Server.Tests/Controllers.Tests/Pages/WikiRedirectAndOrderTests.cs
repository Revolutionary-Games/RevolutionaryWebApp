namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Server.Controllers.Pages;
using Server.Models;
using Server.Models.Pages;
using Server.Services;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

public sealed class WikiRedirectAndOrderTests : IDisposable
{
    private readonly WikiContentService content;
    private readonly PageRenderer renderer;
    private readonly ApplicationDbContext database;
    private readonly CustomMemoryCache cache = new();

    public WikiRedirectAndOrderTests()
    {
        var configuration = new ConfigurationManager
        {
            ["BaseUrl"] = "https://origin.example/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        };
        var converter = new MediaLinkConverter(configuration);
        var markdown = new MarkdownService(new HtmlSanitizerService(), new MarkdownBbCodeService(converter));
        content = new WikiContentService(markdown, configuration);
        renderer = new PageRenderer(configuration, markdown, converter, content);
        database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    }

    [Theory]
    [InlineData("Nucleus", "https://origin.example/wiki/Nucleus")]
    [InlineData("Nucleus#section-requirements", "https://origin.example/wiki/Nucleus#section-requirements")]
    [InlineData("Category:Organelles", "https://origin.example/wiki/Category:Organelles")]
    public async Task MissingPageFollowsRedirect(string target, string expected)
    {
        await database.WikiRedirects.AddAsync(new WikiRedirect("Old_Name", target));
        await database.SaveChangesAsync();

        var redirect = Assert.IsType<RedirectResult>(await CreateController().Article("Old_Name"));

        Assert.Equal(expected, redirect.Url);
        Assert.False(redirect.Permanent);
    }

    [Fact]
    public async Task PagesTakePrecedenceOverRedirectsAndPrivateWikiIgnoresThem()
    {
        await database.VersionedPages.AddAsync(MakeArticle("Real_Page", "Content"));
        await database.WikiRedirects.AddRangeAsync(new WikiRedirect("Real_Page", "Other"),
            new WikiRedirect("Old_Name", "Real_Page"));
        await database.SaveChangesAsync();
        var controller = CreateController();

        var page = Assert.IsType<ViewResult>(await controller.Article("Real_Page"));
        Assert.Equal("Real Page", Assert.IsType<WikiViewModel>(page.Model).Title);

        var missing = Assert.IsType<ViewResult>(await controller.PrivateArticle("Old_Name"));
        Assert.Null(Assert.IsType<WikiViewModel>(missing.Model).Article);
        Assert.Equal(StatusCodes.Status404NotFound, controller.Response.StatusCode);
    }

    [Fact]
    public async Task PageNoticeIsPassedToView()
    {
        var article = MakeArticle("Old_Plans", "Content");
        article.ThriveopediaNotice = ThriveopediaNotice.Outdated;
        await database.VersionedPages.AddAsync(article);
        await database.SaveChangesAsync();

        var view = Assert.IsType<ViewResult>(await CreateController().Article("Old_Plans"));

        Assert.Equal(ThriveopediaNotice.Outdated, Assert.IsType<WikiViewModel>(view.Model).Notice);
    }

    [Fact]
    public async Task CategoryListsOrderedPagesFirst()
    {
        var category = new WikiCategory { Id = 2, Name = "Stages", Permalink = "Stages" };
        await database.WikiCategories.AddAsync(category);

        var space = MakeArticle("Space_Stage", "Space");
        space.WikiCategoryOrder = 8;
        var microbe = MakeArticle("Microbe_Stage", "Microbe");
        microbe.WikiCategoryOrder = 1;
        await database.VersionedPages.AddRangeAsync(MakeArticle("About_Stages", "Unordered"), space, microbe);
        await database.SaveChangesAsync();

        var view = Assert.IsType<ViewResult>(await CreateController().Category("Stages"));

        Assert.Equal(["Microbe Stage", "Space Stage", "About Stages"],
            Assert.IsType<WikiViewModel>(view.Model).DirectoryArticles.Select(a => a.Title));
        Assert.Empty(Assert.IsType<WikiViewModel>(view.Model).DirectoryArticleGroups);
    }

    [Fact]
    public async Task LargeCategoryIsGroupedByOrderThenLetter()
    {
        await database.WikiCategories.AddAsync(new WikiCategory { Id = 2, Name = "Parts", Permalink = "Parts" });

        var first = MakeArticle("Cytoplasm", "Ordered");
        first.WikiCategoryOrder = 1;
        var second = MakeArticle("Nucleus", "Ordered");
        second.WikiCategoryOrder = 2;
        var alsoSecond = MakeArticle("Mitochondrion", "Ordered");
        alsoSecond.WikiCategoryOrder = 2;
        await database.VersionedPages.AddRangeAsync(first, second, alsoSecond, MakeArticle("Agent_Vacuole", "A"),
            MakeArticle("axon", "A"), MakeArticle("Binding_Agent", "B"), MakeArticle("Chemoplast", "C"),
            MakeArticle("Flagellum", "F"), MakeArticle("Lysosome", "L"), MakeArticle("3D_Organelles", "Digit"),
            MakeArticle("Ölkörper", "Ö"));
        await database.SaveChangesAsync();

        var view = Assert.IsType<ViewResult>(await CreateController().Category("Parts"));
        var model = Assert.IsType<WikiViewModel>(view.Model);

        Assert.Equal(11, model.DirectoryArticles.Count);
        Assert.Equal(["1.", "2.", "0–9", "A", "B", "C", "F", "L", "Ö"],
            model.DirectoryArticleGroups.Select(g => g.Heading));
        Assert.Equal(["Mitochondrion", "Nucleus"], model.DirectoryArticleGroups[1].Articles.Select(a => a.Title));
        Assert.Equal(["Agent Vacuole", "axon"], model.DirectoryArticleGroups[3].Articles.Select(a => a.Title));
        Assert.Equal("Agent Vacuole".Length + 3, model.DirectoryColumnWidth);
    }

    [Fact]
    public void ColumnWidthIsLimited()
    {
        Assert.Equal(WikiCategoryListing.MinColumnWidth,
            WikiCategoryListing.ColumnWidth([new WikiViewModel.WikiLink("Short", "Short")]));
        Assert.Equal(WikiCategoryListing.MaxColumnWidth, WikiCategoryListing.ColumnWidth([
            new WikiViewModel.WikiLink("Short", "Short"),
            new WikiViewModel.WikiLink(new string('a', 100), "Long"),
        ]));
    }

    [Theory]
    [InlineData("Page", true)]
    [InlineData("Page#section-some-heading", true)]
    [InlineData("Category:Some_Category", true)]
    [InlineData("Page#bad fragment", false)]
    [InlineData("https://example.com", false)]
    [InlineData("", false)]
    [InlineData("Category:", false)]
    public void RedirectTargetValidation(string target, bool valid)
    {
        Assert.Equal(valid, WikiRoutes.IsValidRedirectTarget(target));
    }

    public void Dispose()
    {
        database.Dispose();
        cache.Cache.Dispose();
    }

    private static VersionedPage MakeArticle(string slug, string markdown)
    {
        return new VersionedPage(slug.Replace('_', ' '))
        {
            Permalink = slug,
            Type = PageType.WikiPage,
            WikiCategoryId = 2,
            Visibility = PageVisibility.Public,
            LatestContent = markdown,
        };
    }

    private WikiController CreateController()
    {
        return new WikiController(database, renderer, content, cache, Substitute.For<IDistributedCache>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }
}
