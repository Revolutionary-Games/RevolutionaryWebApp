namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Enums;

/// <summary>
///   Developer request to change the status, official response, duplicate state and tags of a suggestion
/// </summary>
public class SuggestionManageRequest
{
    public SuggestionStatus Status { get; set; }

    [MaxLength(AppInfo.MaxSuggestionResponseLength)]
    public string? ResponseMarkdown { get; set; }

    /// <summary>
    ///   Required when <see cref="Status"/> is <see cref="SuggestionStatus.Duplicate"/>
    /// </summary>
    public long? DuplicateOfId { get; set; }

    /// <summary>
    ///   When true, only developers can add new comments
    /// </summary>
    public bool CommentsLocked { get; set; }

    [MaxLength(AppInfo.MaxSuggestionTagsPerSuggestion)]
    public List<long> TagIds { get; set; } = new();
}
