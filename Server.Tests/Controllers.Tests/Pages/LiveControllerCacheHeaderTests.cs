namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;
using NSubstitute;
using Server.Authorization;
using Server.Controllers.Pages;
using Server.Models;
using Server.Models.Pages;
using Server.Services;
using Shared;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

/// <summary>
///   Verifies that the public live site pages keep their (CDN) cacheable headers even for logged-in users, i.e. the
///   forced no-store set when user CSRF tokens are generated must not leak into these pages.
/// </summary>
public class LiveControllerCacheHeaderTests
{
    private const string PagePermalink = "cache-test-page";
    private const string PageContent = "Content of the live page cache test";

    private readonly Guid sessionId = Guid.NewGuid();

    [Fact]
    public async Task LiveController_PageCacheHeadersArePublicForLoggedInUser()
    {
        await using var database = await CreateDatabase(PageType.NormalPage);

        var page = await database.VersionedPages.AsNoTracking().FirstAsync(p => p.Permalink == PagePermalink);
        var expectedMaxAge = page.CalculatedDesiredCacheTime();

        // Sanity check that the page is old enough to get a long cache time
        Assert.True(expectedMaxAge >= TimeSpan.FromHours(4));

        var (response, userWasDetected) = await RequestAsLoggedInUser(database, $"/live/{PagePermalink}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(userWasDetected);
        Assert.Contains(PageContent, await response.Content.ReadAsStringAsync());

        AssertPubliclyCacheable(response, expectedMaxAge);
    }

    [Fact]
    public async Task LiveController_NewsFeedCacheHeadersArePublicForLoggedInUser()
    {
        await using var database = await CreateDatabase(PageType.Post);

        var (response, userWasDetected) = await RequestAsLoggedInUser(database, "/live/news");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(userWasDetected);
        Assert.Contains("News Feed", await response.Content.ReadAsStringAsync());

        AssertPubliclyCacheable(response, TimeSpan.FromMinutes(15));
    }

    private static void AssertPubliclyCacheable(HttpResponseMessage response, TimeSpan expectedMaxAge)
    {
        var cacheControl = response.Headers.CacheControl;

        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.Public);
        Assert.Equal(expectedMaxAge, cacheControl.MaxAge);
        Assert.False(cacheControl.Private);
        Assert.False(cacheControl.NoStore);
        Assert.False(cacheControl.NoCache);
    }

    private async Task<ApplicationDbContext> CreateDatabase(PageType pageType)
    {
        var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        var user = new User("cache-test@example.com", "cacheTest")
        {
            Id = 1,
            Local = true,
        };

        await database.Users.AddAsync(user);

        await database.Sessions.AddAsync(new Session
        {
            Id = sessionId,
            User = user,
            UserId = user.Id,
            CachedUserGroups = user.ProcessGroupDataFromLoadedGroups(),
        });

        // An old page so that it gets a long cache time in release mode
        var updatedAt = DateTime.UtcNow - TimeSpan.FromDays(60);

        await database.VersionedPages.AddAsync(new VersionedPage("Cache test page")
        {
            Permalink = PagePermalink,
            Type = pageType,
            Visibility = PageVisibility.Public,
            LatestContent = PageContent,
            CreatedAt = updatedAt,
            UpdatedAt = updatedAt,
            PublishedAt = updatedAt,
        });

        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();

        return database;
    }

    private async Task<(HttpResponseMessage Response, bool UserWasDetected)> RequestAsLoggedInUser(
        ApplicationDbContext database, string path)
    {
        bool userWasDetected = false;

        using var host = new HostBuilder()
            .ConfigureAppConfiguration(configuration =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    // Debug mode would otherwise disable all caching, making this test pointless
                    [LiveController.DebugUseReleaseCacheHeadersConfigKey] = "true",
                    ["CSRF:Secret"] = "live-cache-header-test-secret-with-enough-bytes",
                    ["CSRF:Expiry"] = "3600",
                });
            })
            .ConfigureWebHost(webHostBuilder =>
            {
                webHostBuilder
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(database);
                        services.AddSingleton<CustomMemoryCache>();
                        services.AddSingleton(Substitute.For<IMediaLinkConverter>());
                        services.AddSingleton<HtmlSanitizerService>();
                        services.AddSingleton<IMarkdownBbCodeService, MarkdownBbCodeService>();
                        services.AddSingleton<MarkdownService>();
                        services.AddSingleton<IPageRenderer, PageRenderer>();

                        // The real CSRF token generator, so that anything in the live page rendering that generates
                        // a user token would also apply its cache control override
                        services.AddHttpContextAccessor();
                        services.AddSingleton<ITokenGenerator, TokenGenerator>();

                        services.AddScoped<CookieOnlyBasicAuthenticationMiddleware>();

                        services.AddControllersWithViews().AddApplicationPart(typeof(LiveController).Assembly);
                        services.AddRazorPages().AddApplicationPart(typeof(LiveController).Assembly);
                        services.AddRouting();
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseMiddleware<CookieOnlyBasicAuthenticationMiddleware>();
                        app.Use(async (context, next) =>
                        {
                            userWasDetected = context.Items.TryGetValue(AppInfo.CurrentUserMiddlewareKey,
                                out var user) && user is User;
                            await next(context);
                        });
                        app.UseEndpoints(endpoints => { endpoints.MapControllers(); });
                    });
            })
            .Build();

        await host.StartAsync();

        var requestBuilder = host.GetTestServer().CreateRequest(path);
        requestBuilder.AddHeader(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={sessionId}:1");

        // The live pages only render directly when requested by a CDN pull (no CDN is configured here either way)
        requestBuilder.AddHeader("X-Pull", "test");

        var response = await requestBuilder.GetAsync();

        return (response, userWasDetected);
    }
}
