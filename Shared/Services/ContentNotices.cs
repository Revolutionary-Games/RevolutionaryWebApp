namespace RevolutionaryWebApp.Shared.Services;

using System;
using System.Collections.Generic;
using System.Net;
using Models.Pages;

/// <summary>
///   Fixed notice boxes (warnings about the content) that can be inserted into pages with the
///   <c>[notice=type]</c> bbcode, and that are shown for page-level wiki notices
/// </summary>
public static class ContentNotices
{
    public const string Outdated = "outdated";
    public const string NotYetImplemented = "notYetImplemented";
    public const string ReferencesNeeded = "referencesNeeded";
    public const string OldWiki = "oldWiki";

    private static readonly Dictionary<string, (string Title, string Text)> Notices =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [Outdated] = ("Outdated", "This page or section contains outdated information. This often happens " +
                "when plans are changed after something has been written."),
            [NotYetImplemented] = ("Not yet implemented", "The content of this page or section has not yet been " +
                "fully implemented into the game and is likely to change."),
            [ReferencesNeeded] = ("References needed", "This page or section contains information that needs a " +
                "reference or source, and thus cannot be verified as accurate. Please provide a reference where " +
                "possible."),
            [OldWiki] = ("Not fully copied", "This page or section has not been fully copied from the old wiki."),
        };

    public static IEnumerable<string> Types => Notices.Keys;

    public static bool IsKnown(string type)
    {
        return Notices.ContainsKey(type);
    }

    /// <summary>
    ///   Gets the notice box type to show for a page-level wiki notice
    /// </summary>
    public static string? ForPageNotice(ThriveopediaNotice notice)
    {
        return notice switch
        {
            ThriveopediaNotice.Outdated => Outdated,
            ThriveopediaNotice.YetToBeImplemented => NotYetImplemented,
            _ => null,
        };
    }

    /// <summary>
    ///   Renders a notice box
    /// </summary>
    /// <param name="type">Notice type</param>
    /// <param name="extraHtml">
    ///   Optional extra content (already sanitized HTML) shown after the fixed text, for example a link
    /// </param>
    /// <returns>The HTML or null if the type is unknown</returns>
    public static string? Render(string type, string? extraHtml = null)
    {
        if (!Notices.TryGetValue(type, out var notice))
            return null;

        var extra = string.IsNullOrWhiteSpace(extraHtml) ? string.Empty : " " + extraHtml.Trim();

        return $"<div class=\"content-notice content-notice-{type.ToLowerInvariant()}\" role=\"note\">" +
            $"<strong>{WebUtility.HtmlEncode(notice.Title)}:</strong> {WebUtility.HtmlEncode(notice.Text)}{extra}" +
            "</div>";
    }
}
