namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.ComponentModel.DataAnnotations;

public class SuggestionSettingsDTO
{
    /// <summary>
    ///   Markdown shown in the sidebar of all suggestion pages (welcome text and rules)
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionSettingsTextLength)]
    public string SidebarMarkdown { get; set; } = string.Empty;

    /// <summary>
    ///   Markdown shown at the top of the roadmap page
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionSettingsTextLength)]
    public string RoadmapIntroMarkdown { get; set; } = string.Empty;

    /// <summary>
    ///   Placeholder text for the description of new suggestions
    /// </summary>
    [MaxLength(1000)]
    public string NewSuggestionHint { get; set; } = string.Empty;
}
