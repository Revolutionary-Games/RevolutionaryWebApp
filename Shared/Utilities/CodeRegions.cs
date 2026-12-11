namespace RevolutionaryWebApp.Shared.Utilities;

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

/// <summary>
///   Finds code sections in Markdown source or rendered HTML so that custom tags (bbcode) inside code examples are
///   left as-is
/// </summary>
public static partial class CodeRegions
{
    /// <summary>
    ///   Finds code in Markdown source: fenced code blocks, inline code spans (backticks) and raw HTML
    ///   <c>&lt;code&gt;</c> and <c>&lt;pre&gt;</c> elements. Indented code blocks are not detected as they can't be
    ///   reliably told apart from indented list content without fully parsing the Markdown.
    /// </summary>
    /// <returns>Non-overlapping regions sorted by their start</returns>
    public static List<CodeRegion> FindInMarkdown(string markdown)
    {
        var fenced = FindFencedBlocks(markdown);
        var regions = new List<CodeRegion>();
        int nextFenced = 0;

        for (int i = 0; i < markdown.Length; ++i)
        {
            if (nextFenced < fenced.Count && i >= fenced[nextFenced].Start)
            {
                regions.Add(fenced[nextFenced]);
                i = fenced[nextFenced].End - 1;
                ++nextFenced;
                continue;
            }

            var character = markdown[i];

            if (character == '\\')
            {
                // Escaped character (for example an escaped backtick)
                ++i;
                continue;
            }

            if (character == '`')
            {
                int run = RunLength(markdown, i, '`');
                var limit = nextFenced < fenced.Count ? fenced[nextFenced].Start : markdown.Length;
                int end = FindClosingBackticks(markdown, i + run, run, limit);

                if (end > 0)
                {
                    regions.Add(new CodeRegion(i, end, false));
                    i = end - 1;
                }
                else
                {
                    // Not a code span, the backticks are literal
                    i += run - 1;
                }

                continue;
            }

            if (character == '<')
            {
                var element = MarkdownHtmlCodeElement().Match(markdown, i);
                if (element.Success)
                {
                    regions.Add(new CodeRegion(i, i + element.Length, true));
                    i += element.Length - 1;
                }
            }
        }

        return regions;
    }

    /// <summary>
    ///   Finds <c>&lt;code&gt;</c> and <c>&lt;pre&gt;</c> elements in rendered HTML
    /// </summary>
    public static List<CodeRegion> FindInHtml(string html)
    {
        var regions = new List<CodeRegion>();

        foreach (Match match in HtmlCodeElement().Matches(html))
            regions.Add(new CodeRegion(match.Index, match.Index + match.Length, true));

        return regions;
    }

    /// <summary>
    ///   Checks if a position is inside any of the regions
    /// </summary>
    public static bool Contains(IReadOnlyList<CodeRegion> regions, int index)
    {
        return Overlaps(regions, index, 1);
    }

    /// <summary>
    ///   Checks if a range of text overlaps any of the regions
    /// </summary>
    /// <param name="regions">Sorted regions from this class</param>
    /// <param name="start">Start of the range</param>
    /// <param name="length">Length of the range</param>
    public static bool Overlaps(IReadOnlyList<CodeRegion> regions, int start, int length)
    {
        int low = 0;
        int high = regions.Count - 1;
        int end = start + length;

        // Find the last region starting before the end of the range
        int candidate = -1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            if (regions[middle].Start < end)
            {
                candidate = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return candidate >= 0 && regions[candidate].End > start;
    }

    private static List<CodeRegion> FindFencedBlocks(string markdown)
    {
        var blocks = new List<CodeRegion>();
        int position = 0;

        while (position < markdown.Length)
        {
            int lineEnd = LineEnd(markdown, position);
            var fence = FenceStart().Match(markdown[position..lineEnd]);

            if (!fence.Success)
            {
                position = lineEnd + 1;
                continue;
            }

            var fenceCharacter = fence.Groups["fence"].Value[0];
            int fenceLength = fence.Groups["fence"].Length;
            int end = markdown.Length;

            for (int scan = lineEnd + 1; scan < markdown.Length;)
            {
                int scanEnd = LineEnd(markdown, scan);
                var closing = FenceEnd().Match(markdown[scan..scanEnd]);

                if (closing.Success && closing.Groups["fence"].Value[0] == fenceCharacter &&
                    closing.Groups["fence"].Length >= fenceLength)
                {
                    end = scanEnd;
                    break;
                }

                scan = scanEnd + 1;
            }

            blocks.Add(new CodeRegion(position, end, false));
            position = end + 1;
        }

        return blocks;
    }

    private static int LineEnd(string text, int start)
    {
        var end = text.IndexOf('\n', start);
        return end < 0 ? text.Length : end;
    }

    private static int RunLength(string text, int start, char character)
    {
        int length = 0;
        while (start + length < text.Length && text[start + length] == character)
            ++length;

        return length;
    }

    /// <summary>
    ///   Finds the end of an inline code span (a backtick run of the same length). Code spans can't continue over
    ///   a blank line (paragraph end).
    /// </summary>
    /// <returns>Index after the closing backticks or -1</returns>
    private static int FindClosingBackticks(string text, int start, int length, int limit)
    {
        var paragraphEnd = text.IndexOf("\n\n", start, StringComparison.Ordinal);
        if (paragraphEnd >= 0 && paragraphEnd < limit)
            limit = paragraphEnd;

        for (int i = start; i < limit; ++i)
        {
            if (text[i] != '`')
                continue;

            int run = RunLength(text, i, '`');
            if (run == length && i + run <= limit)
                return i + run;

            i += run - 1;
        }

        return -1;
    }

    [GeneratedRegex("^ {0,3}(?<fence>`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex FenceStart();

    [GeneratedRegex(@"^ {0,3}(?<fence>`{3,}|~{3,})[ \t]*\r?$")]
    private static partial Regex FenceEnd();

    [GeneratedRegex(@"\G(?:<code\b[^>]*>.*?</code\s*>|<pre\b[^>]*>.*?</pre\s*>)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex MarkdownHtmlCodeElement();

    [GeneratedRegex(@"<pre\b[^>]*>.*?</pre\s*>|<code\b[^>]*>.*?</code\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlCodeElement();
}
