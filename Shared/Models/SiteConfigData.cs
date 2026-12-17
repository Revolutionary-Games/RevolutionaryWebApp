namespace RevolutionaryWebApp.Shared.Models;

public class SiteConfigData(string mediaBaseUrl, string suggestionsUrl)
{
    public string MediaBaseUrl { get; set; } = mediaBaseUrl;

    /// <summary>
    ///   URL of the suggestions site. Relative when the suggestions are served as part of this site.
    /// </summary>
    public string SuggestionsUrl { get; set; } = suggestionsUrl;
}
