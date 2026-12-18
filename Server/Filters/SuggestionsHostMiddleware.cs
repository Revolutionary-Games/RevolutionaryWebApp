namespace RevolutionaryWebApp.Server.Filters;

using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Utilities;

/// <summary>
///   When a separate suggestions domain is configured, this serves the suggestions site at the root of that
///   domain (by rewriting the request path to the <c>/suggestions</c> routes) and redirects the
///   <c>/suggestions</c> path on the main site to the suggestions domain
/// </summary>
public partial class SuggestionsHostMiddleware
{
    /// <summary>
    ///   Set in <see cref="HttpContext.Items"/> when the request came to the suggestions domain
    /// </summary>
    public const string SuggestionsHostItemKey = "SuggestionsHost";

    private const string SuggestionsPrefix = "/suggestions";

    private readonly RequestDelegate next;
    private readonly string? domain;
    private readonly Uri suggestionsBase;
    private readonly Uri mainBase;

    public SuggestionsHostMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        this.next = next;
        domain = configuration.GetSuggestionsDomain();
        suggestionsBase = configuration.GetSuggestionsBaseUrl();
        mainBase = configuration.GetBaseUrl();
    }

    /// <summary>
    ///   True for paths on the suggestions domain that belong to the suggestions site
    /// </summary>
    public static bool IsSuggestionsPath(string path)
    {
        return SuggestionsPath().IsMatch(path);
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (domain == null)
            return next(context);

        var request = context.Request;
        var path = request.Path.Value ?? "/";

        if (string.Equals(request.Host.Value, domain, StringComparison.OrdinalIgnoreCase))
            return HandleSuggestionsHost(context, path);

        // The suggestions path on any other host is redirected to the suggestions domain
        if (TryRedirectPrefixedPath(context))
            return Task.CompletedTask;

        return next(context);
    }

    [GeneratedRegex(@"^/(\d+(/.*)?|new(/similar)?|roadmap|report|robots\.txt|auth/.*|comments/.*)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SuggestionsPath();

    [GeneratedRegex(@"^/posts/(\d+)(/[^/]*)?/?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OldFiderPostPath();

    /// <summary>
    ///   Permanently redirects <c>/suggestions/...</c> paths to the same page on the suggestions domain
    /// </summary>
    /// <returns>True if redirected</returns>
    private bool TryRedirectPrefixedPath(HttpContext context)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments(SuggestionsPrefix, StringComparison.OrdinalIgnoreCase,
                out var remaining))
        {
            return false;
        }

        context.Response.Redirect(
            suggestionsBase + (remaining.Value ?? string.Empty).TrimStart('/') + request.QueryString, true);
        return true;
    }

    private Task HandleSuggestionsHost(HttpContext context, string path)
    {
        var request = context.Request;

        // Paths with the prefix (for example from old links) redirect to the canonical prefix-less URL
        if (TryRedirectPrefixedPath(context))
            return Task.CompletedTask;

        // Links from the old Fider site
        var oldPost = OldFiderPostPath().Match(path);
        if (oldPost.Success)
        {
            var slug = oldPost.Groups[2].Success ? oldPost.Groups[2].Value : string.Empty;
            context.Response.Redirect(suggestionsBase + oldPost.Groups[1].Value + slug, true);
            return Task.CompletedTask;
        }

        if (!IsSuggestionsPath(path))
        {
            // Anything else belongs to the main site (for example user profile links in mentions). Only the
            // suggestions site is served on this domain. The path is appended as a string (instead of resolved as
            // a relative Uri) so that a path that looks like an absolute URL can't redirect to another site.
            context.Response.Redirect(mainBase + path.TrimStart('/') + request.QueryString);
            return Task.CompletedTask;
        }

        context.Items[SuggestionsHostItemKey] = true;
        request.Path = SuggestionsPrefix + (path == "/" ? string.Empty : path);
        return next(context);
    }
}
