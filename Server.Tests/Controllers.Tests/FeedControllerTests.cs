namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Threading.Tasks;
using Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Server.Controllers;
using Server.Models;
using Server.Services;
using Xunit;

public class FeedControllerTests
{
    [Fact]
    public async Task HtmlFeedSanitizesStoredMarkupAndTextPreviewUsesItsOwnCacheEntry()
    {
        const string markup = "<p>Example feed content</p><script>/* sample */</script>";
        using var fixture = new EditableInMemoryDatabaseFixture(Guid.NewGuid().ToString());
        var db = fixture.Database;
        await db.CombinedFeeds.AddAsync(new CombinedFeed("sample", string.Empty)
        {
            LatestContent = markup,
            CacheTime = TimeSpan.FromMinutes(1),
        });
        await db.SaveChangesAsync();

        var cache = new CustomMemoryCache();
        using var cacheLifetime = cache.Cache;
        using var controller = new FeedController(new ConfigurationBuilder().Build(), db, cache);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var preview = Assert.IsType<ContentResult>((await controller.GetFeed("sample", true)).Result);
        Assert.Equal("text/plain; charset=utf-8", preview.ContentType);
        Assert.Equal(markup, preview.Content);

        controller.ControllerContext.HttpContext = new DefaultHttpContext();
        var rendered = Assert.IsType<ContentResult>((await controller.GetFeed("sample")).Result);
        Assert.Equal("text/html", rendered.ContentType);
        Assert.Contains("Example feed content", rendered.Content);
        Assert.DoesNotContain("<script>", rendered.Content);
        Assert.Contains("sandbox", controller.Response.Headers.ContentSecurityPolicy.ToString());
    }

    [Fact]
    public async Task HtmlFeedKeepsCombinedFeedTemplateStyling()
    {
        const string markup = """
            <div class="thrive-feed-item-class feed-combined">
            <span class="thrive-feed-icon-github"></span>
            <span class="thrive-feed-title"><span class="thrive-feed-title-main">
            <a class="thrive-feed-title-link" href="https://example.com/item">Example title</a>
            </span><span class="thrive-feed-by"> by
            <span class="thrive-feed-author">Author</span></span><span class="thrive-feed-at"> at
            <span class="thrive-feed-time">2026-06-12 10.00</span></span>
            </span><br><span class="thrive-feed-content">Summary text<br>
            <a class="thrive-feed-item-url" href="https://example.com/item">Read it here</a></span></div>
            </div>
            """;

        var rendered = await GetSanitizedCombinedFeed(markup);

        foreach (var cssClass in new[]
                 {
                     "thrive-feed-item-class feed-combined", "thrive-feed-icon-github", "thrive-feed-title",
                     "thrive-feed-title-main", "thrive-feed-title-link", "thrive-feed-by", "thrive-feed-author",
                     "thrive-feed-at", "thrive-feed-time", "thrive-feed-content", "thrive-feed-item-url",
                 })
        {
            Assert.Contains($"class=\"{cssClass}\"", rendered);
        }

        Assert.Contains("href=\"https://example.com/item\"", rendered);
        Assert.Contains("2026-06-12 10.00", rendered);
    }

    [Fact]
    public async Task HtmlFeedKeepsGitHubAndDiscourseMarkup()
    {
        const string markup = """
            <div class="git-pull-request js-feed-item-view"><div class="body">
            <a class="Link--primary no-underline wb-break-all" aria-label="Org/Repo#1" href="/user"
            rel="noreferrer">user</a>
            <relative-time tense="past" datetime="2026-12-06T06:32:11-08:00"
            data-view-component="true">December 6</relative-time>
            <svg height="16" aria-label="Pull request" class="octicon octicon-git-pull-request" viewBox="0 0 16 16"
            version="1.1" width="16" role="img"><path d="M1.5 3.25a2.25"></path></svg>
            <p dir="auto"><strong>Description</strong></p>
            </div></div>
            <aside class="onebox allowlistedgeneric" data-onebox-src="https://example.com/post">
            <header class="source">
            <img src="https://example.com/icon.png" class="site-icon" width="32" height="32"></header>
            <article class="onebox-body"><div class="aspect-image" style="--aspect-ratio:690/306;">
            <img class="thumbnail" src="https://example.com/a.png"></div>
            <h3><a href="https://example.com/post" target="_blank" rel="noopener">Post</a></h3></article>
            <div style="clear: both"></div></aside>
            """;

        var rendered = await GetSanitizedCombinedFeed(markup);

        Assert.Contains("class=\"Link--primary no-underline wb-break-all\"", rendered);
        Assert.Contains("aria-label=\"Org/Repo#1\"", rendered);
        Assert.Contains("<relative-time", rendered);
        Assert.Contains("December 6", rendered);
        Assert.Contains("viewBox=\"0 0 16 16\"", rendered);
        Assert.Contains("<path d=\"M1.5 3.25a2.25\"", rendered);
        Assert.Contains("dir=\"auto\"", rendered);
        Assert.Contains("<aside class=\"onebox allowlistedgeneric\"", rendered);
        Assert.Contains("data-onebox-src", rendered);
        Assert.Contains("<header class=\"source\">", rendered);
        Assert.Contains("<article class=\"onebox-body\">", rendered);
        Assert.Contains("--aspect-ratio", rendered);
        Assert.Contains("clear: both", rendered);
        Assert.Contains("target=\"_blank\"", rendered);
    }

    [Fact]
    public async Task HtmlFeedStillRemovesScriptsFromAllowedTags()
    {
        const string markup = """
            <div class="item" onclick="alert(1)"><a class="x" href="javascript:alert(1)">Link</a>
            <svg viewBox="0 0 1 1" onload="alert(1)"><script>alert(1)</script>
            <path d="M0 0" onclick="alert(1)"></path></svg>
            <img src="https://example.com/a.png" onerror="alert(1)"><iframe src="https://example.com"></iframe></div>
            """;

        var rendered = await GetSanitizedCombinedFeed(markup);

        Assert.DoesNotContain("alert", rendered);
        Assert.DoesNotContain("javascript:", rendered);
        Assert.DoesNotContain("<script", rendered);
        Assert.DoesNotContain("<iframe", rendered);
        Assert.Contains("<path d=\"M0 0\">", rendered);
    }

    private static async Task<string> GetSanitizedCombinedFeed(string markup)
    {
        using var fixture = new EditableInMemoryDatabaseFixture(Guid.NewGuid().ToString());
        var db = fixture.Database;
        await db.CombinedFeeds.AddAsync(new CombinedFeed("sample", string.Empty)
        {
            LatestContent = markup,
            CacheTime = TimeSpan.FromMinutes(1),
        });
        await db.SaveChangesAsync();

        var cache = new CustomMemoryCache();
        using var cacheLifetime = cache.Cache;
        using var controller = new FeedController(new ConfigurationBuilder().Build(), db, cache);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var rendered = Assert.IsType<ContentResult>((await controller.GetFeed("sample")).Result);
        Assert.NotNull(rendered.Content);
        return rendered.Content;
    }
}
