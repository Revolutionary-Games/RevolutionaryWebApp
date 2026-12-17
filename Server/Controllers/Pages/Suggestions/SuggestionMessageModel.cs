namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

/// <summary>
///   Simple page with a message (for example not found or an error)
/// </summary>
public sealed class SuggestionMessageModel : SuggestionsLayoutModel
{
    public required string Heading { get; init; }
    public required string Message { get; init; }
}
