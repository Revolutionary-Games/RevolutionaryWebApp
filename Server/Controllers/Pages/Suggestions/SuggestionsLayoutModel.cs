namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System;

/// <summary>
///   Base model for all pages of the suggestions site (data needed by the layout)
/// </summary>
public abstract class SuggestionsLayoutModel
{
    public string Title { get; set; } = string.Empty;

    /// <summary>
    ///   Base URL of the suggestions site (ends with a slash). All links are built from this.
    /// </summary>
    public string SuggestionsBase { get; set; } = "/suggestions/";

    /// <summary>
    ///   Base URL of the main site (ends with a slash)
    /// </summary>
    public string MainSiteBase { get; set; } = "/";

    /// <summary>
    ///   Base for static assets (CDN or the main site, doesn't end with a slash)
    /// </summary>
    public string AssetBase { get; set; } = string.Empty;

    /// <summary>
    ///   Rendered (and sanitized) sidebar HTML
    /// </summary>
    public string SidebarHtml { get; set; } = string.Empty;

    public string SignInUrl { get; set; } = string.Empty;

    public SuggestionViewer? Viewer { get; set; }

    public SuggestionsSection Section { get; set; }

    public string? Description { get; set; }
    public string? CanonicalUrl { get; set; }
    public bool NoIndex { get; set; }

    public string? SearchTerm { get; set; }

    /// <summary>
    ///   Feedback message shown at the top of the page (for example after a form post)
    /// </summary>
    public string? StatusMessage { get; set; }

    public bool StatusIsError { get; set; }

    public DateTime RenderedAt { get; set; } = DateTime.UtcNow;

    public string ProfileUrl(string userName)
    {
        return MainSiteBase + "profiles/" + Uri.EscapeDataString(userName);
    }
}
