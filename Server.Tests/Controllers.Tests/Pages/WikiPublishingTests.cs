namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Html.Parser;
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
using Shared;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

public class WikiPublishingTests
{
    private readonly WikiContentService content;
    private readonly PageRenderer renderer;

    public WikiPublishingTests()
    {
        var configuration = new ConfigurationManager
        {
            ["BaseUrl"] = "https://origin.example/",
            ["CDN:WikiUrl"] = "https://cdn.example/wiki/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        };
        var converter = new MediaLinkConverter(configuration);
        var markdown = new MarkdownService(new HtmlSanitizerService(), new MarkdownBbCodeService(converter));
        content = new WikiContentService(markdown, configuration);
        renderer = new PageRenderer(configuration, markdown, converter, content);
    }

    [Fact]
    public async Task ArticleRendersWikiFormattingAndContents()
    {
        var page = MakeArticle("Mitochondrion", """
            :::wiki-infobox-organelle
            ![Organelle model](/images/model.png)

            | Field | Value |
            | --- | --- |
            | Base Cost (MP) | 45 |
            | Upgrades | |
            :::

            Lead with [thrive:compound type="glucose"][/thrive:compound] and [MP](/glossary).

            ## Requirements
            ### Details
            [Nucleus](wiki:Nucleus#section-details)

            :::wiki-float-right
            ![Image](/images/example.png)

            A **caption**.
            :::

            ## Requirements
            A second section with `[thrive:icon]MP[/thrive:icon]` as an example.
            """);
        var rendered = await renderer.RenderPage(page, content.PublicBase, [], true, null, Stopwatch.StartNew(), true);
        using var html = new HtmlParser().ParseDocument(rendered.RenderedHtml);
        Assert.Equal("Organelle model", html.QuerySelector("aside.wiki-infobox img")?.GetAttribute("alt"));
        Assert.Equal("Base Cost (MP)", html.QuerySelector("aside.wiki-infobox th[scope=row]")?.TextContent);
        Assert.Single(html.QuerySelectorAll("aside.wiki-infobox tr"));
        Assert.Equal("A caption.", html.QuerySelector("figure.wiki-float-right figcaption")?.TextContent);
        Assert.Equal("Glucose", html.QuerySelector("p .wiki-inline-icon strong")?.TextContent);
        Assert.Contains("Glucose.svg", html.QuerySelector("p .wiki-inline-icon img")?.GetAttribute("src"));
        Assert.Equal("[thrive:icon]MP[/thrive:icon]", html.QuerySelector("code")?.TextContent);
        Assert.Equal(["#section-requirements", "#section-details", "#section-requirements-2"],
            html.QuerySelectorAll(".wiki-contents a").Select(a => a.GetAttribute("href")));
        Assert.NotNull(html.QuerySelector(".wiki-contents ul ul a"));
        Assert.NotNull(html.QuerySelector("a[href='https://cdn.example/wiki/Nucleus#section-details']"));
    }

    [Fact]
    public async Task InfoBoxTemplatesRenderAsTables()
    {
        foreach (var box in WikiInfoBox.Types)
        {
            // Empty rows are hidden when rendering, so fill in a value for each field
            var markdown = box.MarkdownTemplate().Replace(" | |", " | value |");
            Assert.StartsWith($":::{box.ContainerClass}\n| Field | Value |", markdown.ReplaceLineEndings("\n"));

            var rendered = await renderer.RenderPage(MakeArticle("Example", markdown), content.PublicBase, [], true,
                null, Stopwatch.StartNew(), true);
            using var html = new HtmlParser().ParseDocument(rendered.RenderedHtml);
            Assert.Equal(box.Fields, html.QuerySelectorAll($"aside.{box.ContainerClass} th[scope=row]")
                .Select(h => h.TextContent));
        }
    }

    [Fact]
    public void SearchTextPutsInfoBoxAfterArticleProse()
    {
        var markdown = WikiInfoBox.Organelle.MarkdownTemplate()
            .Replace("| Internal Name | |", "| Internal Name | axon |") + "\n\nLong extensions of the cell body.";

        var searchText = content.GetSearchText(markdown);

        Assert.StartsWith("Long extensions of the cell body.", searchText);
        Assert.EndsWith("Internal Name axon", searchText);
    }

    [Fact]
    public async Task OpenGraphDescriptionSkipsInfoBox()
    {
        var markdown = WikiInfoBox.Organelle.MarkdownTemplate()
            .Replace("| Base Cost (MP) | |", "| Base Cost (MP) | ![Organelle model](/images/axon.png) 40 |")
            .Replace("| Internal Name | |", "| Internal Name | axon |") + "\n\nLong extensions of the cell body.";

        var rendered = await renderer.RenderPage(MakeArticle("Axon", markdown), content.PublicBase, [], true, null,
            Stopwatch.StartNew(), true);

        Assert.Equal("Long extensions of the cell body.", rendered.OpenGraphMetaDescription);
        Assert.Equal("https://cdn.example/images/axon.png", rendered.PreviewImage);
    }

    [Fact]
    public async Task OpenGraphDescriptionSkipsFloat()
    {
        const string markdown = """
            :::wiki-float-right
            ![Disturbance by Sciocont](/images/disturbance.jpg)

            Disturbance by Sciocont
            :::

            Welcome to the wiki.
            """;

        var rendered = await renderer.RenderPage(MakeArticle("Main Page", markdown), content.PublicBase, [], true,
            null, Stopwatch.StartNew(), true);

        Assert.Equal("Welcome to the wiki.", rendered.OpenGraphMetaDescription);
        Assert.Equal("https://cdn.example/images/disturbance.jpg", rendered.PreviewImage);
    }

    [Fact]
    public async Task PublicHistoryKeepsDeveloperRevisionsPrivateAfterPublication()
    {
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var page = MakeArticle("Example", "First public revision");
        var hidden = page.CreatePreviousVersion(1, "Developer-only text");
        hidden.WikiVisibility = PageVisibility.VisibleToDevelopers;
        hidden.EditComment = "Developer-only comment";
        page.LatestContent = "Second public revision";
        var publicRevision = page.CreatePreviousVersion(2, "First public revision");
        publicRevision.WikiVisibility = PageVisibility.Public;
        await database.VersionedPages.AddAsync(page);
        await database.PageVersions.AddRangeAsync(hidden, publicRevision);
        await database.SaveChangesAsync();
        var cache = new CustomMemoryCache();
        using var memory = cache.Cache;
        var controller = new WikiController(database, renderer, content, cache, Substitute.For<IDistributedCache>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.Request.Headers["X-Pull"] = "test";

        var history = Assert.IsType<WikiViewModel>(Assert.IsType<ViewResult>(await controller.History("Example", null))
            .Model);
        Assert.Equal([3, 2], history.Revisions.Select(r => r.Version));
        var earlier = Assert.IsType<WikiViewModel>(Assert.IsType<ViewResult>(await controller.Revision("Example", 2))
            .Model);
        Assert.Contains("First public revision", earlier.Article?.RenderedHtml);
        Assert.DoesNotContain("Developer-only", earlier.Article?.RenderedHtml);
        await controller.Revision("Example", 1);
        Assert.Equal(404, controller.Response.StatusCode);
        Assert.Contains("no-store", controller.Response.Headers.CacheControl.ToString());

        var current = Assert.IsType<RedirectResult>(await controller.Revision("Example", 3));
        Assert.Equal("https://cdn.example/wiki/Example", current.Url);
        Assert.False(current.Permanent);
        Assert.Contains("no-store", controller.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task RecentEditsSeparatePublicAndDeveloperRevisions()
    {
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var page = MakeArticle("Example", "Second public revision");
        var hidden = page.CreatePreviousVersion(1, "Developer-only text");
        hidden.WikiVisibility = PageVisibility.VisibleToDevelopers;
        hidden.EditComment = "Developer-only comment";
        var publicRevision = page.CreatePreviousVersion(2, "First public revision");
        publicRevision.WikiVisibility = PageVisibility.Public;
        publicRevision.EditComment = "Public comment";
        var privatePage = MakeArticle("Secret", "Developer text");
        privatePage.Visibility = PageVisibility.VisibleToDevelopers;
        var now = DateTime.UtcNow;
        hidden.CreatedAt = now.AddHours(-3);
        publicRevision.CreatedAt = now.AddHours(-2);
        page.UpdatedAt = now.AddHours(-1);
        privatePage.UpdatedAt = now;
        await database.VersionedPages.AddRangeAsync(page, privatePage);
        await database.PageVersions.AddRangeAsync(hidden, publicRevision);
        await database.SaveChangesAsync();
        var cache = new CustomMemoryCache();
        using var memory = cache.Cache;
        var controller = new WikiController(database, renderer, content, cache, Substitute.For<IDistributedCache>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.Request.Headers["X-Pull"] = "test";

        var recent = Assert.IsType<WikiViewModel>(Assert.IsType<ViewResult>(await controller.RecentEdits()).Model);
        Assert.Equal([("Example", 3, true), ("Example", 2, false)],
            recent.RecentEdits.Select(e => (e.Slug, e.Version, e.Current)));
        Assert.DoesNotContain(recent.RecentEdits, e => e.Comment == "Developer-only comment");

        var developer = Assert.IsType<WikiViewModel>(Assert.IsType<ViewResult>(await controller.PrivateRecentEdits())
            .Model);
        Assert.Equal([("Secret", 1, true), ("Example", 1, false)],
            developer.RecentEdits.Select(e => (e.Slug, e.Version, e.Current)));
        Assert.Equal([true, false], developer.RecentEdits.Select(e => e.PrivatePage));
    }

    [Fact]
    public async Task RandomArticleRedirectsToPageWithMatchingVisibility()
    {
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var mainPage = MakeArticle(AppInfo.WikiMainPagePermalink, "Main page");
        var privatePage = MakeArticle("Secret", "Developer text");
        privatePage.Visibility = PageVisibility.VisibleToDevelopers;
        await database.VersionedPages.AddRangeAsync(mainPage, MakeArticle("Nucleus", "Text"), privatePage);
        await database.SaveChangesAsync();
        var cache = new CustomMemoryCache();
        using var memory = cache.Cache;
        var controller = new WikiController(database, renderer, content, cache, Substitute.For<IDistributedCache>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var cdnRedirect = Assert.IsType<RedirectResult>(await controller.RandomArticle());
        Assert.Equal("https://cdn.example/wiki/random", cdnRedirect.Url);

        controller.Request.Headers["X-Pull"] = "test";
        for (int i = 0; i < 5; ++i)
        {
            var redirect = Assert.IsType<RedirectResult>(await controller.RandomArticle());
            Assert.Equal("https://cdn.example/wiki/Nucleus", redirect.Url);
            Assert.False(redirect.Permanent);
            Assert.Contains("no-store", controller.Response.Headers.CacheControl.ToString());

            var privateRedirect = Assert.IsType<RedirectResult>(await controller.PrivateRandomArticle());
            Assert.Equal(content.PrivateBase + "Secret", privateRedirect.Url);
        }

        database.VersionedPages.RemoveRange(await database.VersionedPages.ToListAsync());
        await database.SaveChangesAsync();
        var empty = Assert.IsType<RedirectResult>(await controller.RandomArticle());
        Assert.Equal("https://cdn.example/wiki/", empty.Url);
    }

    [Fact]
    public async Task CDNRedirectUsesWikiBaseAndPreservesSearchQuery()
    {
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var cache = new CustomMemoryCache();
        using var memory = cache.Cache;
        var controller = new WikiController(database, renderer, content, cache, Substitute.For<IDistributedCache>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.Request.QueryString = new QueryString("?q=ATP%20storage");
        var redirect = Assert.IsType<RedirectResult>(
            await controller.Suggestions("ATP storage", CancellationToken.None));
        Assert.Equal("https://cdn.example/wiki/search/suggestions?q=ATP%20storage", redirect.Url);
        Assert.True(redirect.Permanent);
        var categoryRedirect = Assert.IsType<RedirectResult>(await controller.Category("Organelles"));
        Assert.Equal("https://cdn.example/wiki/Category:Organelles", categoryRedirect.Url);
    }

    [Fact]
    public void WikiSidebarResolvesWikiPageAndCategoryLinks()
    {
        var (sidebar, _, _) = renderer.ProcessLayoutParts(
        [
            new SiteLayoutPart("wiki:Category:Organelles", "Organelles", SiteLayoutPartType.WikiSidebar),
            new SiteLayoutPart("wiki:Mitochondrion", "Mitochondrion", SiteLayoutPartType.WikiSidebar),
        ], "Category:Organelles");
        Assert.NotNull(sidebar);
        Assert.Equal("https://cdn.example/wiki/Category:Organelles", sidebar[0].LinkTarget);
        Assert.True(sidebar[0].Active);
        Assert.Equal("https://cdn.example/wiki/Mitochondrion", sidebar[1].LinkTarget);
    }

    [Fact]
    public void ExportProducesThriveopediaRegistryAndExcludesPrivateAndWebOnlyPages()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 1,
                Name = "Organelles",
                Permalink = "Organelles",
                Introduction = "Read more.",
                ThriveopediaSection = ThriveopediaSection.Organelles,
            },
            new WikiCategory { Id = 2, Name = "Energy", Permalink = "Energy", ParentId = 1 },
        };
        var page = MakeArticle("Mitochondrion", """
            :::wiki-infobox-organelle
            | Field | Value |
            | --- | --- |
            | Base Cost (MP) | 45 |
            | Internal Name | mitochondrion |
            :::

            [thrive:compound type="glucose"][/thrive:compound]

            ## Requirements
            See [Nucleus](wiki:Nucleus).
            """);
        page.ThriveopediaStages = ThriveopediaStages.Microbe | ThriveopediaStages.Multicellular;
        var webOnly = MakeArticle("Web_Only", "Web content");
        webOnly.WikiWebOnly = true;
        var privatePage = MakeArticle("Private", "Private text");
        privatePage.Visibility = PageVisibility.VisibleToDevelopers;

        VersionedPage[] articles = [page, MakeArticle("Nucleus", "Public nucleus text"), webOnly, privatePage];
        var exported = new WikiExportService(content).Export(categories, articles, LinkTargets(categories, articles));
        Assert.Equal("OrganellesRoot", exported.Wiki.OrganellesRoot?.InternalName);
        Assert.Equal(2, exported.Wiki.Organelles.Count);
        var organelle = exported.Wiki.Organelles[0];
        Assert.Equal("mitochondrion", organelle.InternalName);
        Assert.Equal([0, 1], organelle.RestrictedToStages);
        Assert.Equal("45", Assert.Single(organelle.InfoboxData).DisplayedValue);
        Assert.Equal("[thrive:compound type=\"glucose\"][/thrive:compound]",
            exported.English[organelle.Sections[0].SectionBody]);
        Assert.Contains("[url=thriveopedia:Nucleus]Nucleus[/url]", exported.English[organelle.Sections[1].SectionBody]);
        Assert.DoesNotContain("Private text", exported.English.Values);
    }

    [Fact]
    public void ExportUsesOldWikiKeyAndListFormats()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 2,
                Name = "Organelles",
                Permalink = "Organelles",
                ThriveopediaSection = ThriveopediaSection.Organelles,
            },
        };
        var page = MakeArticle("Mitochondrion", """
            :::wiki-infobox-organelle
            | Field | Value |
            | --- | --- |
            | Gameplay Type | 3D, Strategy, Space |
            | Size | 8 (16) |
            :::

            ## Tight
            - First
            - Second

            ## Loose
            - Has speed below **16**.

            - Has **Normal** or **Double** membrane selected.

            ## Ordered
            1. One
            2. Two
            """);

        var exported = new WikiExportService(content).Export(categories, [page], LinkTargets(categories, [page]));
        var organelle = Assert.Single(exported.Wiki.Organelles);

        Assert.Equal(["WIKI_3D_COMMA_STRATEGY_COMMA_SPACE", "WIKI_8_BRACKET_16"],
            organelle.InfoboxData.Select(f => f.DisplayedValue));
        Assert.Equal("[ul]First\nSecond[/ul]", exported.English[organelle.Sections[0].SectionBody]);
        Assert.Equal("[ul]Has speed below [b]16[/b].[/ul]\n\n" +
            "[ul]Has [b]Normal[/b] or [b]Double[/b] membrane selected.[/ul]",
            exported.English[organelle.Sections[1].SectionBody]);
        Assert.Equal("[ol]One\nTwo[/ol]", exported.English[organelle.Sections[2].SectionBody]);
    }

    [Fact]
    public void ExportUsesWikiCDNForPageUrlsAndLinks()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 2,
                Name = "Organelles",
                Permalink = "Organelles",
                Introduction = "See [Mitochondrion](wiki:Mitochondrion).",
                ThriveopediaSection = ThriveopediaSection.Organelles,
            },
        };
        var page = MakeArticle("Mitochondrion", "See [Nucleus](wiki:Nucleus) and [Web Only](wiki:Web_Only).");
        var webOnly = MakeArticle("Web_Only", "Web content");
        webOnly.WikiWebOnly = true;

        VersionedPage[] articles = [page, MakeArticle("Nucleus", "Nucleus text"), webOnly];
        var exported = new WikiExportService(content).Export(categories, articles, LinkTargets(categories, articles));

        // The game expects links to other wiki pages to point at the wiki CDN rather than the main site
        Assert.Equal("https://cdn.example/wiki/Category:Organelles", exported.Wiki.OrganellesRoot?.Url);
        Assert.Equal(["https://cdn.example/wiki/Mitochondrion", "https://cdn.example/wiki/Nucleus"],
            exported.Wiki.Organelles.Select(p => p.Url));

        var text = exported.English[exported.Wiki.Organelles[0].Sections[0].SectionBody];
        Assert.Contains("[url=thriveopedia:Nucleus]Nucleus[/url]", text);
        Assert.Contains("[url=https://cdn.example/wiki/Web_Only]Web Only[/url]", text);
        Assert.Contains("[url=thriveopedia:Mitochondrion]Mitochondrion[/url]",
            exported.English[exported.Wiki.OrganellesRoot!.Sections[0].SectionBody]);
        Assert.DoesNotContain(exported.English.Values, value => value.Contains("origin.example"));
        Assert.Empty(exported.Warnings);
    }

    [Fact]
    public void ExportRemovesLinksToMissingWikiPagesAndWarnsAboutThem()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 2,
                Name = "Stages",
                Permalink = "Stages",
                Introduction = "See [missing category](wiki:Category:Missing) and [Stages](wiki:Category:Stages).",
                ThriveopediaSection = ThriveopediaSection.Stages,
            },
        };
        var page = MakeArticle("Ascension", """
            Provided you have researched [God Tools](wiki:God_Tools) research, there will be a new panel.
            See also [Redirected](wiki:Old_Name), [Ascension](wiki:Ascension#features) and
            [God Tools again](wiki:God_Tools).
            """);
        var redirects = new[] { "Old_Name" };

        var exported = new WikiExportService(content).Export(categories, [page],
            new WikiLinkTargets(redirects.Append("Ascension"), categories.Select(c => c.Permalink)));

        var text = exported.English[Assert.Single(exported.Wiki.Stages).Sections[0].SectionBody];
        Assert.StartsWith("Provided you have researched God Tools research, there will be a new panel.", text);
        Assert.Contains("God Tools again", text);
        Assert.DoesNotContain("God_Tools", text);
        Assert.Contains("[url=https://cdn.example/wiki/Old_Name]Redirected[/url]", text);
        Assert.Contains("[url=thriveopedia:Ascension]Ascension[/url]", text);

        var intro = exported.English[exported.Wiki.StagesRoot!.Sections[0].SectionBody];
        Assert.StartsWith("See missing category and ", intro);
        Assert.Contains("[url=thriveopedia:StagesRoot]Stages[/url]", intro);

        Assert.Equal([
            "Removed link to missing wiki page \"Category:Missing\" from \"Stages\"",
            "Removed link to missing wiki page \"God_Tools\" from \"Ascension\"",
        ], exported.Warnings);
    }

    [Fact]
    public void ExportConvertsSubscriptsAndSuperscriptsToUnicode()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 2,
                Name = "Organelles",
                Permalink = "Organelles",
                ThriveopediaSection = ThriveopediaSection.Organelles,
            },
        };
        var page = MakeArticle("Chemosynthesis",
            "18H<sub>2</sub>S + 6CO<sub>2</sub> + 3O<sub>2</sub> → C<sub>6</sub>H<sub>12</sub>O<sub>6</sub> " +
            "(carbohydrate) + 12H<sub>2</sub>O + 18S\n\nFe<sup>2+</sup>, 10<sup>-3</sup> and x<sub>max</sub>");

        var exported = new WikiExportService(content).Export(categories, [page], LinkTargets(categories, [page]));
        var text = exported.English[Assert.Single(exported.Wiki.Organelles).Sections[0].SectionBody];

        // Godot's RichTextLabel doesn't support sub or sup tags, so Unicode characters are used instead. Text without
        // Unicode equivalents is kept as plain text.
        Assert.Equal("18H₂S + 6CO₂ + 3O₂ → C₆H₁₂O₆ (carbohydrate) + 12H₂O + 18S\n\nFe²⁺, 10⁻³ and xmax", text);
    }

    [Fact]
    public void ExportUnderlinesThirdLevelHeadings()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 2,
                Name = "Organelles",
                Permalink = "Organelles",
                ThriveopediaSection = ThriveopediaSection.Organelles,
            },
        };
        var page = MakeArticle("Chemoplast", "Intro text.\n\n### Cloud Compounds\n\nSome text.\n\n#### Minor\n\nMore.");

        var exported = new WikiExportService(content).Export(categories, [page], LinkTargets(categories, [page]));
        var text = exported.English[Assert.Single(exported.Wiki.Organelles).Sections[0].SectionBody];

        Assert.Equal("Intro text.\n\n[b][u]Cloud Compounds[/u][/b]\n\nSome text.\n\n[b]Minor[/b]\n\nMore.", text);
    }

    [Fact]
    public void ExportSplitsNestedListsIntoSeparateLists()
    {
        var categories = new[]
        {
            new WikiCategory
            {
                Id = 2,
                Name = "Organelles",
                Permalink = "Organelles",
                ThriveopediaSection = ThriveopediaSection.Organelles,
            },
        };
        var page = MakeArticle("Compounds", """
            - First
            - Compounds exist in several states:
              - Compound clouds
              - In the storage of microbes
            - No compounds enter or leave.
            - Last
            """);

        var exported = new WikiExportService(content).Export(categories, [page], LinkTargets(categories, [page]));
        var text = exported.English[Assert.Single(exported.Wiki.Organelles).Sections[0].SectionBody];

        Assert.Equal("[ul]First\nCompounds exist in several states:[/ul]\n\n" +
            "[ul]Compound clouds\nIn the storage of microbes[/ul]\n\n" +
            "[ul]No compounds enter or leave.\nLast[/ul]", text);
    }

    private static WikiLinkTargets LinkTargets(WikiCategory[] categories, VersionedPage[] articles)
    {
        return new WikiLinkTargets(articles.Where(a => a.Visibility == PageVisibility.Public)
            .Select(a => a.Permalink!), categories.Select(c => c.Permalink));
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
}
