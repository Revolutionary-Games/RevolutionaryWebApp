namespace RevolutionaryWebApp.Shared.Utilities;

using System;
using System.Linq;
using System.Text;

/// <summary>
///   Pure text transformations for Markdown formatting toolbars. These operate on the text and the current
///   selection (start and end are equal when there is just a caret) and return the new text and selection.
/// </summary>
public static class MarkdownTextEditing
{
    public static MarkdownEditResult Apply(MarkdownFormat format, string text, int selectionStart, int selectionEnd)
    {
        var (start, end) = NormalizeSelection(text, selectionStart, selectionEnd);

        return format switch
        {
            MarkdownFormat.Bold => Wrap(text, start, end, "**", "**", "bold text"),
            MarkdownFormat.Italic => Wrap(text, start, end, "*", "*", "italic text"),
            MarkdownFormat.Strikethrough => Wrap(text, start, end, "~~", "~~", "struck text"),
            MarkdownFormat.Code => text.AsSpan(start, end - start).Contains('\n') ?
                InsertBlock(text, start, end, "```\n" + text[start..end] + "\n```") :
                Wrap(text, start, end, "`", "`", "code"),
            MarkdownFormat.Link => InsertLink(text, start, end),
            MarkdownFormat.Heading => PrefixLines(text, start, end, _ => "### "),
            MarkdownFormat.Quote => PrefixLines(text, start, end, _ => "> "),
            MarkdownFormat.BulletList => PrefixLines(text, start, end, _ => "- "),
            MarkdownFormat.NumberedList => PrefixLines(text, start, end, index => $"{index + 1}. "),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
    }

    /// <summary>
    ///   Wraps the selection with a prefix and a suffix. Without a selection inserts a placeholder and selects it.
    /// </summary>
    public static MarkdownEditResult Wrap(string text, int start, int end, string prefix, string suffix,
        string placeholder)
    {
        (start, end) = NormalizeSelection(text, start, end);

        var selected = text[start..end];

        // Toggle off if already wrapped
        if (selected.Length >= prefix.Length + suffix.Length && selected.StartsWith(prefix, StringComparison.Ordinal)
            && selected.EndsWith(suffix, StringComparison.Ordinal))
        {
            var inner = selected[prefix.Length..^suffix.Length];
            return new MarkdownEditResult(text[..start] + inner + text[end..], start, start + inner.Length);
        }

        if (selected.Length == 0)
            selected = placeholder;

        var newText = text[..start] + prefix + selected + suffix + text[end..];
        return new MarkdownEditResult(newText, start + prefix.Length, start + prefix.Length + selected.Length);
    }

    /// <summary>
    ///   Adds a prefix to the start of each line in the selection (or the caret's line)
    /// </summary>
    /// <param name="text">Text to edit</param>
    /// <param name="start">Selection start</param>
    /// <param name="end">Selection end</param>
    /// <param name="prefix">Gets the prefix for a line by its index within the selection</param>
    public static MarkdownEditResult PrefixLines(string text, int start, int end, Func<int, string> prefix)
    {
        (start, end) = NormalizeSelection(text, start, end);

        var lineStart = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;

        // A selection ending right after a newline doesn't include the next line
        var lastPosition = end > start && text[end - 1] == '\n' ? end - 1 : end;
        var lineEnd = text.IndexOf('\n', lastPosition);
        if (lineEnd < 0)
            lineEnd = text.Length;

        var lines = text[lineStart..lineEnd].Split('\n');
        var builder = new StringBuilder();

        for (int i = 0; i < lines.Length; ++i)
        {
            if (i > 0)
                builder.Append('\n');

            builder.Append(prefix(i));
            builder.Append(lines[i]);
        }

        var replaced = builder.ToString();
        var newText = text[..lineStart] + replaced + text[lineEnd..];

        if (start == end)
        {
            // Keep the caret on the same text position
            var caret = start + prefix(0).Length;
            return new MarkdownEditResult(newText, caret, caret);
        }

        return new MarkdownEditResult(newText, lineStart, lineStart + replaced.Length);
    }

    /// <summary>
    ///   Inserts a block element on its own paragraph replacing the selection. The caret is placed after it.
    /// </summary>
    public static MarkdownEditResult InsertBlock(string text, int start, int end, string block)
    {
        (start, end) = NormalizeSelection(text, start, end);

        var before = text[..start];
        var after = text[end..];

        var prefix = before.Length == 0 || before.EndsWith("\n\n", StringComparison.Ordinal) ? string.Empty :
            before.EndsWith('\n') ? "\n" : "\n\n";
        var suffix = after.Length == 0 ? "\n" : after.StartsWith("\n\n", StringComparison.Ordinal) ? string.Empty :
            after.StartsWith('\n') ? "\n" : "\n\n";

        var inserted = prefix + block + suffix;
        var caret = start + inserted.Length;
        return new MarkdownEditResult(before + inserted + after, caret, caret);
    }

    /// <summary>
    ///   Creates a Markdown image for an uploaded media file
    /// </summary>
    public static string ImageMarkdown(string altText, string mediaDestination)
    {
        var alt = new string(altText.Where(c => c is not ('[' or ']' or '\n' or '\r')).ToArray()).Trim();
        return $"![{alt}]({mediaDestination})";
    }

    private static MarkdownEditResult InsertLink(string text, int start, int end)
    {
        const string urlPlaceholder = "https://";

        var selected = text[start..end];

        // A selected URL becomes the link target
        if (selected.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            selected.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var withLabel = $"[link text]({selected})";
            return new MarkdownEditResult(text[..start] + withLabel + text[end..], start + 1, start + 10);
        }

        if (selected.Length == 0)
            selected = "link text";

        var link = $"[{selected}]({urlPlaceholder})";
        var urlStart = start + selected.Length + 3;
        return new MarkdownEditResult(text[..start] + link + text[end..], urlStart, urlStart + urlPlaceholder.Length);
    }

    private static (int Start, int End) NormalizeSelection(string text, int start, int end)
    {
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, 0, text.Length);
        return start <= end ? (start, end) : (end, start);
    }
}
