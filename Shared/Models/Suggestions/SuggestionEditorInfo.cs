namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.Collections.Generic;

/// <summary>
///   Info needed by the full suggestion editor
/// </summary>
public class SuggestionEditorInfo
{
    /// <summary>
    ///   Base URL of the suggestions site (ends with a slash) to return to after saving
    /// </summary>
    public string SuggestionsBaseUrl { get; set; } = string.Empty;

    /// <summary>
    ///   Tags the current user can select
    /// </summary>
    public List<SuggestionTagDTO> Tags { get; set; } = new();

    public string? DescriptionHint { get; set; }

    /// <summary>
    ///   ID of the media folder where images should be uploaded
    /// </summary>
    public long ImageFolderId { get; set; }

    public bool CanParticipate { get; set; }
}
