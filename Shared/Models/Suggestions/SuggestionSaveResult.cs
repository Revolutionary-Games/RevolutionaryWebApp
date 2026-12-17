namespace RevolutionaryWebApp.Shared.Models.Suggestions;

/// <summary>
///   Result of saving a suggestion or a comment through the API
/// </summary>
public class SuggestionSaveResult
{
    public long Id { get; set; }

    /// <summary>
    ///   URL of the page to show the saved content on
    /// </summary>
    public string Url { get; set; } = string.Empty;
}
