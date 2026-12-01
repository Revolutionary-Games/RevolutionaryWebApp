namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using MimeKit;
using Shared.Models;

/// <summary>
///   Produces a document for an opaque-origin iframe. Only the generated stylesheet is kept,
///   and remote resources are limited to image URLs after the user opts in.
/// </summary>
public static class MailboxHtml
{
    private const int MaxPreviewImageBytes = 2 * 1024 * 1024;
    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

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
