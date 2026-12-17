namespace RevolutionaryWebApp.Client.Services;

using System;

/// <summary>
///   Links to other parts of the site that can be configured on the server (received through the site config)
/// </summary>
public class SiteLinks
{
    public event EventHandler? OnLinksChanged;

    /// <summary>
    ///   URL of the suggestions site. Defaults to the path on this site, which the server redirects to the
    ///   suggestions domain if one is configured.
    /// </summary>
    public string SuggestionsUrl { get; private set; } = "/suggestions";

    public void OnReceiveSuggestionsUrl(string? suggestionsUrl)
    {
        if (string.IsNullOrWhiteSpace(suggestionsUrl) || suggestionsUrl == SuggestionsUrl)
            return;

        SuggestionsUrl = suggestionsUrl;
        OnLinksChanged?.Invoke(this, EventArgs.Empty);
    }
}
