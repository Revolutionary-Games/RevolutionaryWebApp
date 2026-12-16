namespace RevolutionaryWebApp.Server.Jobs.Pages;

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Shared;
using Utilities;

public class ClearWikiCDNCacheJob(IConfiguration configuration, IHttpClientFactory clientFactory,
    ILogger<ClearWikiCDNCacheJob> logger)
{
    public static void ArticleChanged(IBackgroundJobClient jobs, string? before, string? after, bool directoryChanged,
        bool withdrawn = false)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);

        AddArticlePaths(before, paths);
        AddArticlePaths(after, paths);

        // Old revisions are cached for a long time as their content doesn't change. They need clearing when they
        // should no longer be available at the old address or when the shown title or category changes.
        if (before != null && (before != after || directoryChanged))
            paths.Add(RevisionsPath(before));

        if (directoryChanged)
        {
            paths.UnionWith(["tree", "tree/", "Page_Tree", "Page_Tree/", "Category:*"]);
        }

        if (paths.Count == 0)
            return;

        string[] targets = [.. paths];
        jobs.Enqueue<ClearWikiCDNCacheJob>(job => job.Execute(targets, CancellationToken.None));

        // A request that began before the edit may still be completing at the CDN during its first purge.
        if (withdrawn)
        {
            jobs.Schedule<ClearWikiCDNCacheJob>(job => job.Execute(targets, CancellationToken.None),
                TimeSpan.FromSeconds(15));
        }
    }

    public static void LayoutChanged(IBackgroundJobClient jobs)
    {
        jobs.Schedule<ClearWikiCDNCacheJob>(job => job.Execute(new[] { string.Empty, "*" }, CancellationToken.None),
            TimeSpan.FromSeconds(15));
    }

    public async Task Execute(string[] paths, CancellationToken cancellationToken)
    {
        var baseUrl = configuration.GetWikiCDNBaseUrl();
        if (baseUrl == null)
            return;

        var apiKey = configuration["CDN:BunnyCDN:APIKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            logger.LogWarning("Wiki CDN is configured without a Bunny API key. Skipping wiki cache purge");
            return;
        }

        using var client = clientFactory.CreateClient("bunny");

        foreach (var path in paths)
        {
            var url = new Uri(baseUrl, "./" + path).AbsoluteUri;
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "purge" + QueryString.Create("url", url) + QueryString.Create("exactPath", "true"));
            request.Headers.Add("AccessKey", apiKey);

            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            logger.LogInformation("Cleared wiki CDN cache at {Url}", url);
        }
    }

    private static string RevisionsPath(string slug)
    {
        return "history/" + Uri.EscapeDataString(slug) + "/*";
    }

    private static void AddArticlePaths(string? slug, HashSet<string> paths)
    {
        if (slug == null)
            return;

        var escaped = Uri.EscapeDataString(slug);
        paths.Add(escaped);
        paths.Add(escaped + "/");

        // The revision list changes with every edit
        paths.Add("history/" + escaped);
        paths.Add("history/" + escaped + "/");

        if (slug is AppInfo.IndexPermalinkName or AppInfo.WikiMainPagePermalink)
            paths.Add(string.Empty);
    }
}
