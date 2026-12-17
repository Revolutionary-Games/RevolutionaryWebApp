namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using Shared.Models;

/// <summary>
///   Data for the content report form
/// </summary>
/// <param name="SuggestionsBase">Base URL of the suggestions site</param>
/// <param name="Csrf">CSRF token</param>
/// <param name="Target">Type of the reported item</param>
/// <param name="TargetId">ID of the reported item</param>
/// <param name="SuggestionId">Suggestion to show after reporting</param>
public sealed record ReportFormView(string SuggestionsBase, string Csrf, UserReportTarget Target, long TargetId,
    long SuggestionId);
