namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Text.RegularExpressions;
using FiderImport;
using Markdig;

/// <summary>
///   Creates short plain text excerpts of suggestion and comment Markdown (for list views and notifications)
/// </summary>
public static partial class SuggestionExcerpts
{
    public const int DefaultLength = 300;

    /// <summary>
    ///   Creates a plain text excerpt
    /// </summary>
    /// <param name="markdown">The text to create an excerpt of</param>
    /// <param name="importedAuthorName">
    ///   Original author of imported content, used to remove the import notice from the start of the text
    /// </param>
    /// <param name="maxLength">Maximum length of the excerpt (before the added ellipsis)</param>
    public static string Create(string markdown, string? importedAuthorName = null, int maxLength = DefaultLength)
    {
        var text = markdown;

        // Imported content starts with a notice, which is not useful in the excerpt
        if (importedAuthorName != null)
        {
            var notice = FiderImportText.ImportedAuthorNotice(importedAuthorName);
            if (text.StartsWith(notice, StringComparison.Ordinal))
                text = text[notice.Length..];
        }

        // Media links would show up as weird text
        text = MediaImage().Replace(text, string.Empty);

        var plain = WhiteSpace().Replace(Markdown.ToPlainText(text), " ").Trim();
        return plain.Length > maxLength ? plain[..maxLength].TrimEnd() + "…" : plain;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"!\[[^\]]*\]\(media:[^)]*\)")]
    private static partial Regex MediaImage();
}
