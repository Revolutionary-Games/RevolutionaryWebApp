namespace RevolutionaryWebApp.Server.Tests.Filters.Tests;

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Server.Controllers.Pages;
using Server.Filters;
using Xunit;

public class SuggestionsHostMiddlewareTests
{
    [Theory]
    [InlineData("/", "/suggestions")]
    [InlineData("/123/some-slug", "/suggestions/123/some-slug")]
    [InlineData("/new", "/suggestions/new")]
    [InlineData("/new/similar", "/suggestions/new/similar")]
    [InlineData("/roadmap", "/suggestions/roadmap")]
    [InlineData("/comments/5/react", "/suggestions/comments/5/react")]
    [InlineData("/auth/callback", "/suggestions/auth/callback")]
    [InlineData("/report", "/suggestions/report")]
    public async Task SuggestionsDomainPathsAreRewritten(string path, string expected)
    {
        var (context, nextCalled) = await Run("suggestions.example.com", path);

        Assert.True(nextCalled());
        Assert.Equal(expected, context.Request.Path.Value);
        Assert.True(context.Items.ContainsKey(SuggestionsHostMiddleware.SuggestionsHostItemKey));
    }

    [Theory]
    [InlineData("/posts/881/rooting-into-chunks", "https://suggestions.example.com/881/rooting-into-chunks", 301)]
    [InlineData("/posts/881", "https://suggestions.example.com/881", 301)]
    [InlineData("/suggestions/12/x", "https://suggestions.example.com/12/x", 301)]
    [InlineData("/profiles/someone", "https://www.example.com/profiles/someone", 302)]
    [InlineData("/api/v1/something", "https://www.example.com/api/v1/something", 302)]

    // Paths that look like absolute URLs must stay on the main site
    [InlineData("/https://evil.example.org", "https://www.example.com/https://evil.example.org", 302)]
    [InlineData("//evil.example.org/x", "https://www.example.com/evil.example.org/x", 302)]
    [InlineData("/http:/evil.example.org/x", "https://www.example.com/http:/evil.example.org/x", 302)]
    public async Task SuggestionsDomainRedirects(string path, string location, int status)
    {
        var (context, nextCalled) = await Run("suggestions.example.com", path);

        Assert.False(nextCalled());
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(location, context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task MainSiteSuggestionsPathRedirectsToDomain()
    {
        var (context, nextCalled) = await Run("www.example.com", "/suggestions/5/slug", "?view=recent");

        Assert.False(nextCalled());
        Assert.Equal(301, context.Response.StatusCode);
        Assert.Equal("https://suggestions.example.com/5/slug?view=recent",
            context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task OtherMainSitePathsAreUntouched()
    {
        var (context, nextCalled) = await Run("www.example.com", "/suggestions-auth/handoff");

        Assert.True(nextCalled());
        Assert.Equal("/suggestions-auth/handoff", context.Request.Path.Value);
    }

    [Fact]
    public async Task NothingHappensWithoutDomain()
    {
        var (context, nextCalled) = await Run("www.example.com", "/suggestions/5", domain: null);

        Assert.True(nextCalled());
        Assert.Equal("/suggestions/5", context.Request.Path.Value);
    }

    [Fact]
    public void AllSuggestionRoutesAreServedOnSuggestionsDomain()
    {
        var templates = typeof(SuggestionsController).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()).Select(a => a.Template ?? string.Empty)
            .ToList();

        Assert.NotEmpty(templates);

        foreach (var template in templates)
        {
            // Fill in route parameters with example values
            var path = "/" + Regex.Replace(template, @"\{[^}]+\}", "1");
            Assert.True(SuggestionsHostMiddleware.IsSuggestionsPath(path), $"Route not allowed: {path}");
        }
    }

    private static async Task<(HttpContext Context, System.Func<bool> NextCalled)> Run(string host, string path,
        string query = "", string? domain = "suggestions.example.com")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BaseUrl"] = "https://www.example.com/",
            ["Suggestions:Domain"] = domain,
        }).Build();

        bool called = false;
        var middleware = new SuggestionsHostMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        }, configuration);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(string.IsNullOrEmpty(query) ? null : query);

        await middleware.InvokeAsync(context);
        return (context, () => called);
    }
}
