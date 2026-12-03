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
}
