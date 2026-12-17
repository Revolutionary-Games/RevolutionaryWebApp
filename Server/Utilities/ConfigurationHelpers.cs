namespace RevolutionaryWebApp.Server.Utilities;

using System;
using Microsoft.Extensions.Configuration;

public static class ConfigurationHelpers
{
    /// <summary>
    ///   Gets the configured base URL, which must end with a trailing slash.
    /// </summary>
    /// <remarks>
    ///   <para>
    ///     Startup validates the trailing slash requirement through <see cref="Services.RedirectVerifier"/>.
    ///     This method does not add a trailing slash or validate that requirement itself.
    ///   </para>
    /// </remarks>
    /// <param name="configuration">The configuration to read from</param>
    /// <returns>The configured base URL with a trailing slash when startup validation has succeeded</returns>
    public static Uri GetBaseUrl(this IConfiguration configuration)
    {
        return new Uri(configuration["BaseUrl"] ?? throw new InvalidOperationException("Base url is missing"));
    }

    /// <summary>
    ///   CDN base of the live website view. This should have a trailing slash when converted to a string.
    /// </summary>
    /// <param name="configuration">Config to read from</param>
    /// <returns>Configured CDN or null if not configured</returns>
    public static Uri? GetLiveWWWBaseUrl(this IConfiguration configuration)
    {
        var live = configuration["CDN:LiveUrl"];

        if (string.IsNullOrWhiteSpace(live))
            return null;

        return new Uri(live);
    }

    public static Uri? GetWikiCDNBaseUrl(this IConfiguration configuration)
    {
        var value = configuration["CDN:WikiUrl"];
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || !uri.AbsolutePath.EndsWith('/') ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
        {
            throw new InvalidOperationException("CDN:WikiUrl must be an HTTP(S) base URL ending in a slash");
        }

        return uri;
    }

    /// <summary>
    ///   Gets the separate domain (host name, optionally with a port) the suggestions site is served on
    /// </summary>
    /// <returns>The domain or null if suggestions are served under the main site's <c>suggestions/</c> path</returns>
    public static string? GetSuggestionsDomain(this IConfiguration configuration)
    {
        var value = configuration["Suggestions:Domain"];
        if (string.IsNullOrWhiteSpace(value))
            return null;

        value = value.Trim();

        if (Uri.CheckHostName(value.Split(':')[0]) == UriHostNameType.Unknown || value.Contains('/'))
            throw new InvalidOperationException("Suggestions:Domain must be a plain host name (without scheme)");

        return value.ToLowerInvariant();
    }

    /// <summary>
    ///   Gets the base URL of the suggestions site (ends with a slash). This is either the root of the configured
    ///   suggestions domain (using the same scheme as the main site) or the <c>suggestions/</c> path on the main
    ///   site.
    /// </summary>
    public static Uri GetSuggestionsBaseUrl(this IConfiguration configuration)
    {
        var baseUrl = configuration.GetBaseUrl();
        var domain = configuration.GetSuggestionsDomain();

        if (domain == null)
            return new Uri(baseUrl, "suggestions/");

        return new Uri($"{baseUrl.Scheme}://{domain}/");
    }

    public static string GetCDNPrefixWWW(this IConfiguration configuration)
    {
        var value = configuration["CDN:ContentBase"];

        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        if (value.EndsWith('/'))
            throw new Exception("Content CDN base shouldn't end with a slash");

        return value;
    }

    /// <summary>
    ///   Gets the base URL that has all the WWW site assets underneath it. If CDN is configured returns what
    ///   <see cref="GetCDNPrefixWWW"/> returns.
    /// </summary>
    /// <returns>Base URL for WWW assets</returns>
    public static Uri GetWWWAssetBaseUrl(this IConfiguration configuration)
    {
        var cdn = GetCDNPrefixWWW(configuration);

        if (!string.IsNullOrEmpty(cdn))
            return new Uri(cdn);

        // When not using a CDN assets are relative to the main base URL
        return GetBaseUrl(configuration);
    }

    /// <summary>
    ///   Returns a base url relative full url. TODO: if relative part is full url it should take precedence
    /// </summary>
    /// <param name="configuration">The configuration to read from</param>
    /// <param name="key">The configuration key to read the relative part from</param>
    /// <returns>The full url</returns>
    public static Uri BaseUrlRelative(this IConfiguration configuration, string key)
    {
        return new Uri(configuration.GetBaseUrl(), configuration[key]);
    }
}
