namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig.Helpers;
using Shared;
using Shared.Models.Pages;
using Shared.Services;
using Shared.Utilities;

/// <summary>
///   Converts MediaWiki wikitext (as used on the old Thrive developer wiki) into the Markdown flavour used by the new
///   wiki. Only the subset of MediaWiki features the old wiki used is supported, everything else is reported as a
///   warning in <see cref="MediaWikiConversionResult.Warnings"/>.
/// </summary>
public sealed partial class WikitextConverter
{
    /// <summary>
    ///   Markers for already converted Markdown that must not be processed again. These are from the Unicode private
    ///   use area, so they don't appear in normal text.
    /// </summary>
    private const char PlaceholderStart = '\uE000';

    private const char PlaceholderEnd = '\uE001';

    private const int MaxRestoreDepth = 20;
    private const int GalleryImageWidth = 200;
    private const int InfoBoxIconSize = 100;
    private const int InfoBoxImageWidth = 300;

    private const int MaxCollapseTitleLength = 140;

    /// <summary>
    ///   HTML tags that are kept as-is (the wiki HTML sanitizer handles what is actually allowed)
    /// </summary>
    private static readonly HashSet<string> PassThroughTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "s", "strike", "del", "sub", "sup", "u", "ins", "small", "big", "strong", "b", "i", "em", "span", "tt",
        "abbr", "mark", "q", "cite", "kbd", "var", "samp", "hr",
    };

    /// <summary>
    ///   HTML tags whose tags are removed but content is kept
    /// </summary>
    private static readonly HashSet<string> StrippedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "div", "font", "p", "poem",
    };

    private static readonly (string Field, string Parameter)[] OrganelleFields =
    [
        ("Base Cost (MP)", "cost"), ("Requires Nucleus", "requiresNucleus"), ("Processes", "processes"),
        ("Enzymes", "enzymes"), ("Density", "density"), ("Size (Hexes)", "size"),
        ("Osmoregulation Cost", "osmoregulationCost"), ("Storage", "storage"), ("Unique", "unique"),
        ("Upgrades", "upgrades"), ("Internal Name", "internalName"),
    ];

    // The old template took these, but they are either shown differently or not at all.
    // The old template never displayed "mass" so it is intentionally dropped.
    private static readonly HashSet<string> OrganelleExtraParameters = new(StringComparer.Ordinal)
    {
        "organelle", "icon", "image", "image_caption", "mass",
    };

    private static readonly (string Field, string Parameter)[] StageFields =
    [
        ("Gameplay Type", "gameplayType"), ("Previous Stage", "previousStage"), ("Next Stage", "nextStage"),
        ("Editors", "editors"), ("Internal Name", "internalName"),
    ];

    private readonly MediaWikiConversionContext context;
    private readonly string pageTitle;
    private readonly List<string> placeholders = [];
    private readonly HashSet<int> blockPlaceholders = [];
    private readonly List<Footnote> footnotes = [];
    private readonly Dictionary<string, Footnote> namedFootnotes = new(StringComparer.Ordinal);
    private readonly MediaWikiConversionResult result = new();

    private WikitextConverter(MediaWikiConversionContext context, string pageTitle)
    {
        this.context = context;
        this.pageTitle = pageTitle;
    }

    public static MediaWikiConversionResult Convert(string wikitext, string pageTitle,
        MediaWikiConversionContext context)
    {
        var converter = new WikitextConverter(context, pageTitle);
        converter.result.Markdown = converter.Run(wikitext);
        return converter.result;
    }

    /// <summary>
    ///   Detects a MediaWiki redirect page and returns the target
    /// </summary>
    public static string? GetRedirectTarget(string wikitext)
    {
        var match = RedirectPattern().Match(wikitext);
        return match.Success ? match.Groups["target"].Value.Trim() : null;
    }

    /// <summary>
    ///   Generates the heading id the new wiki uses for a section (see <see cref="HeadingAnchorHtmlFilter"/>) from a
    ///   MediaWiki link fragment
    /// </summary>
    public static string SectionId(string fragment)
    {
        var text = fragment.Replace('_', ' ').Trim();

        try
        {
            text = Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            // Keep the fragment as-is
        }

        var slug = LinkHelper.UrilizeAsGfm(text.Normalize());
        return string.IsNullOrEmpty(slug) ? "section" : $"section-{slug}";
    }

    /// <summary>
    ///   Escapes text so that Markdown (and the extensions enabled for the wiki) shows it literally
    /// </summary>
    public static string EscapeText(string text)
    {
        var builder = new StringBuilder(text.Length + 8);

        for (int i = 0; i < text.Length; ++i)
        {
            var character = text[i];

            switch (character)
            {
                case '\\' or '`' or '*' or '[' or ']' or '|' or '$' or '~' or '^' or '<':
                    builder.Append('\\').Append(character);
                    break;
                case '_':
                {
                    // Underscores inside words don't trigger emphasis, so only escape them at word boundaries to keep
                    // things like internal_names readable
                    bool wordBefore = i > 0 && char.IsLetterOrDigit(text[i - 1]);
                    bool wordAfter = i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]);

                    if (!wordBefore || !wordAfter)
                        builder.Append('\\');

                    builder.Append(character);
                    break;
                }

                case '+' or '=':
                {
                    // ++inserted++ and ==marked== emphasis extras
                    if (i + 1 < text.Length && text[i + 1] == character)
                        builder.Append('\\');

                    builder.Append(character);
                    break;
                }

                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString();
    }

    private static string NormalizeTemplateName(string name)
    {
        name = name.Trim().Replace('_', ' ');

        if (name.StartsWith("Template:", StringComparison.OrdinalIgnoreCase))
            name = name["Template:".Length..].Trim();

        name = RepeatedSpaces().Replace(name, " ");

        if (name.Length > 0 && char.IsLower(name[0]))
            name = char.ToUpperInvariant(name[0]) + name[1..];

        return name;
    }

    /// <summary>
    ///   Finds the end of a balanced <c>[[ ]]</c> or <c>{{ }}</c> construct starting at <paramref name="start"/>
    /// </summary>
    /// <returns>Index after the closing characters or -1 if unbalanced</returns>
    private static int FindMatching(string text, int start, char open, char close)
    {
        int depth = 0;
        int i = start;

        while (i < text.Length - 1)
        {
            if (text[i] == open && text[i + 1] == open)
            {
                ++depth;
                i += 2;
                continue;
            }

            if (text[i] == close && text[i + 1] == close)
            {
                --depth;
                i += 2;

                if (depth == 0)
                    return i;

                continue;
            }

            ++i;
        }

        return -1;
    }

    /// <summary>
    ///   Splits text on a separator, ignoring separators inside links and templates
    /// </summary>
    private static List<string> SplitTopLevel(string text, string separator, int maxParts = int.MaxValue)
    {
        var parts = new List<string>();
        int linkDepth = 0;
        int templateDepth = 0;
        int partStart = 0;

        for (int i = 0; i < text.Length; ++i)
        {
            if (i + 1 < text.Length)
            {
                var pair = text.AsSpan(i, 2);

                if (pair is "[[")
                {
                    ++linkDepth;
                    ++i;
                    continue;
                }

                if (pair is "]]" && linkDepth > 0)
                {
                    --linkDepth;
                    ++i;
                    continue;
                }

                if (pair is "{{")
                {
                    ++templateDepth;
                    ++i;
                    continue;
                }

                if (pair is "}}" && templateDepth > 0)
                {
                    --templateDepth;
                    ++i;
                    continue;
                }
            }

            if (linkDepth > 0 || templateDepth > 0 || parts.Count + 1 >= maxParts)
                continue;

            if (string.CompareOrdinal(text, i, separator, 0, separator.Length) == 0)
            {
                // A single pipe separator must not split a double pipe (table cell separator)
                if (separator == "|" && i + 1 < text.Length && text[i + 1] == '|')
                {
                    ++i;
                    continue;
                }

                parts.Add(text[partStart..i]);
                i += separator.Length - 1;
                partStart = i + 1;
            }
        }

        parts.Add(text[partStart..]);
        return parts;
    }

    private static Dictionary<string, string> ParseTemplateArguments(IEnumerable<string> parts)
    {
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        int position = 1;

        foreach (var part in parts)
        {
            var equals = part.IndexOf('=');
            var key = equals > 0 ? part[..equals] : null;

            if (key != null && !key.Contains("[[") && !key.Contains("{{") && !key.Contains(PlaceholderStart))
            {
                arguments[key.Trim()] = part[(equals + 1)..].Trim();
            }
            else
            {
                arguments[position.ToString(CultureInfo.InvariantCulture)] = part.Trim();
                ++position;
            }
        }

        return arguments;
    }

    private static string CodeBlock(string content, string? language)
    {
        content = content.Trim('\n');
        var fence = new string('`', Math.Max(3, LongestRun(content, '`') + 1));
        return $"{fence}{language}\n{content}\n{fence}";
    }

    private static string CodeSpan(string content)
    {
        content = content.Replace('\n', ' ');

        if (content.Length == 0)
            return string.Empty;

        var ticks = new string('`', LongestRun(content, '`') + 1);
        var padding = content.StartsWith('`') || content.EndsWith('`') ? " " : string.Empty;
        return ticks + padding + content + padding + ticks;
    }

    private static int LongestRun(string text, char character)
    {
        int longest = 0;
        int current = 0;

        foreach (var c in text)
        {
            current = c == character ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        return longest;
    }

    private static string StripNowiki(string text)
    {
        return NowikiTags().Replace(text, string.Empty);
    }

    private static string EscapeDestination(string destination)
    {
        return destination.Replace(" ", "%20").Replace("(", "\\(").Replace(")", "\\)").Replace("<", "%3C")
            .Replace(">", "%3E");
    }

    /// <summary>
    ///   Escapes the start of a converted line so that it doesn't accidentally turn into a Markdown block element
    /// </summary>
    private static string EscapeLineStart(string line)
    {
        if (line.Length == 0)
            return line;

        if (line[0] is '#' or '>' or '=' || line.StartsWith(":::", StringComparison.Ordinal) ||
            OnlyRuleCharacters().IsMatch(line) || ListMarkerLike().IsMatch(line))
        {
            return "\\" + line;
        }

        var ordered = OrderedListLike().Match(line);
        if (ordered.Success)
            return line.Insert(ordered.Groups["number"].Length, "\\");

        return line;
    }

    /// <summary>
    ///   Makes plain text out of wikitext for use as image alt text
    /// </summary>
    private static string AltText(string text)
    {
        text = Apostrophes().Replace(text, string.Empty);
        text = SimpleLink().Replace(text, m => m.Groups["label"].Success ?
            m.Groups["label"].Value :
            m.Groups["target"].Value);

        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character is '[' or ']' or '(' or ')' or '\n' or '\r' or PlaceholderStart or PlaceholderEnd)
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(character);
            }
        }

        return RepeatedSpaces().Replace(builder.ToString(), " ").Trim();
    }

    /// <summary>
    ///   Makes a plain text title for a collapsible section
    /// </summary>
    private static string CollapseTitle(string wikitext)
    {
        var text = AltText(ExternalLinkWithLabel().Replace(wikitext.Replace('\n', ' '), m =>
            m.Groups["label"].Success ? m.Groups["label"].Value : m.Groups["url"].Value));

        if (text.Length > MaxCollapseTitleLength)
            text = text[..MaxCollapseTitleLength].TrimEnd() + "…";

        return text.Length > 0 ? EscapeText(text) : "Show more";
    }

    private static (int Width, int Height) FitDimensions(int width, int height, int requestedWidth,
        int requestedHeight)
    {
        if (width <= 0 || height <= 0)
            return (Math.Max(requestedWidth, 0), Math.Max(requestedHeight, 0));

        double scale = 1;

        if (requestedWidth > 0)
            scale = Math.Min(scale, requestedWidth / (double)width);

        if (requestedHeight > 0)
            scale = Math.Min(scale, requestedHeight / (double)height);

        // Never go over the size the new wiki uses for showing images in pages
        scale = Math.Min(scale, AppInfo.MediaResolutionPage / (double)width);

        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static void TrimTrailingNewline(StringBuilder builder)
    {
        if (builder.Length > 0 && builder[^1] == '\n')
            builder.Length -= 1;
    }

    /// <summary>
    ///   Characters used internally by the conversion (placeholders and formatting markers)
    /// </summary>
    [GeneratedRegex("[\uE000-\uE00F]")]
    private static partial Regex ReservedCharacters();

    [GeneratedRegex(@"\A\s*#REDIRECT\s*:?\s*\[\[(?<target>[^\]|]+)(?:\|[^\]]*)?\]\]", RegexOptions.IgnoreCase)]
    private static partial Regex RedirectPattern();

    [GeneratedRegex("<!--.*?(?:-->|\\z)", RegexOptions.Singleline)]
    private static partial Regex HtmlComment();

    [GeneratedRegex("__[A-Z]+__")]
    private static partial Regex MagicWord();

    [GeneratedRegex("<includeonly>.*?</includeonly>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex IncludeOnly();

    [GeneratedRegex(@"</?(?:noinclude|onlyinclude)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex TransclusionTags();

    [GeneratedRegex("<metadesc>.*?</metadesc>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex MetaDescription();

    [GeneratedRegex(@"<pre(?:\s[^>]*)?>(?<content>.*?)</pre>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex PreTag();

    [GeneratedRegex(
        @"<(?:source|syntaxhighlight)(?:\s[^>]*?lang\s*=\s*[""']?(?<lang>[\w+#-]+)[""']?)?[^>]*>" +
        "(?<content>.*?)</(?:source|syntaxhighlight)>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex SourceTag();

    [GeneratedRegex(@"<code(?:\s[^>]*)?>(?<content>.*?)</code>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CodeTag();

    [GeneratedRegex(@"<br\s*/?>\n?", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    [GeneratedRegex("'{3,}")]
    private static partial Regex BoldApostrophes();

    [GeneratedRegex(@"<nowiki\s*>(?<content>.*?)</nowiki\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NowikiTag();

    [GeneratedRegex(@"</?nowiki\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex NowikiTags();

    [GeneratedRegex(@"\[\[[ \t]*category[ \t]*:(?<name>[^\]|\n]+)(?:\|(?<sort>[^\]\n]*))?\]\][ \t]*\n?",
        RegexOptions.IgnoreCase)]
    private static partial Regex CategoryLink();

    [GeneratedRegex(
        @"'''(?<label>[^'\[\]{}<>|\n\uE000\uE001]{1,120}?)'''[ \t]*\{\{\s*CompoundIcon\s*\|(?<args>[^{}]*)\}\}")]
    private static partial Regex BoldBeforeCompound();

    [GeneratedRegex(
        @"\{\{\s*CompoundIcon\s*\|(?<args>[^{}]*)\}\}[ \t]*'''(?<label>[^'\[\]{}<>|\n\uE000\uE001]{1,120}?)'''")]
    private static partial Regex BoldAfterCompound();

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,48}$")]
    private static partial Regex CompoundType();

    [GeneratedRegex(@"<references\s*/>|<references\s*>.*?</references\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ReferencesTag();

    [GeneratedRegex(@"<ref(?<attrs>\s[^>]*?)?\s*/>", RegexOptions.IgnoreCase)]
    private static partial Regex SelfClosingReference();

    [GeneratedRegex(@"<ref(?<attrs>\s[^>]*)?>(?<content>.*?)</ref\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceTag();

    [GeneratedRegex(@"name\s*=\s*(?:""(?<name>[^""]*)""|'(?<name>[^']*)'|(?<name>[^\s/>]+))",
        RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceName();

    [GeneratedRegex(@"<gallery(?:\s[^>]*)?>(?<content>.*?)</gallery>", RegexOptions.Singleline |
        RegexOptions.IgnoreCase)]
    private static partial Regex GalleryTag();

    [GeneratedRegex(@"<blockquote(?:\s[^>]*)?>(?<content>.*?)</blockquote>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex BlockQuoteTag();

    [GeneratedRegex(@"^\s*(?:File|Image)\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex FilePrefix();

    [GeneratedRegex(@"^(?<width>\d*)(?:x(?<height>\d+))?\s*px$", RegexOptions.IgnoreCase)]
    private static partial Regex ImageSize();

    [GeneratedRegex("^-{4,}(?<rest>.*)$")]
    private static partial Regex HorizontalRule();

    [GeneratedRegex(@"\G[a-z]+")]
    private static partial Regex LinkTrail();

    [GeneratedRegex(@"\G\[(?<url>(?:https?:|ftp:|mailto:|irc:|//)[^\s\]<>""\uE000\uE001]+)" +
        @"(?:[ \t]+(?<label>[^\]\n]*))?\]",
        RegexOptions.IgnoreCase)]
    private static partial Regex ExternalLink();

    [GeneratedRegex(@"\[(?<url>(?:https?:|ftp:|mailto:|//)[^\s\]]+)(?:\s+(?<label>[^\]\n]*))?\]",
        RegexOptions.IgnoreCase)]
    private static partial Regex ExternalLinkWithLabel();

    [GeneratedRegex(@"\G(?:https?|ftp)://[^\s<>\[\]""{}|\uE000\uE001]+")]
    private static partial Regex BareUrl();

    [GeneratedRegex(@"\G</?(?<name>[a-zA-Z][a-zA-Z0-9]*)(?:\s[^<>]*)?/?>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"^\s*(?:[a-zA-Z-]+\s*=\s*(?:""[^""]*""|'[^']*'|[^\s""'|]+)\s*)+$")]
    private static partial Regex CellAttributes();

    [GeneratedRegex(@"^[^:]*:|\s*\([^)]*\)\s*$")]
    private static partial Regex PipeTrick();

    [GeneratedRegex("'{2,}")]
    private static partial Regex Apostrophes();

    [GeneratedRegex(@"\[\[(?<target>[^\]|]*)(?:\|(?<label>[^\]]*))?\]\]")]
    private static partial Regex SimpleLink();

    [GeneratedRegex("\uE000(?<index>[0-9]+)\uE001")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex("^\uE000(?<index>[0-9]+)\uE001$")]
    private static partial Regex SinglePlaceholder();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessBlankLines();

    [GeneratedRegex(" {2,}")]
    private static partial Regex RepeatedSpaces();

    [GeneratedRegex(@"^[-=_*\s]+$")]
    private static partial Regex OnlyRuleCharacters();

    [GeneratedRegex(@"^[-+](?:\s|$)")]
    private static partial Regex ListMarkerLike();

    [GeneratedRegex(@"^(?<number>\d+)[.)](?:\s|$)")]
    private static partial Regex OrderedListLike();

    private string Run(string wikitext)
    {
        var text = ReservedCharacters().Replace(wikitext.Replace("\r\n", "\n").Replace('\r', '\n'), " ");

        text = ProtectLiteralBlocks(text);
        text = HtmlComment().Replace(text, string.Empty);
        text = MagicWord().Replace(text, string.Empty);
        text = IncludeOnly().Replace(text, string.Empty);
        text = TransclusionTags().Replace(text, string.Empty);

        // TODO: <metadesc> (custom page description shown in link embeds) has no equivalent in the new wiki
        text = MetaDescription().Replace(text, string.Empty);

        text = ExtractCategories(text);
        text = MergeCompoundLabels(text);
        text = ExpandTemplates(text, true);
        text = ExtractReferences(text);
        text = ConvertGalleries(text);
        text = ConvertImages(text);
        text = ConvertBlockQuotes(text);

        var markdown = ConvertBlocks(text);
        markdown = AppendFootnotes(markdown);
        markdown = Restore(markdown);

        return ExcessBlankLines().Replace(markdown, "\n\n").Trim();
    }

    private void Warn(string warning)
    {
        if (!result.Warnings.Contains(warning))
            result.Warnings.Add(warning);
    }

    private string AddInline(string markdown)
    {
        placeholders.Add(markdown);
        return $"{PlaceholderStart}{(placeholders.Count - 1).ToString(CultureInfo.InvariantCulture)}{PlaceholderEnd}";
    }

    private string AddBlock(string markdown)
    {
        var token = AddInline(markdown);
        blockPlaceholders.Add(placeholders.Count - 1);
        return $"\n{token}\n";
    }

    private bool IsBlockPlaceholder(string text)
    {
        var match = SinglePlaceholder().Match(text);
        return match.Success &&
            blockPlaceholders.Contains(int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture));
    }

    private string Restore(string markdown)
    {
        for (int i = 0; i < MaxRestoreDepth && markdown.Contains(PlaceholderStart); ++i)
        {
            markdown = PlaceholderPattern().Replace(markdown,
                m => placeholders[int.Parse(m.Groups["index"].Value, CultureInfo.InvariantCulture)]);
        }

        return markdown;
    }

    private string ProtectLiteralBlocks(string text)
    {
        // <pre> and source highlighting don't process any wikitext inside them
        text = PreTag().Replace(text,
            m => AddBlock(CodeBlock(WebUtility.HtmlDecode(StripNowiki(m.Groups["content"].Value)), null)));

        text = SourceTag().Replace(text, m => AddBlock(CodeBlock(StripNowiki(m.Groups["content"].Value),
            m.Groups["lang"].Success ? m.Groups["lang"].Value : null)));

        // MediaWiki would still process formatting inside <code>, but in practice it is used for literal text.
        // Markdown code can't have formatting, so bold markers are removed. Line breaks were used to make multiline
        // code, which becomes a code block.
        text = CodeTag().Replace(text, m =>
        {
            var content = LineBreakTag().Replace(StripNowiki(m.Groups["content"].Value), "\n");
            content = WebUtility.HtmlDecode(BoldApostrophes().Replace(content, string.Empty)).Replace(' ', ' ');

            return content.Trim('\n').Contains('\n') ?
                AddBlock(CodeBlock(content, null)) :
                AddInline(CodeSpan(content));
        });

        text = NowikiTag().Replace(text,
            m => AddInline(EscapeText(WebUtility.HtmlDecode(m.Groups["content"].Value))));

        return NowikiTags().Replace(text, string.Empty);
    }

    private string ExtractCategories(string text)
    {
        return CategoryLink().Replace(text, m =>
        {
            var key = MediaWikiTitle.ToDbKey(m.Groups["name"].Value);

            if (key.Length > 0 && !result.Categories.Contains(key))
                result.Categories.Add(key);

            if (m.Groups["sort"].Success && key.Length > 0)
                result.CategorySortKeys[key] = m.Groups["sort"].Value.Trim();

            return string.Empty;
        });
    }

    /// <summary>
    ///   The old wiki convention was to write the compound name in bold next to the icon, the new wiki has a single
    ///   tag that shows both
    /// </summary>
    private string MergeCompoundLabels(string text)
    {
        string Merge(Match match)
        {
            var arguments = ParseTemplateArguments(SplitTopLevel(match.Groups["args"].Value, "|"));

            if (!arguments.TryGetValue("internalName", out var type) || !CompoundType().IsMatch(type))
                return match.Value;

            return AddInline($"[thrive:compound type=\"{type}\"]{match.Groups["label"].Value.Trim()}" +
                "[/thrive:compound]");
        }

        text = BoldBeforeCompound().Replace(text, Merge);
        return BoldAfterCompound().Replace(text, Merge);
    }

    private string ExpandTemplates(string text, bool topLevel)
    {
        var output = new StringBuilder(text.Length);
        int i = 0;

        while (i < text.Length)
        {
            int start = text.IndexOf("{{", i, StringComparison.Ordinal);
            if (start < 0)
            {
                output.Append(text, i, text.Length - i);
                break;
            }

            output.Append(text, i, start - i);

            // Template parameters ({{{1}}}) only have meaning inside templates themselves
            if (start + 2 < text.Length && text[start + 2] == '{')
            {
                output.Append("{{{");
                i = start + 3;
                continue;
            }

            int end = FindMatching(text, start, '{', '}');
            if (end < 0)
            {
                output.Append("{{");
                i = start + 2;
                continue;
            }

            var inner = text.Substring(start + 2, end - start - 4);
            output.Append(HandleTemplate(inner, topLevel && IsAtPageStart(output)));
            i = end;
        }

        return output.ToString();
    }

    /// <summary>
    ///   True when there is no visible content before the current position (only whitespace and blocks like info
    ///   boxes)
    /// </summary>
    private bool IsAtPageStart(StringBuilder output)
    {
        var text = output.ToString();
        int i = 0;

        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                ++i;
                continue;
            }

            if (text[i] == PlaceholderStart)
            {
                int end = text.IndexOf(PlaceholderEnd, i);
                if (end < 0 || !IsBlockPlaceholder(text[i..(end + 1)]))
                    return false;

                i = end + 1;
                continue;
            }

            return false;
        }

        return true;
    }

    private string HandleTemplate(string inner, bool atPageStart)
    {
        var parts = SplitTopLevel(inner, "|");
        var name = NormalizeTemplateName(parts[0]);
        var arguments = ParseTemplateArguments(parts.Skip(1).Select(p => ExpandTemplates(p, false)));

        switch (name)
        {
            case "CompoundIcon":
            {
                if (arguments.TryGetValue("internalName", out var type) && CompoundType().IsMatch(type))
                    return AddInline($"[thrive:compound type=\"{type}\"][/thrive:compound]");

                Warn("CompoundIcon template without a valid internalName: {{" + inner + "}}");
                return string.Empty;
            }

            case "Icon":
            {
                if (arguments.TryGetValue("icon", out var icon) && CompoundType().IsMatch(icon))
                    return AddInline($"[thrive:icon]{icon}[/thrive:icon]");

                Warn("Icon template without a valid icon: {{" + inner + "}}");
                return string.Empty;
            }

            case "OrganelleInfoBox" or "InfoBox":
                return AddBlock(InfoBox(WikiInfoBox.Organelle, OrganelleFields, OrganelleExtraParameters, arguments,
                    true));
            case "OrganelleInfoBoxWithoutModel":
                return AddBlock(InfoBox(WikiInfoBox.Organelle, OrganelleFields, OrganelleExtraParameters, arguments,
                    false));
            case "StageInfoBox":
                return AddBlock(InfoBox(WikiInfoBox.Stage, StageFields, [], arguments, false));
            case "Outdated":
                return PageNotice(ThriveopediaNotice.Outdated, ContentNotices.Outdated, atPageStart);
            case "NotYetImplemented":
                return PageNotice(ThriveopediaNotice.YetToBeImplemented, ContentNotices.NotYetImplemented,
                    atPageStart);
            case "ThriveopediaRestrictTo":
                ParseStages(arguments.GetValueOrDefault("1") ?? string.Empty);
                return string.Empty;
            case "References Needed":
                return AddBlock($"[notice={ContentNotices.ReferencesNeeded}]");
            case "OldWiki":
            {
                var url = arguments.GetValueOrDefault("url") ?? arguments.GetValueOrDefault("1");
                return AddBlock(string.IsNullOrWhiteSpace(url) ?
                    $"[notice={ContentNotices.OldWiki}]" :
                    $"[notice={ContentNotices.OldWiki}]See the old wiki here: {ConvertInline(url)}[/notice]");
            }

            case "PrivateMeta" or "Reflist":
                // PrivateMeta only overrode the page description, which is not needed as private pages are not
                // visible
                return string.Empty;
            case "PAGENAME" or "FULLPAGENAME":
                return pageTitle;
            case "!":
                return "|";
            default:
                // TODO: any other template is not supported and is left as text for manual fixing
                Warn("Unsupported template left as text: {{" + parts[0].Trim() + "}}");
                return AddInline(EscapeText("{{" + inner + "}}"));
        }
    }

    /// <summary>
    ///   Notices at the start of the page are page-level notices (shown on the page and in the game), others are
    ///   about a section and are notice boxes in the page content
    /// </summary>
    private string PageNotice(ThriveopediaNotice notice, string noticeBoxType, bool atPageStart)
    {
        if (atPageStart)
        {
            result.Notice = notice;
            return string.Empty;
        }

        return AddBlock($"[notice={noticeBoxType}]");
    }

    private void ParseStages(string value)
    {
        foreach (var word in value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<ThriveopediaStages>(word, true, out var stage) &&
                stage != ThriveopediaStages.Unrestricted && Enum.IsDefined(stage))
            {
                result.Stages |= stage;
            }
            else
            {
                Warn("Unknown Thriveopedia stage: " + word);
            }
        }
    }

    private string InfoBox(WikiInfoBox box, (string Field, string Parameter)[] fields,
        HashSet<string> extraParameters, Dictionary<string, string> arguments, bool includeModelImage)
    {
        var builder = new StringBuilder();
        builder.Append(":::").Append(box.ContainerClass).Append('\n');

        // TODO: the new info box has no separate name / title row, the old template showed the organelle name next
        // to the icon. The page title is the same in practice.
        if (arguments.TryGetValue("icon", out var icon) && icon.Length > 0)
        {
            var image = ImageMarkdown(MediaWikiTitle.Parse(icon).DbKey, InfoBoxIconSize, InfoBoxIconSize,
                arguments.GetValueOrDefault("organelle") ?? pageTitle);

            if (image != null)
                builder.Append(image).Append("\n\n");
        }

        if (includeModelImage && arguments.TryGetValue("image", out var model) && model.Length > 0)
        {
            var image = ImageMarkdown(MediaWikiTitle.Parse(model).DbKey, InfoBoxImageWidth, 0,
                arguments.GetValueOrDefault("image_caption") ?? pageTitle);

            if (image != null)
            {
                builder.Append(image).Append("\n\n");

                if (arguments.TryGetValue("image_caption", out var caption) && caption.Length > 0)
                    builder.Append(ConvertInline(caption)).Append("\n\n");
            }
        }

        builder.Append("| Field | Value |\n| --- | --- |\n");

        foreach (var (field, parameter) in fields)
        {
            var value = arguments.GetValueOrDefault(parameter) ?? string.Empty;
            builder.Append("| ").Append(field).Append(" | ").Append(ConvertInline(value.Replace('\n', ' ')))
                .Append(" |\n");
        }

        foreach (var argument in arguments.Keys)
        {
            if (!extraParameters.Contains(argument) && fields.All(f => f.Parameter != argument))
                Warn($"Unknown info box parameter \"{argument}\" was dropped");
        }

        builder.Append(":::");
        return builder.ToString();
    }

    private string ExtractReferences(string text)
    {
        text = ReferencesTag().Replace(text, string.Empty);

        string Reference(Match match, string? content)
        {
            var nameMatch = ReferenceName().Match(match.Groups["attrs"].Value);
            Footnote? footnote = null;

            if (nameMatch.Success)
            {
                var name = nameMatch.Groups["name"].Value;
                if (!namedFootnotes.TryGetValue(name, out footnote))
                {
                    footnote = new Footnote((footnotes.Count + 1).ToString(CultureInfo.InvariantCulture));
                    footnotes.Add(footnote);
                    namedFootnotes[name] = footnote;
                }
            }

            if (footnote == null)
            {
                footnote = new Footnote((footnotes.Count + 1).ToString(CultureInfo.InvariantCulture));
                footnotes.Add(footnote);
            }

            if (!string.IsNullOrWhiteSpace(content))
                footnote.Content = content;

            return AddInline($"[^{footnote.Label}]");
        }

        text = SelfClosingReference().Replace(text, m => Reference(m, null));
        return ReferenceTag().Replace(text, m => Reference(m, m.Groups["content"].Value));
    }

    private string AppendFootnotes(string markdown)
    {
        if (footnotes.Count < 1)
            return markdown;

        var builder = new StringBuilder(markdown);
        builder.Append("\n\n");

        foreach (var footnote in footnotes)
        {
            if (footnote.Content == null)
                Warn($"Reference {footnote.Label} has no content");

            var content = string.Join(" ", (footnote.Content ?? "(missing reference)").Split('\n')
                .Select(l => l.Trim()).Where(l => l.Length > 0));

            builder.Append("[^").Append(footnote.Label).Append("]: ").Append(ConvertInline(content)).Append('\n');
        }

        return builder.ToString();
    }

    private string ConvertGalleries(string text)
    {
        return GalleryTag().Replace(text, m =>
        {
            // TODO: there is no gallery feature in the new wiki, so the images are just put next to each other
            Warn("Gallery converted to a row of images");

            var images = new List<string>();
            foreach (var line in m.Groups["content"].Value.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                var parts = SplitTopLevel(trimmed, "|", 2);
                var (_, key) = MediaWikiTitle.Parse(parts[0]);
                var caption = parts.Count > 1 ? AltText(parts[1]) : MediaWikiTitle.ToDisplayTitle(key);

                var image = ImageMarkdown(key, GalleryImageWidth, 0, caption);
                if (image != null)
                    images.Add(image);
            }

            return images.Count > 0 ? AddBlock(string.Join(" ", images)) : string.Empty;
        });
    }

    private string ConvertImages(string text)
    {
        var lines = text.Split('\n');
        int tableDepth = 0;

        for (int i = 0; i < lines.Length; ++i)
        {
            var trimmed = lines[i].TrimStart();

            if (trimmed.StartsWith("{|", StringComparison.Ordinal))
                ++tableDepth;

            // Figures can't be put inside table cells
            lines[i] = ReplaceFileLinks(lines[i], tableDepth == 0);

            if (trimmed.StartsWith("|}", StringComparison.Ordinal))
                tableDepth = Math.Max(0, tableDepth - 1);
        }

        return string.Join('\n', lines);
    }

    private string ReplaceFileLinks(string line, bool allowBlock)
    {
        if (!line.Contains("[["))
            return line;

        var output = new StringBuilder(line.Length);
        int i = 0;

        while (i < line.Length)
        {
            int start = line.IndexOf("[[", i, StringComparison.Ordinal);
            if (start < 0)
            {
                output.Append(line, i, line.Length - i);
                break;
            }

            output.Append(line, i, start - i);

            int end = FindMatching(line, start, '[', ']');
            var inner = end > 0 ? line.Substring(start + 2, end - start - 4) : string.Empty;

            if (end > 0 && FilePrefix().IsMatch(inner))
            {
                output.Append(ConvertImage(ReplaceFileLinks(inner, false), allowBlock));
                i = end;
            }
            else
            {
                // Not an image, but there may be one nested inside
                output.Append("[[");
                i = start + 2;
            }
        }

        return output.ToString();
    }

    private string ConvertImage(string inner, bool allowBlock)
    {
        var parts = SplitTopLevel(inner, "|");
        var (_, key) = MediaWikiTitle.Parse(parts[0]);

        bool framed = false;
        bool center = false;
        int width = 0;
        int height = 0;
        string? caption = null;
        string? alt = null;

        foreach (var part in parts.Skip(1))
        {
            var option = part.Trim();
            var size = ImageSize().Match(option);

            if (size.Success)
            {
                if (size.Groups["width"].Value.Length > 0)
                    width = int.Parse(size.Groups["width"].Value, CultureInfo.InvariantCulture);

                if (size.Groups["height"].Value.Length > 0)
                    height = int.Parse(size.Groups["height"].Value, CultureInfo.InvariantCulture);

                continue;
            }

            switch (option.ToLowerInvariant())
            {
                case "thumb" or "thumbnail" or "frame" or "framed":
                    framed = true;
                    continue;
                case "center" or "centre":
                    center = true;
                    continue;

                // TODO: left aligned images, borders and vertical alignment are not supported
                case "frameless" or "left" or "right" or "none" or "border" or "baseline" or "sub" or "super" or "top"
                    or "text-top" or "middle" or "bottom" or "text-bottom" or "upright":
                    continue;
            }

            if (option.StartsWith("alt=", StringComparison.OrdinalIgnoreCase))
            {
                alt = option[4..];
                continue;
            }

            // TODO: custom image link targets are not supported (clicking opens the full size image)
            if (option.StartsWith("link=", StringComparison.OrdinalIgnoreCase) ||
                option.StartsWith("upright=", StringComparison.OrdinalIgnoreCase) ||
                option.StartsWith("page=", StringComparison.OrdinalIgnoreCase) ||
                option.StartsWith("class=", StringComparison.OrdinalIgnoreCase) ||
                option.StartsWith("lang=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            caption = part;
        }

        var markdown = ImageMarkdown(key, width, height,
            alt ?? (caption != null ? AltText(caption) : Path.GetFileNameWithoutExtension(key).Replace('_', ' ')));

        if (markdown == null)
            return caption ?? string.Empty;

        if (framed && allowBlock)
        {
            var captionText = string.IsNullOrWhiteSpace(caption) ? string.Empty : "\n\n" + ConvertInline(caption);
            return AddBlock($":::wiki-float-right\n{markdown}{captionText}\n:::");
        }

        if (center && allowBlock)
            return AddBlock($"[center]{markdown}[/center]");

        return AddInline(markdown);
    }

    private string? ImageMarkdown(string key, int requestedWidth, int requestedHeight, string altText)
    {
        var image = context.ResolveImage(key);

        if (image == null)
        {
            // TODO: missing images are dropped (MediaWiki shows a red link to upload them)
            Warn("Missing image: " + key);
            return null;
        }

        result.UsedImages.Add(key);

        var (width, height) = FitDimensions(image.Width, image.Height, requestedWidth, requestedHeight);

        var extension = Path.GetExtension(image.Name).ToLowerInvariant();

        // PNGs always use webp previews for more efficient bandwidth usage (same as the media browser)
        if (extension == ".png")
            extension = ".webp";

        var destination = MediaLinkParser.FormatDestination(extension, image.GlobalId, true, width, height);
        return $"![{AltText(altText)}]({destination})";
    }

    private string ConvertBlockQuotes(string text)
    {
        return BlockQuoteTag().Replace(text, m =>
        {
            var content = ConvertBlocks(m.Groups["content"].Value.Trim());
            var lines = content.TrimEnd().Split('\n').Select(l => l.Length > 0 ? "> " + l : ">");
            return AddBlock(string.Join('\n', lines));
        });
    }

    private string ConvertBlocks(string text)
    {
        var lines = text.Split('\n');
        var output = new StringBuilder(text.Length);
        var paragraph = new List<string>();

        void FlushParagraph()
        {
            if (paragraph.Count < 1)
                return;

            output.Append(string.Join('\n', paragraph)).Append("\n\n");
            paragraph.Clear();
        }

        void EmitBlock(string block)
        {
            FlushParagraph();
            output.Append(block).Append("\n\n");
        }

        int i = 0;
        while (i < lines.Length)
        {
            var line = lines[i].TrimEnd();
            var trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                ++i;
                continue;
            }

            if (IsBlockPlaceholder(trimmed))
            {
                EmitBlock(trimmed);
                ++i;
                continue;
            }

            if (trimmed.StartsWith("{|", StringComparison.Ordinal))
            {
                var tableLines = new List<string>();
                int depth = 0;

                while (i < lines.Length)
                {
                    var tableLine = lines[i].Trim();
                    tableLines.Add(lines[i]);
                    ++i;

                    if (tableLine.StartsWith("{|", StringComparison.Ordinal))
                        ++depth;

                    if (tableLine.StartsWith("|}", StringComparison.Ordinal) && --depth == 0)
                        break;
                }

                EmitBlock(ConvertTable(tableLines));
                continue;
            }

            if (line[0] == '=' && TryConvertHeading(line, out var heading))
            {
                EmitBlock(heading);
                ++i;
                continue;
            }

            var rule = HorizontalRule().Match(line);
            if (rule.Success)
            {
                EmitBlock("---");
                if (rule.Groups["rest"].Value.Trim().Length > 0)
                    paragraph.Add(EscapeLineStart(ConvertInline(rule.Groups["rest"].Value.Trim())));

                ++i;
                continue;
            }

            if (line[0] is '*' or '#' or ':' or ';')
            {
                var listLines = new List<string>();
                while (i < lines.Length && lines[i].Length > 0 && lines[i][0] is '*' or '#' or ':' or ';')
                {
                    listLines.Add(lines[i].TrimEnd());
                    ++i;
                }

                EmitBlock(ConvertList(listLines));
                continue;
            }

            if (line[0] == ' ' && trimmed[0] != PlaceholderStart)
            {
                // Lines starting with a space are preformatted text in MediaWiki
                var preLines = new List<string>();
                while (i < lines.Length && lines[i].Length > 1 && lines[i][0] == ' ' &&
                       lines[i].Trim().Length > 0)
                {
                    preLines.Add(Restore(lines[i][1..].TrimEnd()));
                    ++i;
                }

                EmitBlock(CodeBlock(string.Join('\n', preLines), null));
                continue;
            }

            paragraph.Add(EscapeLineStart(ConvertInline(trimmed)));
            ++i;
        }

        FlushParagraph();
        return output.ToString();
    }

    private bool TryConvertHeading(string line, out string heading)
    {
        heading = string.Empty;

        int leading = 0;
        while (leading < line.Length && line[leading] == '=')
            ++leading;

        int trailing = 0;
        while (trailing < line.Length - leading && line[line.Length - 1 - trailing] == '=')
            ++trailing;

        int level = Math.Min(Math.Min(leading, trailing), 6);
        if (level < 1 || line.Length <= level * 2)
            return false;

        var content = line[level..^level].Trim();
        if (content.Length == 0)
            return false;

        heading = new string('#', level) + " " + ConvertInline(content);
        return true;
    }

    private string ConvertList(List<string> lines)
    {
        var builder = new StringBuilder();
        int previousContentIndent = -1;
        bool previousWasQuote = false;

        foreach (var line in lines)
        {
            int markerLength = 0;
            while (markerLength < line.Length && line[markerLength] is '*' or '#' or ':' or ';')
                ++markerLength;

            var levels = line[..markerLength];
            var content = line[markerLength..].Trim();
            string converted;

            if (levels.EndsWith(';'))
            {
                // Definition list term (optionally with the definition on the same line)
                // TODO: definition lists are not supported, so they are converted to bold terms
                var definition = SplitTopLevel(content, ":", 2);
                converted = "**" + ConvertInline(definition[0].Trim()) + "**" +
                    (definition.Count > 1 ? ": " + ConvertInline(definition[1].Trim()) : string.Empty);
                levels = levels[..^1] + ":";
            }
            else
            {
                converted = EscapeLineStart(ConvertInline(content));
            }

            // Leading indentation without a list to continue is just indented text
            if (previousContentIndent < 0)
                levels = levels.TrimStart(':');

            if (levels.Length == 0 || levels.All(c => c == ':'))
            {
                if (previousContentIndent >= 0 && levels.Length > 0)
                {
                    // Indented text below a list item, keep it in the same item on a new line
                    TrimTrailingNewline(builder);
                    builder.Append("<br>").Append(converted).Append('\n');
                    continue;
                }

                // TODO: MediaWiki indentation (definition list without a term) is converted to a quote as there is
                // no way to indent text in Markdown
                var depth = Math.Max(1, line[..markerLength].Count(c => c == ':'));

                if (previousWasQuote)
                {
                    builder.Append(string.Concat(Enumerable.Repeat(">", depth))).Append('\n');
                }
                else if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(string.Concat(Enumerable.Repeat("> ", depth))).Append(converted).Append('\n');
                previousWasQuote = true;
                previousContentIndent = -1;
                continue;
            }

            if (previousWasQuote)
            {
                builder.Append('\n');
                previousWasQuote = false;
            }

            if (levels[^1] == ':')
            {
                TrimTrailingNewline(builder);
                builder.Append("<br>").Append(converted).Append('\n');
                continue;
            }

            int indent = 0;
            foreach (var level in levels[..^1])
                indent += level == '#' ? 3 : 2;

            // Markdown needs the parent items to exist, so don't indent deeper than the previous item's content
            indent = Math.Min(indent, Math.Max(previousContentIndent, 0));

            var marker = levels[^1] == '#' ? "1. " : "- ";
            builder.Append(' ', indent).Append(marker).Append(converted).Append('\n');
            previousContentIndent = indent + marker.Length;
        }

        return builder.ToString().TrimEnd();
    }

    private string ConvertTable(List<string> lines)
    {
        var rows = new List<List<(bool Header, string Content)>>();
        List<(bool Header, string Content)>? row = null;
        string? caption = null;
        int nested = 0;

        void AppendToLastCell(string text)
        {
            row ??= [];

            if (!rows.Contains(row))
                rows.Add(row);

            if (row.Count == 0)
            {
                row.Add((false, text));
                return;
            }

            var last = row[^1];
            row[^1] = (last.Header, last.Content + "\n" + text);
        }

        void AddCells(string cellsText, bool header)
        {
            if (row == null)
            {
                row = [];
                rows.Add(row);
            }

            foreach (var cell in SplitTopLevel(cellsText, header ? "!!" : "||")
                         .SelectMany(c => header ? SplitTopLevel(c, "||") : [c]))
            {
                row.Add((header, StripCellAttributes(cell)));
            }
        }

        for (int i = 1; i < lines.Count; ++i)
        {
            var line = lines[i].Trim();

            if (line.StartsWith("{|", StringComparison.Ordinal))
            {
                // TODO: nested tables are not supported
                Warn("Nested table was flattened into text");
                ++nested;
                continue;
            }

            if (line.StartsWith("|}", StringComparison.Ordinal))
            {
                if (nested > 0)
                {
                    --nested;
                    continue;
                }

                break;
            }

            if (nested > 0)
            {
                AppendToLastCell(line.TrimStart('|', '!', '-').Trim());
                continue;
            }

            if (line.StartsWith("|+", StringComparison.Ordinal))
            {
                caption = StripCellAttributes(line[2..]);
                continue;
            }

            if (line.StartsWith("|-", StringComparison.Ordinal))
            {
                row = null;
                continue;
            }

            if (line.StartsWith('!'))
            {
                AddCells(line[1..], true);
                continue;
            }

            if (line.StartsWith('|'))
            {
                AddCells(line[1..], false);
                continue;
            }

            AppendToLastCell(lines[i]);
        }

        rows.RemoveAll(r => r.Count == 0);

        // Initially collapsed tables become a collapsible section. Without a caption MediaWiki shows the first row
        // when collapsed, so that is used as the title.
        string? collapseTitle = null;
        if (lines[0].Contains("mw-collapsed", StringComparison.Ordinal) && rows.Count > 0 &&
            (caption != null || rows.Count > 1))
        {
            if (caption != null)
            {
                collapseTitle = CollapseTitle(caption);
                caption = null;
            }
            else
            {
                collapseTitle = CollapseTitle(string.Join(" · ", rows[0].Select(c => c.Content)));

                if (!rows[0].All(c => c.Header))
                    rows.RemoveAt(0);
            }
        }

        var builder = new StringBuilder();

        string Finish()
        {
            var table = builder.ToString().TrimEnd();
            return collapseTitle == null || table.Length == 0 ?
                table :
                $"[collapse={collapseTitle}]\n\n{table}\n\n[/collapse]";
        }

        if (caption != null)
            builder.Append("**").Append(ConvertInline(caption.Trim())).Append("**\n\n");

        if (rows.Count == 0)
            return Finish();

        int columns = rows.Max(r => r.Count);

        if (columns == 1 && rows.All(r => !r[0].Header))
        {
            // Single cell tables were used to highlight quotes
            foreach (var single in rows)
            {
                var content = ConvertBlocks(single[0].Content.Trim()).TrimEnd();
                builder.Append(string.Join('\n', content.Split('\n').Select(l => l.Length > 0 ? "> " + l : ">")))
                    .Append("\n\n");
            }

            return Finish();
        }

        bool headerRow = rows[0].All(c => c.Header);

        void AppendRow(IEnumerable<string> cells)
        {
            builder.Append('|');
            foreach (var cell in cells)
                builder.Append(' ').Append(cell).Append(" |");

            builder.Append('\n');
        }

        IEnumerable<string> RowCells(List<(bool Header, string Content)> cells, bool isHeader)
        {
            for (int i = 0; i < columns; ++i)
            {
                if (i >= cells.Count)
                {
                    yield return string.Empty;

                    continue;
                }

                var converted = ConvertCell(cells[i].Content);
                yield return cells[i].Header && !isHeader && converted.Length > 0 ? $"**{converted}**" : converted;
            }
        }

        // TODO: tables without a header row get an empty header as Markdown tables always need one
        AppendRow(headerRow ? RowCells(rows[0], true) : Enumerable.Repeat(string.Empty, columns));
        AppendRow(Enumerable.Repeat("---", columns));

        foreach (var tableRow in rows.Skip(headerRow ? 1 : 0))
            AppendRow(RowCells(tableRow, false));

        return Finish();
    }

    private string StripCellAttributes(string cell)
    {
        var parts = SplitTopLevel(cell, "|", 2);

        // TODO: cell styling (colours, alignment, widths, colspan and rowspan) is not supported and is dropped
        if (parts.Count == 2 && CellAttributes().IsMatch(parts[0]))
            return parts[1];

        return cell;
    }

    private string ConvertCell(string content)
    {
        var lines = content.Trim().Split('\n').Select(l => l.Trim()).ToList();
        var converted = new List<string>();

        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                converted.Add(string.Empty);
                continue;
            }

            if (line[0] is '*' or '#')
            {
                // TODO: lists inside table cells are not supported by Markdown tables, so these become plain lines
                converted.Add("• " + ConvertInline(line.TrimStart('*', '#').Trim()));
                continue;
            }

            converted.Add(ConvertInline(line));
        }

        var joined = string.Join("<br>", converted).Trim();

        // Block content can't be inside a table cell
        return PlaceholderPattern().Replace(joined, m =>
        {
            var index = int.Parse(m.Groups["index"].Value, CultureInfo.InvariantCulture);
            if (!blockPlaceholders.Contains(index))
                return m.Value;

            Warn("Block content (code, quote or image) inside a table cell was flattened");
            return Restore(placeholders[index]).Replace("\n", " ");
        });
    }

    private string ConvertInline(string text)
    {
        var formatter = new InlineFormatter();
        var plain = new StringBuilder();

        void FlushPlain()
        {
            if (plain.Length < 1)
                return;

            formatter.Append(EscapeText(plain.ToString()));
            plain.Clear();
        }

        int i = 0;
        while (i < text.Length)
        {
            var character = text[i];

            if (character == PlaceholderStart)
            {
                int end = text.IndexOf(PlaceholderEnd, i);
                if (end > 0)
                {
                    FlushPlain();
                    formatter.Append(text[i..(end + 1)]);
                    i = end + 1;
                    continue;
                }
            }

            if (character == '[' && i + 1 < text.Length && text[i + 1] == '[')
            {
                int end = FindMatching(text, i, '[', ']');
                if (end > 0)
                {
                    var trail = LinkTrail().Match(text, end);
                    FlushPlain();
                    formatter.Append(ConvertInternalLink(text.Substring(i + 2, end - i - 4), trail.Value));
                    i = end + trail.Length;
                    continue;
                }
            }

            if (character == '[')
            {
                var external = ExternalLink().Match(text, i);
                if (external.Success)
                {
                    FlushPlain();
                    formatter.Append(ConvertExternalLink(external));
                    i += external.Length;
                    continue;
                }
            }

            if (character is 'h' or 'f' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                var url = BareUrl().Match(text, i);
                if (url.Success)
                {
                    // Leave trailing punctuation out of the link like MediaWiki does
                    var value = url.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'');
                    if (value.EndsWith(')') && !value.Contains('('))
                        value = value.TrimEnd(')');

                    FlushPlain();
                    formatter.Append(value);
                    i += value.Length;
                    continue;
                }
            }

            if (character == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
            {
                int run = 0;
                while (i + run < text.Length && text[i + run] == '\'')
                    ++run;

                FlushPlain();
                formatter.Apostrophes(run);
                i += run;
                continue;
            }

            if (character == '<')
            {
                var tag = HtmlTag().Match(text, i);
                if (tag.Success)
                {
                    FlushPlain();
                    formatter.Append(ConvertHtmlTag(tag));
                    i += tag.Length;
                    continue;
                }
            }

            plain.Append(character);
            ++i;
        }

        FlushPlain();
        return formatter.Finish();
    }

    private string ConvertHtmlTag(Match tag)
    {
        var name = tag.Groups["name"].Value.ToLowerInvariant();
        bool closing = tag.Value.StartsWith("</", StringComparison.Ordinal);

        if (name == "br")
            return "<br>";

        if (name is "center")
            return closing ? "[/center]" : "[center]";

        if (PassThroughTags.Contains(name))
            return tag.Value;

        if (StrippedTags.Contains(name))
        {
            // TODO: generic HTML containers and their styling are not supported
            Warn($"HTML <{name}> tags were removed");
            return string.Empty;
        }

        // Unknown tags are shown as text like MediaWiki does
        return EscapeText(tag.Value);
    }

    private string ConvertExternalLink(Match match)
    {
        var url = match.Groups["url"].Value;
        if (url.StartsWith("//", StringComparison.Ordinal))
            url = "https:" + url;

        var label = match.Groups["label"].Success ? ConvertInline(match.Groups["label"].Value.Trim()) : string.Empty;

        if (label.Length == 0)
            return $"<{url}>";

        return $"[{label}]({EscapeDestination(url)})";
    }

    private string ConvertInternalLink(string inner, string trail)
    {
        if (FilePrefix().IsMatch(inner))
        {
            // Images not handled by the earlier pass (for example inside captions)
            return ConvertImage(inner, false);
        }

        var parts = SplitTopLevel(inner, "|", 2);
        var written = parts[0].Trim();
        var target = written.TrimStart(':').Trim();
        string? fragment = null;

        var hash = target.IndexOf('#');
        if (hash >= 0)
        {
            fragment = target[(hash + 1)..].Trim();
            target = target[..hash].Trim();

            if (fragment.Length == 0)
                fragment = null;
        }

        string label;
        if (parts.Count > 1)
        {
            // An empty label is the "pipe trick" that hides the namespace and a parenthesized suffix
            label = parts[1].Trim().Length > 0 ? parts[1] : PipeTrick().Replace(target, string.Empty).Trim();
        }
        else
        {
            label = written.TrimStart(':');
        }

        var labelMarkdown = ConvertInline(label + trail);

        if (target.Length == 0)
            return fragment != null ? $"[{labelMarkdown}](#{SectionId(fragment)})" : labelMarkdown;

        var (ns, key) = MediaWikiTitle.Parse(target);

        switch (ns)
        {
            case MediaWikiTitle.MainNamespace or MediaWikiTitle.PrivateNamespace:
            {
                var resolved = context.ResolveLink(ns, key);
                string slug;
                bool isPrivate;

                if (resolved == null)
                {
                    // Links to pages that didn't exist yet are kept, so the page can be created in the new wiki
                    Warn("Link to a page that is not imported: " + target);
                    slug = WikiRoutes.GenerateSlug(MediaWikiTitle.ToDisplayTitle(key));
                    isPrivate = ns == MediaWikiTitle.PrivateNamespace;
                }
                else
                {
                    slug = resolved.Slug;
                    isPrivate = resolved.Private;
                    fragment ??= resolved.Fragment;
                }

                var destination = (isPrivate ? "private-wiki:" : WikiRoutes.LinkPrefix) + slug +
                    (fragment != null ? "#" + SectionId(fragment) : string.Empty);
                return $"[{labelMarkdown}]({EscapeDestination(destination)})";
            }

            case MediaWikiTitle.CategoryNamespace:
            {
                var slug = context.ResolveCategorySlug(key) ??
                    WikiRoutes.GenerateSlug(MediaWikiTitle.ToDisplayTitle(key));
                return $"[{labelMarkdown}]({EscapeDestination(WikiRoutes.LinkPrefix + WikiRoutes.CategoryPrefix +
                    slug)})";
            }

            default:
                // TODO: links to files, templates, user pages and special pages have no equivalent in the new wiki,
                // these are converted to plain text
                Warn("Link to an unsupported namespace converted to text: " + written);
                return labelMarkdown;
        }
    }

    private sealed class Footnote(string label)
    {
        public string Label { get; } = label;
        public string? Content { get; set; }
    }

    /// <summary>
    ///   Handles MediaWiki bold / italic apostrophes. Formatted text is buffered so that whitespace can be moved
    ///   outside the Markdown emphasis markers (Markdown doesn't allow <c>** text**</c>). Markers are first written as
    ///   placeholders and in the end converted to Markdown if Markdown would accept them in that position, and to HTML
    ///   tags otherwise (for example next to punctuation inside a word).
    /// </summary>
    private sealed partial class InlineFormatter
    {
        private const string Bold = "**";
        private const string Italic = "*";

        private const char OpenMarker = '\uE002';
        private const char CloseMarker = '\uE003';
        private const char MarkerEnd = '\uE004';

        private readonly List<(string Marker, StringBuilder Content)> stack = [(string.Empty, new StringBuilder())];
        private readonly List<string> pairs = [];

        public void Append(string text)
        {
            stack[^1].Content.Append(text);
        }

        public void Apostrophes(int count)
        {
            if (count > 5)
            {
                Append(new string('\'', count - 5));
                count = 5;
            }

            switch (count)
            {
                case 2:
                    Toggle(Italic);
                    break;
                case 3:
                    Toggle(Bold);
                    break;
                case 4:
                    Append("'");
                    Toggle(Bold);
                    break;
                case 5:
                {
                    bool bold = IsOpen(Bold);
                    bool italic = IsOpen(Italic);

                    if (bold && italic)
                    {
                        // Close the inner one first
                        Close(stack[^1].Marker);
                        Close(stack[^1].Marker);
                    }
                    else if (bold)
                    {
                        Close(Bold);
                        Open(Italic);
                    }
                    else if (italic)
                    {
                        Close(Italic);
                        Open(Bold);
                    }
                    else
                    {
                        Open(Bold);
                        Open(Italic);
                    }

                    break;
                }
            }
        }

        public string Finish()
        {
            // Like MediaWiki, unclosed formatting ends at the end of the line
            while (stack.Count > 1)
                CloseTop();

            var text = stack[0].Content.ToString();
            if (pairs.Count < 1)
                return text;

            var useHtml = new bool[pairs.Count];

            foreach (Match match in MarkerPattern().Matches(text))
            {
                var id = int.Parse(match.Groups["id"].ValueSpan, CultureInfo.InvariantCulture);
                var end = match.Index + match.Length;
                char? before = match.Index > 0 ? text[match.Index - 1] : null;
                char? after = end < text.Length ? text[end] : null;

                // Adjacent markers would merge into one delimiter run, which Markdown doesn't always parse as intended
                if (before is MarkerEnd || after is OpenMarker or CloseMarker)
                {
                    useHtml[id] = true;
                    continue;
                }

                bool valid = match.Value[0] == OpenMarker ? CanOpen(before, after) : CanClose(before, after);
                if (!valid)
                    useHtml[id] = true;
            }

            return MarkerPattern().Replace(text, match =>
            {
                var id = int.Parse(match.Groups["id"].ValueSpan, CultureInfo.InvariantCulture);
                var marker = pairs[id];

                if (!useHtml[id])
                    return marker;

                var tag = marker == Bold ? "strong" : "em";
                return match.Value[0] == OpenMarker ? $"<{tag}>" : $"</{tag}>";
            });
        }

        /// <summary>
        ///   Markdown (CommonMark) left-flanking delimiter rule
        /// </summary>
        private static bool CanOpen(char? before, char? after)
        {
            return after is { } next && !char.IsWhiteSpace(next) &&
                (!IsPunctuation(next) || before == null || char.IsWhiteSpace(before.Value) ||
                    IsPunctuation(before.Value));
        }

        /// <summary>
        ///   Markdown (CommonMark) right-flanking delimiter rule
        /// </summary>
        private static bool CanClose(char? before, char? after)
        {
            return before is { } previous && !char.IsWhiteSpace(previous) &&
                (!IsPunctuation(previous) || after == null || char.IsWhiteSpace(after.Value) ||
                    IsPunctuation(after.Value));
        }

        private static bool IsPunctuation(char character)
        {
            // Placeholders turn into links, code etc. that start and end with punctuation
            return char.IsPunctuation(character) || char.IsSymbol(character) ||
                character is PlaceholderStart or PlaceholderEnd;
        }

        [GeneratedRegex("[\uE002\uE003](?<id>[0-9]+)\uE004")]
        private static partial Regex MarkerPattern();

        private bool IsOpen(string marker)
        {
            return stack.Any(f => f.Marker == marker);
        }

        private void Toggle(string marker)
        {
            if (IsOpen(marker))
            {
                Close(marker);
            }
            else
            {
                Open(marker);
            }
        }

        private void Open(string marker)
        {
            stack.Add((marker, new StringBuilder()));
        }

        private void Close(string marker)
        {
            // Markdown can't have overlapping formatting, so close and reopen anything opened after this
            var reopen = new List<string>();
            while (stack.Count > 1 && stack[^1].Marker != marker)
            {
                reopen.Add(stack[^1].Marker);
                CloseTop();
            }

            if (stack.Count > 1)
                CloseTop();

            for (int i = reopen.Count - 1; i >= 0; --i)
                Open(reopen[i]);
        }

        private void CloseTop()
        {
            var (marker, content) = stack[^1];
            stack.RemoveAt(stack.Count - 1);

            var text = content.ToString();
            var trimmed = text.Trim();

            if (trimmed.Length == 0)
            {
                Append(text);
                return;
            }

            var leading = text[..(text.Length - text.TrimStart().Length)];
            var trailing = text[text.TrimEnd().Length..];

            // Avoid doubling up whitespace when it is moved outside the markers
            var parent = stack[^1].Content;
            if (parent.Length > 0 && char.IsWhiteSpace(parent[^1]))
                leading = string.Empty;

            var id = pairs.Count.ToString(CultureInfo.InvariantCulture);
            pairs.Add(marker);

            Append(leading + OpenMarker + id + MarkerEnd + trimmed + CloseMarker + id + MarkerEnd + trailing);
        }
    }
}
