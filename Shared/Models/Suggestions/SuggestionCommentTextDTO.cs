namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.ComponentModel.DataAnnotations;

/// <summary>
///   Comment text for editing, also used as the create and edit request
/// </summary>
public class SuggestionCommentTextDTO
{
    public long Id { get; set; }
    public long SuggestionId { get; set; }

    [Required]
    [StringLength(AppInfo.MaxSuggestionCommentLength, MinimumLength = 1)]
    public string RawMarkdown { get; set; } = string.Empty;
}
