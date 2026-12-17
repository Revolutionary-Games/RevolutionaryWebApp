namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

/// <summary>
///   Text of a suggestion for editing, also used as the create and edit request
/// </summary>
public class SuggestionTextDTO
{
    public long Id { get; set; }

    [Required]
    [StringLength(AppInfo.MaxSuggestionTitleLength, MinimumLength = AppInfo.MinSuggestionTitleLength)]
    public string Title { get; set; } = string.Empty;

    [StringLength(AppInfo.MaxSuggestionTextLength)]
    public string RawMarkdown { get; set; } = string.Empty;

    /// <summary>
    ///   Only used when creating
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionTagsPerSuggestion)]
    public List<long> TagIds { get; set; } = new();
}
