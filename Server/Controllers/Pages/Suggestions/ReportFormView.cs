namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

/// <summary>
///   Data for the content report form
/// </summary>
/// <param name="SuggestionsBase">Base URL of the suggestions site</param>
/// <param name="Csrf">CSRF token</param>
/// <param name="Target">"suggestion" or "comment"</param>
/// <param name="TargetId">ID of the reported item</param>
/// <param name="SuggestionId">Suggestion to show after reporting</param>
public sealed record ReportFormView(string SuggestionsBase, string Csrf, string Target, long TargetId,
    long SuggestionId);
