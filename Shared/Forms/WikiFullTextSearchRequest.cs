namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;

/// <summary>
///   Searches the titles and latest contents of all wiki pages for a text
/// </summary>
public class WikiFullTextSearchRequest
{
    [Required]
    [StringLength(200, MinimumLength = 2)]
    public string SearchText { get; set; } = string.Empty;
}
