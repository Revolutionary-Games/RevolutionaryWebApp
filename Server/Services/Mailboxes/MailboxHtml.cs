namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using MimeKit;
using Shared.Forms;
using Shared.Models;
using Shared.Utilities;

/// <summary>
///   Produces a document for an opaque-origin iframe. Only the generated stylesheet is kept,
///   and remote resources are limited to image URLs after the user opts in.
/// </summary>
public static partial class MailboxHtml
{
    /// <summary>
    ///   Quotes are limited so that a reply with the quote included still fits within the allowed body length
    /// </summary>
    public const int MaxQuoteLength = MailboxComposeForm.MaxBodyLength * 3 / 4;

    private const int MaxPreviewImageBytes = 2 * 1024 * 1024;

    /// <summary>
    ///   Elements nested deeper than this are converted to plain text without keeping their structure. This keeps
    ///   the conversion time linear and the recursion shallow for maliciously deeply nested HTML.
    /// </summary>
    private const int MaxTextConversionDepth = 64;

    /// <summary>
    ///   Limit for element nesting in received HTML. Parsing HTML takes quadratic time in the nesting depth, so
    ///   deeper tags are removed before parsing. Browsers limit nesting in a similar way.
    /// </summary>
    private const int MaxHtmlNesting = 256;

    /// <summary>
    ///   Sanitizing takes time quadratic in the number of nodes, so HTML with more tags than this is quoted from the
    ///   plain text version instead. Normal emails have far fewer tags.
    /// </summary>
    private const int MaxQuotedHtmlTags = 20000;

    // Private use characters for converting HTML to plain text. Preserved spaces keep preformatted blocks from
    // being collapsed. Block and paragraph breaks are converted to line breaks only once all the text is known so
    // that adjacent blocks don't create extra empty lines.
    private const char PreservedSpace = '\uE000';
    private const char BlockBreak = '\uE001';
    private const char ParagraphBreak = '\uE002';
    private const string BlockBreakText = "\uE001";
    private const string ParagraphBreakText = "\uE002";

    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "caption", "dd", "div", "dl", "dt", "figcaption", "figure", "footer",
        "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "nav", "ol", "p", "section",
        "table", "tbody", "tfoot", "thead", "tr", "ul",
    };

    private static readonly HashSet<string> ParagraphElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "h1", "h2", "h3", "h4", "h5", "h6", "p",
    };

    /// <summary>
    ///   Elements that can't contain other elements: void elements and elements whose content is raw text. These
    ///   don't affect the nesting depth, and their tags are not removed even when too deep, as that would make
    ///   for example the content of a script visible as text.
    /// </summary>
    private static readonly HashSet<string> NonNestingElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "iframe", "img", "input", "keygen", "link", "meta", "noembed",
        "noframes", "param", "plaintext", "script", "source", "style", "textarea", "title", "track", "wbr", "xmp",
    };

    /// <summary>
    ///   Open elements that a start tag closes implicitly, for example a new list item closes the previous one
    /// </summary>
    private static readonly Dictionary<string, string[]> ImplicitlyClosed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["li"] = ["li"],
        ["dd"] = ["dd", "dt"],
        ["dt"] = ["dd", "dt"],
        ["p"] = ["p"],
        ["option"] = ["option"],
        ["td"] = ["td", "th"],
        ["th"] = ["td", "th"],
        ["tr"] = ["td", "th", "tr"],
    };

    private static readonly HashSet<string> SkippedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "head", "noscript", "script", "style", "template", "title",
    };

    public static async Task<MailboxHtmlPreviewDTO> Render(MimeMessage message, bool loadImages,
        CancellationToken cancellationToken)
    {
        var html = LimitNesting(MailboxMime.LimitPreview(message.HtmlBody) ?? string.Empty);

        var document = await new HtmlParser().ParseDocumentAsync(Sanitizer.Sanitize(html), cancellationToken);

        var imageBudget = MaxPreviewImageBytes;
        var inlineImages = new Dictionary<string, (string? Url, int Size)>(StringComparer.OrdinalIgnoreCase);
        var inlineParts = message.BodyParts.OfType<MimePart>().Where(part => part.ContentId != null && IsImage(part))
            .ToLookup(part => part.ContentId!, StringComparer.OrdinalIgnoreCase);

        var links = new List<string>();

        // Browsers can resolve link hostnames speculatively, even when the sandbox blocks navigation.
        foreach (var element in document.QuerySelectorAll("[href]"))
        {
            if (element.LocalName == "a" && TryGetWebUrl(element.GetAttribute("href"), out var url))
            {
                element.SetAttribute("title", url);
                links.Add(url);
            }

            element.RemoveAttribute("href");
        }

        foreach (var element in document.QuerySelectorAll("[src]:not(img)"))
            element.RemoveAttribute("src");

        foreach (var image in document.QuerySelectorAll("img"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = image.GetAttribute("src");

            if (loadImages && TryGetWebUrl(source, out var webUrl))
            {
                image.SetAttribute("src", webUrl);
                image.SetAttribute("referrerpolicy", "no-referrer");
                image.SetAttribute("loading", "lazy");
                continue;
            }

            if (loadImages && source?.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) == true)
            {
                var contentId = Uri.UnescapeDataString(source[4..]);
                if (!inlineImages.TryGetValue(contentId, out var inline))
                {
                    var part = inlineParts[contentId].FirstOrDefault();

                    if (imageBudget > 0 && part != null)
                    {
                        var bytes = await MailboxMime.DecodeAttachment(part, cancellationToken);
                        if (bytes.Length <= imageBudget)
                            inline = (CreateDataUrl(part, bytes), bytes.Length);
                    }

                    inlineImages[contentId] = inline;
                }

                if (inline.Url != null && inline.Size <= imageBudget)
                {
                    imageBudget -= inline.Size;
                    image.SetAttribute("src", inline.Url);
                    continue;
                }
            }

            image.Replace(document.CreateTextNode(image.GetAttribute("alt") ?? string.Empty));
        }

        return new MailboxHtmlPreviewDTO
        {
            Document = Wrap(document.Body?.InnerHtml ?? string.Empty, loadImages ? "https: http: data:" : "'none'"),
            Links = links.Distinct(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>
    ///   Creates the attribution line and quoted content for replying to a message
    /// </summary>
    public static MailboxReplyQuoteDTO CreateReplyQuote(MimeMessage original, CancellationToken cancellationToken)
    {
        // The sender controls their name, so line breaks and other control characters are removed to not let it
        // add lines to the reply that look like they were not part of the quote
        var senders = original.From.Mailboxes
            .Select(sender => new MailboxAddress(CleanHeaderText(sender.Name ?? string.Empty), sender.Address))
            .ToList();
        var from = senders.Count > 0 ? CleanHeaderText(new InternetAddressList(senders).ToString()) : string.Empty;
        if (from.Length < 1)
            from = "the sender";

        // The time is shown in UTC so that it doesn't depend on the sender's or the server's time zone
        var attribution = $"{from} wrote:";
        if (original.Date != DateTimeOffset.MinValue)
        {
            var date = original.Date.UtcDateTime.ToString("ddd, d MMM yyyy 'at' HH:mm'Z'",
                CultureInfo.InvariantCulture);
            attribution = $"On {date}, {attribution}";
        }

        var originalHtml = MailboxMime.LimitPreview(original.HtmlBody);
        var hasHtml = !string.IsNullOrWhiteSpace(originalHtml);
        if (hasHtml)
            originalHtml = LimitNesting(originalHtml!);

        var originalText = MailboxMime.LimitPreview(original.TextBody);
        if (string.IsNullOrWhiteSpace(originalText) && hasHtml)
            originalText = ToPlainText(originalHtml!, cancellationToken);

        originalText ??= string.Empty;
        var shortened = false;
        if (originalText.Length > MaxQuoteLength)
        {
            originalText = originalText[..MaxQuoteLength];
            shortened = true;
        }

        var quotedText = QuoteLines(originalText.TrimEnd());
        if (shortened)
            quotedText += "\n> [...]";

        string? quotedHtml = null;
        if (hasHtml && TagRegex().Count(originalHtml!) <= MaxQuotedHtmlTags)
        {
            cancellationToken.ThrowIfCancellationRequested();
            quotedHtml = SanitizeForQuote(originalHtml!);
            if (quotedHtml.Length > MaxQuoteLength)
                quotedHtml = null;
        }

        // Plain text messages (or HTML that is too big) are quoted in the HTML version from the plain text
        quotedHtml ??= MailboxTextFormat.TextToHtml(originalText.TrimEnd() + (shortened ? "\n[...]" : string.Empty));

        return new MailboxReplyQuoteDTO
        {
            Text = $"{attribution}\n{quotedText}",
            Html = $"<div>{WebUtility.HtmlEncode(attribution)}</div>" +
                $"<blockquote type=\"cite\" style=\"{MailboxTextFormat.QuoteStyle}\">{quotedHtml}</blockquote>",
            OriginalHasHtml = hasHtml,
        };
    }

    /// <summary>
    ///   Converts HTML to readable plain text, used for quoting and for the plain text alternative of HTML emails
    /// </summary>
    public static string ToPlainText(string html, CancellationToken cancellationToken)
    {
        var document = new HtmlParser().ParseDocument(LimitNesting(html));
        var root = (INode?)document.Body ?? document;

        return Normalize(NodeToText(root, 0, 0, cancellationToken)).Replace(PreservedSpace, ' ');
    }

    public static string? PreviewAttachment(MimeEntity part, byte[] bytes)
    {
        if (bytes.Length > MaxPreviewImageBytes)
            return null;

        if (IsImage(part))
        {
            var image = CreateDataUrl(part, bytes);
            return Wrap($"<img alt=\"Attachment\" src=\"{image}\">", "data:");
        }

        if (part.ContentType.IsMimeType("text", "plain"))
        {
            var text = part is TextPart textPart ? textPart.Text : Encoding.UTF8.GetString(bytes);
            return Wrap($"<pre>{WebUtility.HtmlEncode(text)}</pre>", "'none'");
        }

        return null;
    }

    public static bool CanPreviewAttachment(MimeEntity part)
    {
        return IsImage(part) || part.ContentType.IsMimeType("text", "plain");
    }

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith([
            "a", "abbr", "b", "blockquote", "br", "caption", "code", "dd", "del", "div", "dl", "dt",
            "em", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "i", "img", "li", "ol", "p", "pre",
            "s", "small", "span", "strong", "sub", "sup", "table", "tbody", "td", "th", "thead", "tr",
            "u", "ul",
        ]);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.UnionWith(["alt", "colspan", "href", "rowspan", "src", "title"]);
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith(["http", "https", "cid"]);
        return sanitizer;
    }

    private static string SanitizeForQuote(string html)
    {
        var document = new HtmlParser().ParseDocument(Sanitizer.Sanitize(html));

        foreach (var element in document.QuerySelectorAll("[href]"))
        {
            var href = element.GetAttribute("href");
            if (element.LocalName == "a" && TryGetWebUrl(href, out var url))
            {
                element.SetAttribute("href", url);
            }
            else
            {
                element.RemoveAttribute("href");
            }
        }

        // Images are not included as inline images are not attached to the reply and remote images would make the
        // editor notify the sender when the reply is written
        foreach (var image in document.QuerySelectorAll("img"))
            image.Replace(document.CreateTextNode(image.GetAttribute("alt") ?? string.Empty));

        foreach (var element in document.QuerySelectorAll("[src]"))
            element.RemoveAttribute("src");

        return document.Body?.InnerHtml ?? string.Empty;
    }

    /// <summary>
    ///   Removes tags that would nest elements deeper than <see cref="MaxHtmlNesting"/>, without parsing the HTML.
    ///   The open elements are estimated from the start and end tags, and the text content is kept.
    /// </summary>
    private static string LimitNesting(string html)
    {
        var open = new List<string>();
        var removed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        return TagRegex().Replace(html, match =>
        {
            var name = match.Groups[2].Value;
            if (NonNestingElements.Contains(name))
                return match.Value;

            if (match.Groups[1].Length > 0)
            {
                // End tags of removed start tags are removed as well (these are the innermost elements, so they
                // end first)
                if (removed.TryGetValue(name, out var count) && count > 0)
                {
                    removed[name] = count - 1;
                    return " ";
                }

                var index = open.FindLastIndex(element => string.Equals(element, name,
                    StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                    open.RemoveRange(index, open.Count - index);

                return match.Value;
            }

            if (ImplicitlyClosed.TryGetValue(name, out var closed))
            {
                while (open.Count > 0 && closed.Contains(open[^1], StringComparer.OrdinalIgnoreCase))
                    open.RemoveAt(open.Count - 1);
            }

            if (open.Count < MaxHtmlNesting)
            {
                open.Add(name);
                return match.Value;
            }

            // A space is left instead of the tag so that text around it can't join to form new markup
            removed[name] = removed.GetValueOrDefault(name) + 1;
            return " ";
        });
    }

    private static string QuoteLines(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');

        // Already quoted lines are quoted again without a space to keep the nested quote markers together
        return string.Join('\n', lines.Select(line => line.Length == 0 ? ">" :
            line.StartsWith('>') ? ">" + line : "> " + line));
    }

    /// <param name="node">The node to convert</param>
    /// <param name="depth">How deep the node is, deep content is flattened</param>
    /// <param name="listNumber">
    ///   Number of the list item when the node is an item in a numbered list, 0 otherwise. This is calculated when
    ///   going through the list as looking up the position for each item would take quadratic time.
    /// </param>
    /// <param name="cancellationToken">Cancels the conversion</param>
    private static string NodeToText(INode node, int depth, int listNumber, CancellationToken cancellationToken)
    {
        if (depth >= MaxTextConversionDepth)
            return FlattenToText(node, cancellationToken);

        switch (node)
        {
            case IText text:
                return WhitespaceRegex().Replace(text.Data, " ");
            case IElement element:
            {
                var name = element.LocalName;
                if (SkippedElements.Contains(name))
                    return string.Empty;

                switch (name)
                {
                    case "br":
                        return "\n";
                    case "hr":
                        return $"{BlockBreak}----{BlockBreak}";
                    case "img":
                        return element.GetAttribute("alt") ?? string.Empty;
                    case "pre":
                        return BlockBreak +
                            element.TextContent.ReplaceLineEndings("\n").Replace(' ', PreservedSpace) + BlockBreak;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var itemNumber = 0;
                var content = string.Concat(element.ChildNodes.Select(child =>
                    NodeToText(child, depth + 1,
                        name == "ol" && child is IElement { LocalName: "li" } ? ++itemNumber : 0,
                        cancellationToken)));

                switch (name)
                {
                    case "blockquote":
                        return BlockBreak + QuoteLines(Normalize(content)) + BlockBreak;
                    case "li":
                    {
                        var marker = listNumber > 0 ? $"{listNumber}. " : "- ";
                        return BlockBreak + marker + content.Trim(' ', BlockBreak, ParagraphBreak) + BlockBreak;
                    }

                    case "a":
                    {
                        var href = element.GetAttribute("href");
                        var linkText = content.Trim();
                        if (TryGetWebUrl(href, out var url) && linkText != url && linkText != href)
                            return $"{content} <{url}>";

                        return content;
                    }

                    case "td":
                    case "th":
                        return content + " ";
                }

                if (ParagraphElements.Contains(name))
                    return ParagraphBreak + content + ParagraphBreak;

                return BlockElements.Contains(name) ? BlockBreak + content + BlockBreak : content;
            }

            default:
                return string.Concat(node.ChildNodes.Select(child =>
                    NodeToText(child, depth + 1, 0, cancellationToken)));
        }
    }

    /// <summary>
    ///   Converts deeply nested content to text without recursion. Only line breaks between blocks are kept, not
    ///   formatting such as quote markers or list numbering.
    /// </summary>
    private static string FlattenToText(INode root, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();

        // The second value is true for the marker of where an element ends
        var stack = new Stack<(INode Node, bool End)>();
        stack.Push((root, false));

        var processed = 0;

        while (stack.TryPop(out var entry))
        {
            if (++processed % 1024 == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var (node, end) = entry;
            if (node is IText text)
            {
                builder.Append(WhitespaceRegex().Replace(text.Data, " "));
                continue;
            }

            var name = (node as IElement)?.LocalName;
            string? separator = null;
            if (name != null && ParagraphElements.Contains(name))
            {
                separator = ParagraphBreakText;
            }
            else if (name != null && (BlockElements.Contains(name) || name is "blockquote" or "pre"))
            {
                separator = BlockBreakText;
            }

            if (end)
            {
                builder.Append(separator);
                continue;
            }

            switch (name)
            {
                case not null when SkippedElements.Contains(name):
                    continue;
                case "br":
                    builder.Append('\n');
                    continue;
                case "img":
                    builder.Append(((IElement)node).GetAttribute("alt"));
                    continue;
            }

            builder.Append(separator);
            stack.Push((node, true));

            for (var child = node.LastChild; child != null; child = child.PreviousSibling)
                stack.Push((child, false));
        }

        return builder.ToString();
    }

    private static string CleanHeaderText(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            // Bidirectional overrides could make the text appear different from what it actually is
            builder.Append(char.IsControl(character) || character is '\u061C' or '\u200E' or '\u200F' or
                (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') ?
                ' ' :
                character);
        }

        return WhitespaceRegex().Replace(builder.ToString(), " ").Trim();
    }

    private static string Normalize(string input)
    {
        var text = BreakRunRegex().Replace(input, match =>
        {
            // A block that ends with an explicit line break doesn't start a new line again (same as how browsers
            // show trailing line breaks)
            var previous = match.Index > 0 ? input[match.Index - 1] : '\n';
            var paragraph = match.Value.Contains(ParagraphBreak);

            if (previous != '\n')
                return paragraph ? "\n\n" : "\n";

            if (!paragraph)
                return string.Empty;

            return match.Index > 1 && input[match.Index - 2] != '\n' ? "\n" : string.Empty;
        });

        text = SpaceAroundLineBreakRegex().Replace(text, "\n");
        text = ExtraLineBreaksRegex().Replace(text, "\n\n");
        return text.Trim(' ', '\n');
    }

    [GeneratedRegex("[ \t]*[\uE001\uE002][ \t\uE001\uE002]*")]
    private static partial Regex BreakRunRegex();

    [GeneratedRegex("<(/?)([a-zA-Z][a-zA-Z0-9-]*)[^>]*>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[ \t]*\n[ \t]*")]
    private static partial Regex SpaceAroundLineBreakRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExtraLineBreaksRegex();

    private static bool TryGetWebUrl(string? value, out string url)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme is "https" or "http" &&
            parsed.Host.Length > 0 && parsed.UserInfo.Length == 0)
        {
            url = parsed.AbsoluteUri;
            return true;
        }

        url = string.Empty;
        return false;
    }

    private static bool IsImage(MimeEntity part)
    {
        return part.ContentType.MimeType.ToLowerInvariant() is "image/png" or "image/jpeg" or "image/gif" or
            "image/webp" or "image/avif";
    }

    private static string CreateDataUrl(MimeEntity part, byte[] data)
    {
        return $"data:{part.ContentType.MimeType.ToLowerInvariant()};base64,{Convert.ToBase64String(data)}";
    }

    private static string Wrap(string content, string imageSources)
    {
        return $$"""
                 <!doctype html><html lang="en"><head><meta charset="utf-8">
                 <meta http-equiv="Content-Security-Policy"
                       content="default-src 'none'; img-src {{imageSources}}; style-src 'unsafe-inline';
                                base-uri 'none'; form-action 'none'">
                 <meta name="referrer" content="no-referrer">
                 <style>
                     body { margin: 1rem; color: #212529; background: #fff; font: 1rem/1.45 system-ui, sans-serif;
                            overflow-wrap: anywhere; }
                     img { max-width: 100%; height: auto; }
                     pre { white-space: pre-wrap; }
                     table { max-width: 100%; }
                     blockquote {
                         margin-inline: 0.625rem 0;
                         border-inline-start: 3px solid #1b6ec2;
                         border-radius: 0.25rem;
                         background-color: rgba(27, 110, 194, 0.06);
                         padding: 0.5rem 0.75rem;
                     }
                     blockquote > :first-child { margin-top: 0; }
                     blockquote > :last-child { margin-bottom: 0; }
                 </style>
                 </head><body>{{content}}</body></html>
                 """;
    }
}
