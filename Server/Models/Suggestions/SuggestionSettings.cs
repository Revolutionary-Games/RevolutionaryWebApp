namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System.ComponentModel.DataAnnotations;
using Interfaces;
using Shared;
using Shared.Models.Suggestions;
using Utilities;

/// <summary>
///   Admin-configurable settings for the suggestions site. Only a single row (with ID
///   <see cref="SingletonId"/>) is used.
/// </summary>
public class SuggestionSettings : UpdateableModel, IDTOCreator<SuggestionSettingsDTO>
{
    public const long SingletonId = 1;

    /// <summary>
    ///   Markdown text shown in the left sidebar of all suggestion pages (welcome text and rules)
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionSettingsTextLength)]
    [UpdateFromClientRequest]
    public string SidebarMarkdown { get; set; } = string.Empty;

    /// <summary>
    ///   Markdown text shown at the top of the roadmap page
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionSettingsTextLength)]
    [UpdateFromClientRequest]
    public string RoadmapIntroMarkdown { get; set; } = string.Empty;

    /// <summary>
    ///   Placeholder / hint text for the new suggestion description field
    /// </summary>
    [MaxLength(1000)]
    [UpdateFromClientRequest]
    public string NewSuggestionHint { get; set; } = string.Empty;

    public SuggestionSettingsDTO GetDTO()
    {
        return new SuggestionSettingsDTO
        {
            SidebarMarkdown = SidebarMarkdown,
            RoadmapIntroMarkdown = RoadmapIntroMarkdown,
            NewSuggestionHint = NewSuggestionHint,
        };
    }
}
