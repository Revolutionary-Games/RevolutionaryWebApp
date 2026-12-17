namespace RevolutionaryWebApp.Server.Services.FiderImport;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
///   Text conversions for the Fider import
/// </summary>
public static partial class FiderImportText
{
    /// <summary>
    ///   Builds the notice placed at the start of imported content whose author couldn't be matched to a user
    /// </summary>
    public static string ImportedAuthorNotice(string originalName)
    {
        var name = string.IsNullOrWhiteSpace(originalName) ? "an unknown user" : $"**{EscapeMarkdown(originalName)}**";
        return $"*Originally posted by {name} on the old suggestions site (imported).*";
    }

    /// <summary>
    ///   Prefixes content with the imported author notice
    /// </summary>
    public static string WithImportedAuthorNotice(string originalName, string content)
    {
        var notice = ImportedAuthorNotice(originalName);
        return string.IsNullOrWhiteSpace(content) ? notice : $"{notice}\n\n{content}";
    }

    /// <summary>
    ///   Escapes characters that have a special meaning in Markdown inline formatting
    /// </summary>
    public static string EscapeMarkdown(string text)
    {
        var builder = new StringBuilder(text.Length + 8);

        foreach (var character in text.Trim())
        {
            if (character is '\\' or '*' or '_' or '[' or ']' or '`' or '<' or '>' or '#' or '~' or '|' or '!')
                builder.Append('\\');

            // Newlines in names would break the formatting
            builder.Append(character is '\n' or '\r' ? ' ' : character);
        }

        return builder.ToString();
    }

    /// <summary>
    ///   Finds the blob keys of images referenced inline with Fider's <c>fider-image:KEY</c> syntax
    /// </summary>
    public static IEnumerable<string> FindInlineImages(string content)
    {
        return InlineImage().Matches(content).Select(m => m.Groups[1].Value);
    }

    /// <summary>
    ///   Replaces inline Fider image references and appends images of attachments that weren't referenced inline
    /// </summary>
    /// <param name="content">Original Markdown content</param>
    /// <param name="attachmentKeys">Attachment blob keys of this content</param>
    /// <param name="mediaLinks">Converted media link for each blob key (missing keys are dropped)</param>
    /// <returns>Converted content</returns>
    public static string ConvertImages(string content, IEnumerable<string> attachmentKeys,
        IReadOnlyDictionary<string, string> mediaLinks)
    {
        var inline = new HashSet<string>(StringComparer.Ordinal);

        var result = InlineImage().Replace(content, match =>
        {
            var key = match.Groups[1].Value;
            inline.Add(key);
            return mediaLinks.TryGetValue(key, out var link) ? link : match.Value;
        });

        var extra = attachmentKeys.Distinct().Where(key => !inline.Contains(key) && mediaLinks.ContainsKey(key))
            .Select(key => $"![image]({mediaLinks[key]})").ToList();

        if (extra.Count < 1)
            return result;

        return (string.IsNullOrWhiteSpace(result) ? string.Empty : result.TrimEnd() + "\n\n") +
            string.Join("\n\n", extra);
    }

    [GeneratedRegex("fider-image:([A-Za-z0-9_./-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineImage();
}
