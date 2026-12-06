namespace RevolutionaryWebApp.Shared.Utilities;

using System.Collections.Generic;
using System.Net;
using System.Text;

/// <summary>
///   Conversions between plain text and HTML email bodies that are needed both when writing an email in the
///   client and when the server prepares a reply quote
/// </summary>
public static class MailboxTextFormat
{
    /// <summary>
    ///   Inline style for quotes, as many email clients ignore styles that are not inline
    /// </summary>
    public const string QuoteStyle = "margin:0 0 0 0.8ex;border-left:2px solid #ccc;padding-left:1ex";

    /// <summary>
    ///   Converts plain text to HTML with each line as its own block. Lines quoted with "&gt;" are converted to
    ///   (nested) blockquotes.
    /// </summary>
    public static string TextToHtml(string text)
    {
        var builder = new StringBuilder();
        AppendLines(builder, text.ReplaceLineEndings("\n").Split('\n'));
        return builder.ToString();
    }

    private static void AppendLines(StringBuilder builder, IReadOnlyList<string> lines)
    {
        var index = 0;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (!line.StartsWith('>'))
            {
                builder.Append("<div>");
                builder.Append(line.Length > 0 ? WebUtility.HtmlEncode(line) : "<br>");
                builder.Append("</div>");
                ++index;
                continue;
            }

            var quoted = new List<string>();
            while (index < lines.Count && lines[index].StartsWith('>'))
            {
                var content = lines[index][1..];
                quoted.Add(content.StartsWith(' ') ? content[1..] : content);
                ++index;
            }

            builder.Append("<blockquote type=\"cite\" style=\"").Append(QuoteStyle).Append("\">");
            AppendLines(builder, quoted);
            builder.Append("</blockquote>");
        }
    }
}
