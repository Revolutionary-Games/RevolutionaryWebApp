namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.ComponentModel.DataAnnotations;
using DevCenterCommunication.Models;

public class SuggestionTagDTO : IIdentifiable
{
    public long Id { get; set; }

    [Required]
    [StringLength(AppInfo.MaxSuggestionTagNameLength, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    ///   URL slug of the tag. Generated from the name when empty.
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionTagNameLength)]
    public string Slug { get; set; } = string.Empty;

    /// <summary>
    ///   6-digit hex colour without the leading '#'
    /// </summary>
    [Required]
    [RegularExpression("^[0-9A-Fa-f]{6}$", ErrorMessage = "Colour must be a 6 digit hex colour")]
    public string Color { get; set; } = "808080";

    public int SortOrder { get; set; }
    public bool UserSelectable { get; set; } = true;

    /// <summary>
    ///   Private tags are only visible to developers
    /// </summary>
    public bool IsPrivate { get; set; }

    /// <summary>
    ///   Number of suggestions with this tag (only filled in the admin listing)
    /// </summary>
    public int UsageCount { get; set; }
}
