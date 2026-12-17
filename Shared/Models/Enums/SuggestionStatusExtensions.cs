namespace RevolutionaryWebApp.Shared.Models.Enums;

using System;

public static class SuggestionStatusExtensions
{
    public static string GetDisplayName(this SuggestionStatus status)
    {
        return status switch
        {
            SuggestionStatus.Open => "Open",
            SuggestionStatus.Planned => "Planned",
            SuggestionStatus.Started => "Started",
            SuggestionStatus.Completed => "Completed",
            SuggestionStatus.Declined => "Declined",
            SuggestionStatus.Duplicate => "Duplicate",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };
    }

    /// <summary>
    ///   Name used in URLs and CSS classes
    /// </summary>
    public static string GetSlug(this SuggestionStatus status)
    {
        return status switch
        {
            SuggestionStatus.Open => "open",
            SuggestionStatus.Planned => "planned",
            SuggestionStatus.Started => "started",
            SuggestionStatus.Completed => "completed",
            SuggestionStatus.Declined => "declined",
            SuggestionStatus.Duplicate => "duplicate",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };
    }

    public static SuggestionStatus? FromSlug(string? slug)
    {
        foreach (var status in Enum.GetValues<SuggestionStatus>())
        {
            if (string.Equals(status.GetSlug(), slug, StringComparison.OrdinalIgnoreCase))
                return status;
        }

        return null;
    }

    /// <summary>
    ///   True for statuses where the suggestion is considered closed, i.e. no longer actively considered. These are
    ///   hidden from the default list views.
    /// </summary>
    public static bool IsClosed(this SuggestionStatus status)
    {
        return status is SuggestionStatus.Completed or SuggestionStatus.Declined or SuggestionStatus.Duplicate;
    }
}
