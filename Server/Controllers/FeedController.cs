namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using AngleSharp.Io;
using Authorization;
using Ganss.Xss;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Net.Http.Headers;
using Models;
using Services;
using Shared.Models.Enums;
using Utilities;

[APIKeyScope(APIKeyScope.Feeds)]
[ApiController]
[Route("api/v1/[controller]")]
public class FeedController : Controller
{
    private const string PlainTextType = "text/plain; charset=utf-8";

    private const string FeedContentPolicy =
        "sandbox; default-src 'none'; img-src https: http: data:; style-src 'unsafe-inline'; base-uri 'none'";

    private static readonly HtmlSanitizer FeedSanitizer = CreateSanitizer();

    private readonly IConfiguration configuration;
    private readonly ApplicationDbContext database;
    private readonly CustomMemoryCache cache;

    public FeedController(IConfiguration configuration, ApplicationDbContext database, CustomMemoryCache cache)
    {
        this.configuration = configuration;
        this.database = database;
        this.cache = cache;
    }

    // Redirect some common things feed's readers might attempt to access
    [HttpGet]
    [OutputCache(Duration = 500)]
    public IActionResult Get()
    {
        return Redirect(configuration.GetBaseUrl().ToString());
    }

    [HttpGet("favicon.png")]
    [HttpGet("favicon.ico")]
    [OutputCache(Duration = 500)]
    public IActionResult GetFavicon()
    {
        return Redirect(new Uri(configuration.GetBaseUrl(), "/favicon.png").ToString());
    }

    [HttpGet("{name}")]
    public async Task<ActionResult<string>> GetFeed([Required] string name, bool textOnly = false)
    {
        if (name.Length > 200)
            return BadRequest("Too long name in request");

        if (textOnly)
            HttpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";

        HttpContext.Response.Headers.ContentSecurityPolicy = FeedContentPolicy;
        var headers = HttpContext.Response.GetTypedHeaders();

        var cacheKey = $"feed/v2/{textOnly}/{name}";

        // As we have dynamic expire times, we can't use the normal response caching here
        if (cache.Cache.TryGetValue(cacheKey, out object? rawCacheEntry) && rawCacheEntry is CacheEntry cacheEntry)
        {
            headers.CacheControl = new CacheControlHeaderValue
            {
                MaxAge = cacheEntry.ClientCacheTime,
                Public = true,
            };

            if (!cacheEntry.Success || cacheEntry.Content == null)
                return NotFound("No such feed");

            headers.Date = cacheEntry.ContentTime;

            return Content(cacheEntry.Content, cacheEntry.ContentType?.ToString() ?? PlainTextType);
        }

        TimeSpan? cacheTime = null;
        string? content = null;

        // First try to find a feed
        var feed = await database.Feeds.AsNoTracking().FirstOrDefaultAsync(f =>
            !f.Deleted && (f.Name == name ||
                (f.HtmlFeedVersionSuffix != null && f.Name + f.HtmlFeedVersionSuffix == name)));

        if (feed != null)
        {
            if (name == feed.Name)
            {
                content = feed.LatestContent;
            }
            else if (!string.IsNullOrEmpty(feed.HtmlFeedVersionSuffix))
            {
                // Html content wanted
                content = feed.HtmlLatestContent;
                headers.ContentType = MediaTypeHeaderValue.Parse(MimeTypeNames.Html);
            }

            if (content != null)
            {
                cacheTime = feed.CacheTime ?? feed.PollInterval;

                if (feed.ContentUpdatedAt != null)
                    headers.Date = feed.ContentUpdatedAt.Value;
            }
        }
        else
        {
            // Try to find a combined feed
            var combined = await database.CombinedFeeds.AsNoTracking().FirstOrDefaultAsync(c => c.Name == name);

            if (combined != null)
            {
                content = combined.LatestContent;

                if (content != null)
                {
                    cacheTime = combined.CacheTime;
                    headers.ContentType = MediaTypeHeaderValue.Parse(MimeTypeNames.Html);

                    if (combined.ContentUpdatedAt != null)
                        headers.Date = combined.ContentUpdatedAt.Value;
                }
            }
        }

        if (textOnly)
        {
            headers.ContentType = MediaTypeHeaderValue.Parse(PlainTextType);
        }
        else if (content != null && headers.ContentType?.MediaType == MimeTypeNames.Html)
        {
            content = FeedSanitizer.SanitizeDocument(content);
        }

        // Default cache when we don't find anything
        cacheTime ??= TimeSpan.FromSeconds(60);

        headers.CacheControl = new CacheControlHeaderValue
        {
            MaxAge = cacheTime,
            Public = true,
        };

        var cacheEntryOptions = new MemoryCacheEntryOptions()
            .SetAbsoluteExpiration(cacheTime.Value).SetSize((content?.Length ?? 0) + cacheKey.Length);

        cache.Cache.Set(cacheKey,
            new CacheEntry(content, headers.ContentType, headers.Date, cacheTime.Value, content != null),
            cacheEntryOptions);

        if (content == null)
        {
            return NotFound("No such feed");
        }

        return Content(content, headers.ContentType?.ToString() ?? PlainTextType);
    }

    /// <summary>
    ///   Creates the sanitizer for HTML feeds. This is more permissive than the default as feed templates and the
    ///   content from feeds (for example GitHub and Discourse) rely on classes and some structural tags for their
    ///   styling. Scripts and event handlers are still removed, and the response has a sandboxing CSP.
    /// </summary>
    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer
        {
            AllowDataAttributes = true,
        };

        sanitizer.AllowedTags.UnionWith(["html", "head", "body", "title", "style"]);

        // Structural tags used by Discourse oneboxes and GitHub feed items
        sanitizer.AllowedTags.UnionWith([
            "article", "aside", "header", "footer", "section", "nav", "main", "figure", "figcaption", "time",
            "relative-time", "svg", "path",
        ]);

        sanitizer.AllowedAttributes.UnionWith([
            "class", "id", "dir", "rel", "role", "datetime", "tense", "aria-label", "aria-hidden", "viewbox",
            "version", "d", "fill", "fill-rule", "clip-rule",
        ]);

        // Discourse uses this for image placeholders
        sanitizer.AllowedCssProperties.Add("--aspect-ratio");

        return sanitizer;
    }

    private class CacheEntry
    {
        public readonly string? Content;
        public readonly MediaTypeHeaderValue? ContentType;
        public readonly DateTimeOffset? ContentTime;
        public readonly TimeSpan ClientCacheTime;
        public readonly bool Success;

        public CacheEntry(string? content, MediaTypeHeaderValue? contentType, DateTimeOffset? contentTime,
            TimeSpan clientCacheTime, bool success)
        {
            Content = content;
            ContentType = contentType;
            ContentTime = contentTime;
            ClientCacheTime = clientCacheTime;
            Success = success;
        }
    }
}
