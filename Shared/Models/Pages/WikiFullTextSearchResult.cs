namespace RevolutionaryWebApp.Shared.Models.Pages;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

public class WikiFullTextSearchResult
{
    [Required]
    public List<VersionedPageInfo> Pages { get; set; } = new();

    /// <summary>
    ///   True when more pages matched than could be returned
    /// </summary>
    public bool MoreResults { get; set; }
}
