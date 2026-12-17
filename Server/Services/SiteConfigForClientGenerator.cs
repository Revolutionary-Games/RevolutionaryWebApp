namespace RevolutionaryWebApp.Server.Services;

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shared.Models;
using Utilities;

public class SiteConfigForClientGenerator
{
    private readonly string mediaBaseUrl;
    private readonly string suggestionsUrl;

    private string? cached;

    public SiteConfigForClientGenerator(IConfiguration configuration)
    {
        mediaBaseUrl = configuration["MediaStorage:Download:URL"] ?? string.Empty;

        if (string.IsNullOrEmpty(mediaBaseUrl))
            mediaBaseUrl = "/";

        // When not on a separate domain, a relative link works regardless of which host the site is accessed with
        suggestionsUrl = configuration.GetSuggestionsDomain() != null ?
            configuration.GetSuggestionsBaseUrl().ToString() :
            "/suggestions";
    }

    public SiteConfigData Generate()
    {
        return new SiteConfigData(mediaBaseUrl, suggestionsUrl);
    }

    public string GenerateString()
    {
        cached ??= JsonSerializer.Serialize(Generate());

        return cached;
    }
}
