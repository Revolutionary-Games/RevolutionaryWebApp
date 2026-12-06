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

    // Private use characters for converting HTML to plain text. Preserved spaces keep preformatted blocks from
    // being collapsed. Block and paragraph breaks are converted to line breaks only once all the text is known so
    // that adjacent blocks don't create extra empty lines.
    private const char PreservedSpace = '\uE000';
    private const char BlockBreak = '\uE001';
    private const char ParagraphBreak = '\uE002';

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

    private static readonly HashSet<string> SkippedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "head", "noscript", "script", "style", "template", "title",
    };

    public static async Task<MailboxHtmlPreviewDTO> Render(MimeMessage message, bool loadImages,
        CancellationToken cancellationToken)
    {
        var html = MailboxMime.LimitPreview(message.HtmlBody) ?? string.Empty;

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
    public static MailboxReplyQuoteDTO CreateReplyQuote(MimeMessage original)
    {
        var from = original.From.Count > 0 ? original.From.ToString() : "the sender";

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

        var originalText = MailboxMime.LimitPreview(original.TextBody);
        if (string.IsNullOrWhiteSpace(originalText) && hasHtml)
            originalText = ToPlainText(originalHtml!);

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
        if (hasHtml)
        {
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
    public static string ToPlainText(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        var root = (INode?)document.Body ?? document;

        return Normalize(NodeToText(root)).Replace(PreservedSpace, ' ');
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

    private static string QuoteLines(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');

        // Already quoted lines are quoted again without a space to keep the nested quote markers together
        return string.Join('\n', lines.Select(line => line.Length == 0 ? ">" :
            line.StartsWith('>') ? ">" + line : "> " + line));
    }

    private static string NodeToText(INode node)
    {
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

                var content = string.Concat(element.ChildNodes.Select(NodeToText));

                switch (name)
                {
                    case "blockquote":
                        return BlockBreak + QuoteLines(Normalize(content)) + BlockBreak;
                    case "li":
                    {
                        var marker = "- ";
                        if (element.ParentElement?.LocalName == "ol")
                        {
                            var index = element.ParentElement.Children.Where(child => child.LocalName == "li")
                                .ToList().IndexOf(element);
                            marker = $"{index + 1}. ";
                        }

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
                return string.Concat(node.ChildNodes.Select(NodeToText));
        }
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
