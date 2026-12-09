namespace RevolutionaryWebApp.Shared.Models;

using Pages;

/// <summary>
///   How many times a CMS page has been viewed during a time period
/// </summary>
public class PageViewStatDTO
{
    public long PageId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Permalink { get; set; }

    public PageType Type { get; set; }

    public long Views { get; set; }

    public long Visitors { get; set; }
}
