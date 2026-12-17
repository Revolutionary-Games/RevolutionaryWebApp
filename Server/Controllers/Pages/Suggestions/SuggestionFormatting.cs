namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using System;
using System.Globalization;

/// <summary>
///   Formatting helpers for the suggestion views
/// </summary>
public static class SuggestionFormatting
{
    /// <summary>
    ///   Formats a time relative to <paramref name="now"/> (for example "3 days ago")
    /// </summary>
    public static string RelativeTime(DateTime time, DateTime now)
    {
        var difference = now - time;

        if (difference < TimeSpan.FromMinutes(1))
            return "just now";

        if (difference < TimeSpan.FromHours(1))
            return Plural((int)difference.TotalMinutes, "minute") + " ago";

        if (difference < TimeSpan.FromDays(1))
            return Plural((int)difference.TotalHours, "hour") + " ago";

        if (difference < TimeSpan.FromDays(30))
            return Plural((int)difference.TotalDays, "day") + " ago";

        if (difference < TimeSpan.FromDays(365))
            return Plural((int)(difference.TotalDays / 30), "month") + " ago";

        return Plural((int)(difference.TotalDays / 365), "year") + " ago";
    }

    public static string IsoTime(DateTime time)
    {
        return time.ToString("O", CultureInfo.InvariantCulture);
    }

    public static string FullTime(DateTime time)
    {
        return time.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    }

    public static string Plural(int count, string word)
    {
        return count == 1 ?
            $"1 {word}" :
            string.Create(CultureInfo.InvariantCulture, $"{count} {word}s");
    }
}
