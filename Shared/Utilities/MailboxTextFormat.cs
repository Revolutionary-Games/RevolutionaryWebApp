namespace RevolutionaryWebApp.Shared.Utilities;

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
    ///   Maximum nesting of quotes that is kept when converting between plain text and HTML. Deeper quotes are
    ///   flattened so that hostile input can't cause excessive processing or overflow the stack.
    /// </summary>
    public const int MaxQuoteDepth = 32;

    /// <summary>
    ///   Converts plain text to HTML with each line as its own block. Lines quoted with "&gt;" are converted to
    ///   (nested) blockquotes. Nesting deeper than <see cref="MaxQuoteDepth"/> is kept as "&gt;" characters in the
    ///   text.
    /// </summary>
    public static string TextToHtml(string text)
    {
        var builder = new StringBuilder();
        var openQuotes = 0;

        // This is done in a single pass without recursion so that a line with a huge number of quote markers
        // (for example in a malicious email that is replied to) can't overflow the stack
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var depth = 0;
            var start = 0;
            while (depth < MaxQuoteDepth && start < line.Length && line[start] == '>')
            {
                ++start;
                ++depth;

                if (start < line.Length && line[start] == ' ')
                    ++start;
            }

            for (; openQuotes > depth; --openQuotes)
                builder.Append("</blockquote>");

            for (; openQuotes < depth; ++openQuotes)
                builder.Append("<blockquote type=\"cite\" style=\"").Append(QuoteStyle).Append("\">");

            builder.Append("<div>");
            builder.Append(start < line.Length ? WebUtility.HtmlEncode(line[start..]) : "<br>");
            builder.Append("</div>");
        }

        for (; openQuotes > 0; --openQuotes)
            builder.Append("</blockquote>");

        return builder.ToString();
    }
}
