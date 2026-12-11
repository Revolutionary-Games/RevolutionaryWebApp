namespace RevolutionaryWebApp.Shared.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Models.Pages;
using Utilities;

public class MarkdownBbCodeService : IMarkdownBbCodeService
{
    public const string DisabledImageViewerFragment = "#no-full-view";

    private const string ProgressUpdateBannerPath = "/generated/puBanner/";

    private readonly Regex likelyNeedToDoSomething =
        new(@"([/\w+])|(\]\(page:)|iframe", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    // This could sometimes remove a trailing </p> if a forward <p> didn't exist, but hopefully that's rare enough
    // to not need to consider that
    private readonly Regex youtubeMarkdownRegex =
        new(@"(<p>\s*)?\[youtube\]([\w-]+)\[/youtube\](\s*</p>)?", RegexOptions.Compiled);

    private readonly Regex steamMarkdownRegex =
        new(@"(<p>\s*)?\[steam\]([\w]+)\[/steam\](\s*</p>)?", RegexOptions.Compiled);

    private readonly Regex itchMarkdownRegex =
        new(@"(<p>\s*)?\[thriveItch\](\s*</p>)?", RegexOptions.Compiled);

    private readonly Regex centerRegex = new(@"\[(?<end>/)?center\]", RegexOptions.Compiled);

    /// <summary>
    ///   Notice boxes. These need to be in their own paragraph (so that they are not accidentally triggered in code
    ///   examples). The optional content is shown after the fixed notice text.
    /// </summary>
    private readonly Regex noticeRegex =
        new(@"<p>\s*\[notice=(?<type>[a-zA-Z]{1,40})\](?:(?<content>(?:(?!</p>).)*?)\[/notice\])?\s*</p>",
            RegexOptions.Compiled | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

    /// <summary>
    ///   Collapsible sections. The start tag needs to be at the start of a paragraph and the end tag at the end of a
    ///   paragraph. The tags can be in their own paragraphs (allowing block content inside), or share a paragraph
    ///   with content, for example when everything is on a single line or on consecutive lines.
    /// </summary>
    /// <remarks>
    ///   <para>
    ///     The "own" groups are set when the tag is alone in its paragraph. Otherwise, the paragraph continues with
    ///     (or before) other content, and the replacement needs to keep the paragraph element balanced.
    ///   </para>
    /// </remarks>
    private readonly Regex collapseRegex =
        new(@"<p>\s*\[collapse(?:=(?<title>[^\]<\n]{1,150}))?\](?:(?<startOwn>\s*</p>)|\s*(?:<br\s*/?>\s*)?)|" +
            @"(?<end>(?<endOwn><p>\s*)?(?:<br\s*/?>)?\s*\[/collapse\]\s*</p>)",
            RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private readonly IMediaLinkConverter mediaLinkConverter;

    public MarkdownBbCodeService(IMediaLinkConverter mediaLinkConverter)
    {
        this.mediaLinkConverter = mediaLinkConverter;
    }

    public string PreParseContent(string rawContent)
    {
        // If nothing needs to be done, then for efficiency this will just return the original string
        if (!likelyNeedToDoSomething.IsMatch(rawContent))
            return rawContent;

        var result = new StringBuilder(rawContent.Length);

        int startIndex = 0;
        bool hasStart = false;

        void FlushPending(int i)
        {
            if (hasStart)
            {
                result.Append(rawContent.Substring(startIndex, i - startIndex));
                hasStart = false;
            }
        }

        // Custom tags and links inside code are shown as-is
        var codeRegions = CodeRegions.FindInMarkdown(rawContent);
        int nextCodeRegion = 0;
        int rawHtmlCodeEnd = -1;

        for (int i = 0; i < rawContent.Length; ++i)
        {
            while (nextCodeRegion < codeRegions.Count && codeRegions[nextCodeRegion].End <= i)
                ++nextCodeRegion;

            if (nextCodeRegion < codeRegions.Count && codeRegions[nextCodeRegion].Start <= i)
            {
                var region = codeRegions[nextCodeRegion];

                if (!region.RawHtml)
                {
                    // Markdown code is fully escaped by Markdig, so it can be copied without any processing
                    if (!hasStart)
                    {
                        hasStart = true;
                        startIndex = i;
                    }

                    i = region.End - 1;
                    continue;
                }

                // Raw HTML code elements still need the iframe protection below
                rawHtmlCodeEnd = region.End;
            }

            bool inCode = i < rawHtmlCodeEnd;

            if (rawContent[i] == '[' && !inCode)
            {
                // Clear pending text to not cause issues when a tag is actually detected and processed
                FlushPending(i);

                if (TryHandleCustomTag(rawContent, ref i, result))
                    continue;
            }

            if (rawContent[i] == '<')
            {
                // Disallow iframes
                if (IsMatch(rawContent, i + 1, "iframe"))
                {
                    FlushPending(i);
                    result.Append("&lt;iframe&gt;");
                    i += 7;
                    continue;
                }

                if (IsMatch(rawContent, i + 1, "/iframe"))
                {
                    FlushPending(i);
                    result.Append("&lt;/iframe&gt;");
                    i += 8;
                    continue;
                }
            }

            // Only the iframe protection above applies inside code
            if (!inCode && rawContent[i] == '!' && IsMatch(rawContent, i, "!["))
            {
                // Handle currently pending text
                FlushPending(i);

                var image = MediaLinkParser.ParseMarkdownImageAt(rawContent, i);
                if (image != null)
                {
                    if (image.Width > 0 || image.Height > 0)
                    {
                        // Keep the dimensions in the destination until Markdig exposes the image node.
                        result.Append(rawContent, i, image.Length);
                    }
                    else
                    {
                        InsertImage(result, TranslateMediaImage(image), image.AltText!, image.Title);
                    }

                    // Skip input until the end of the replaced image
                    i += image.Length - 1;
                    continue;
                }
            }
            else if (!inCode && rawContent[i] == '(' && i > 0 && rawContent[i - 1] == ']')
            {
                if (IsMatch(rawContent, i + 1, "page:"))
                {
                    FlushPending(i);

                    result.Append('(');

                    // Add the link prefix
                    result.Append(mediaLinkConverter.GetInternalPageLinkPrefix());
                    result.Append('/');

                    // And then let the normal character copying handle the actual link content but skipping the data
                    // we handled already, which is length of ```(page:```
                    i += 6 - 1;
                    continue;
                }
            }

            if (!hasStart)
            {
                hasStart = true;
                startIndex = i;
            }
        }

        if (hasStart)
        {
            result.Append(rawContent.Substring(startIndex));
        }

        return result.ToString();
    }

    public void ProcessParsedContent(MarkdownDocument document)
    {
        var bannerUrlPrefix = mediaLinkConverter.GetGeneratedAndProxyImagePrefix() + ProgressUpdateBannerPath;

        foreach (var image in document.Descendants<LinkInline>())
        {
            if (!image.IsImage || image.Url == null)
                continue;

            if (image.Url.StartsWith(MediaLinkParser.Prefix, StringComparison.Ordinal) &&
                MediaLinkParser.ParseDestination(image.Url) is { } media)
            {
                image.Url = TranslateMediaImage(media);
                ApplyImageDimensions(image, media.Width, media.Height);
            }
            else if (image.Url.StartsWith(bannerUrlPrefix, StringComparison.Ordinal) &&
                     DateOnly.TryParseExact(image.Url.AsSpan(bannerUrlPrefix.Length), "yyyy-MM-dd",
                         CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                ApplyImageDimensions(image, AppInfo.ProgressUpdateBannerWidth, AppInfo.ProgressUpdateBannerHeight);
            }
        }
    }

    public string PostProcessContent(string html)
    {
        // All the handled tags start with a bracket. Tags inside code (examples) are never converted.
        if (!html.Contains('['))
            return html;

        html = ReplaceOutsideCode(html, youtubeMarkdownRegex, match =>
        {
            var videoId = match.Groups[2].Value;

            // ReSharper disable once CommentTypo
            // The video is invalid if it has dots in the name or `youtu.be`
            // Resharper disable once StringLiteralTypo
            if (videoId.Contains('.') || videoId.Contains("youtu.be") || videoId.Contains("http") ||
                videoId.Contains("youtube"))
            {
                return null;
            }

            return GenerateYoutubeEmbedCode(videoId);
        });

        // Centering tags
        html = ReplaceOutsideCode(html, centerRegex,
            match => match.Groups["end"].Success ? "</span></span>" : "<span class=\"center\"><span>");

        // Notice boxes
        html = ReplaceOutsideCode(html, noticeRegex,
            match => ContentNotices.Render(match.Groups["type"].Value, match.Groups["content"].Value));

        // Collapsible sections
        html = ReplaceCollapsibleSections(html);

        // Handle Steam widgets
        html = ReplaceOutsideCode(html, steamMarkdownRegex,
            match => $"<iframe src=\"https://store.steampowered.com/widget/{match.Groups[2].Value}/?" +
                "utm_source=homepage&utm_campaign=mycampaign\" width=\"500\" height=\"200\"></iframe>");

        // Handle itch.io widgets
        // As this has quite many customized parts, for now only Thrive can be referred to like this
        return ReplaceOutsideCode(html, itchMarkdownRegex,
            _ => "<iframe frameborder=\"0\" src=\"https://itch.io/embed/1217889\" width=\"552\" height=\"167\">" +
                "<a href=\"https://revolutionarygames.itch.io/thrive\">" +
                "Thrive by Revolutionary Games Studio</a></iframe>");
    }

    /// <summary>
    ///   Replaces regex matches in HTML except ones that start inside code
    /// </summary>
    /// <param name="html">The HTML to process</param>
    /// <param name="regex">What to replace</param>
    /// <param name="replacement">Generates the replacement, null leaves the match unchanged</param>
    /// <returns>The processed HTML</returns>
    private static string ReplaceOutsideCode(string html, Regex regex, Func<Match, string?> replacement)
    {
        var matches = regex.Matches(html);
        if (matches.Count < 1)
            return html;

        var code = CodeRegions.FindInHtml(html);
        StringBuilder? result = null;
        int position = 0;

        foreach (Match match in matches)
        {
            if (CodeRegions.Contains(code, match.Index))
                continue;

            var text = replacement(match);
            if (text == null)
                continue;

            result ??= new StringBuilder(html.Length);
            result.Append(html, position, match.Index - position).Append(text);
            position = match.Index + match.Length;
        }

        if (result == null)
            return html;

        result.Append(html, position, html.Length - position);
        return result.ToString();
    }

    private static string CollapsibleStart(string? title)
    {
        return "<details class=\"collapsible-section\"><summary>" +
            (string.IsNullOrWhiteSpace(title) ? "Show more" : title.Trim()) + "</summary>";
    }

    private static bool IsMatch(string input, int index, string pattern)
    {
        if (pattern.Length == 0)
            throw new ArgumentException("Pattern shouldn't be empty", nameof(pattern));

        // If possibly cannot be a match here, then fail
        if (input.Length < index + pattern.Length)
            return false;

        for (int i = index; i < input.Length; ++i)
        {
            var patternIndex = i - index;

            if (patternIndex >= pattern.Length)
                break;

            if (input[i] != pattern[patternIndex])
                return false;
        }

        return true;
    }

    private static void InsertImage(StringBuilder stringBuilder, string url, string altText, string? comment = null)
    {
        stringBuilder.Append("![");
        stringBuilder.Append(altText);
        stringBuilder.Append("](");
        stringBuilder.Append(url);

        if (comment != null)
        {
            if (!comment.StartsWith(' '))
                stringBuilder.Append(' ');

            stringBuilder.Append(comment);
        }

        stringBuilder.Append(')');
    }

    private static void ApplyImageDimensions(LinkInline image, int width, int height)
    {
        if (width <= 0 && height <= 0)
            return;

        var attributes = image.GetAttributes();
        if (width > 0)
            attributes.AddPropertyIfNotExist("width", width.ToString(CultureInfo.InvariantCulture));

        if (height > 0)
            attributes.AddPropertyIfNotExist("height", height.ToString(CultureInfo.InvariantCulture));

        attributes.AddPropertyIfNotExist("style",
            width > 0 && height > 0 ? "max-width:100%;height:auto" : "max-width:100%");
    }

    /// <summary>
    ///   Converts the matching pairs of collapse tags to collapsible elements. Unmatched tags are left as-is.
    /// </summary>
    private string ReplaceCollapsibleSections(string html)
    {
        var matches = collapseRegex.Matches(html);
        if (matches.Count < 1)
            return html;

        var code = CodeRegions.FindInHtml(html);
        var openTags = new Stack<Match>();
        var replacements = new List<(Match Match, string Replacement)>();

        foreach (Match match in matches)
        {
            if (CodeRegions.Contains(code, match.Index))
                continue;

            if (!match.Groups["end"].Success)
            {
                openTags.Push(match);
                continue;
            }

            if (openTags.Count < 1)
                continue;

            var start = openTags.Pop();

            // When a tag shares its paragraph with content, the paragraph element is kept around that content
            var startReplacement = CollapsibleStart(start.Groups["title"].Value);
            if (!start.Groups["startOwn"].Success)
                startReplacement += "<p>";

            replacements.Add((start, startReplacement));
            replacements.Add((match, match.Groups["endOwn"].Success ? "</details>" : "</p></details>"));
        }

        if (replacements.Count < 1)
            return html;

        replacements.Sort((a, b) => a.Match.Index.CompareTo(b.Match.Index));

        var result = new StringBuilder(html.Length + replacements.Count * 30);
        int position = 0;
        foreach (var (match, replacement) in replacements)
        {
            result.Append(html, position, match.Index - position);
            result.Append(replacement);
            position = match.Index + match.Length;
        }

        result.Append(html, position, html.Length - position);
        return result.ToString();
    }

    private string TranslateMediaImage(MediaLink image)
    {
        var url = mediaLinkConverter.TranslateImageLink(image.Extension, image.GlobalId, MediaFileSize.FitPage);
        return image.AllowFullSize ? url : url + DisabledImageViewerFragment;
    }

    private string GenerateYoutubeEmbedCode(string videoId)
    {
        var prefix = mediaLinkConverter.GetGeneratedAndProxyImagePrefix();

        return $"""
                <div class="youtube-placeholder" data-video-id="{videoId}">
                    <div class="thumbnail-container">
                        <img class="youtube-thumbnail" alt="YouTube Video Thumbnail" 
                            src="{prefix}/imageProxy/youtubeThumbnail/{videoId}"/>
                        <div class="play-button-overlay">
                            <div class="css-play-button"></div>
                        </div>
                    </div>
                    <div class="youtube-controls">
                        <div class="controls-row">
                            Viewing embedded videos on this page uses YouTube cookies.
                            You accept these third-party and tracking cookies by clicking play.
                        </div>
                        <div class="controls-row">
                            <a class="youtube-btn open-youtube" href="https://www.youtube.com/watch?v={videoId}" 
                                target="_blank">View on YouTube</a>
                            <button class="youtube-btn accept-cookies">Always Accept YouTube Cookies</button>
                        </div>
                    </div>
                    <div class="youtube-embed-container" style="display: none;"></div>
                </div><div class="youtube-placeholder-below"></div>
                """;
    }

    /// <summary>
    ///   Check if currently at a custom tag and if, so process it
    /// </summary>
    /// <returns>True if a custom tag was processed</returns>
    private bool TryHandleCustomTag(string rawContent, ref int i, StringBuilder result)
    {
        bool insideCustomTag = false;
        string? customTagName = null;

        // Outer already checks if '[' is current character so skip that one
        int j = i + 1;
        for (; j < rawContent.Length; ++j)
        {
            // Check if this is the start of a custom tag
            // By detecting when the tag name ends and checking the name
            if (rawContent[j] is not (']' or ' '))
                continue;

            // End of custom tag start. Check if the name is valid
            customTagName = rawContent.Substring(i + 1, j - i - 1);

            switch (customTagName)
            {
                case "puImage":
                {
                    // This doesn't take parameters
                    if (rawContent[j] != ']')
                        return false;

                    break;
                }

                default:
                    return false;
            }

            // We found a valid tag start
            insideCustomTag = true;
            break;
        }

        if (!insideCustomTag)
            return false;

        int startOfTagContent = j + 1;

        for (j = startOfTagContent; j < rawContent.Length; ++j)
        {
            // Check for the end of the tag
            // For now nested tags are not allowed, so we don't need a tag stack
            if (rawContent[j] != '[' || j + 1 >= rawContent.Length || rawContent[j + 1] != '/')
                continue;

            // End of custom tag
            int endOfTagData = j - 1;

            // Skip characters until the end of this tag
            while (j < rawContent.Length && rawContent[j] != ']')
            {
                ++j;
            }

            if (j >= rawContent.Length || rawContent[j] != ']')
            {
                // Failed to parse right at the end
                return false;
            }

            // Ensure the end of the tag matches the start
            // Skip the starting slash when comparing (this makes the numbers be 3 instead of 2 here)
            var endTag = rawContent.Substring(endOfTagData + 3, j - endOfTagData - 3);

            if (endTag != customTagName)
            {
                // Failed to match end tag
                return false;
            }

            if (startOfTagContent <= endOfTagData)
            {
                // Handle custom tag data
                switch (customTagName)
                {
                    case "puImage":
                    {
                        var date = rawContent.Substring(startOfTagContent, endOfTagData - startOfTagContent + 1);

                        // Do a simple format check before converting
                        if (date.IndexOf('-') == -1 || date.IndexOf(']') != -1 || date.Length > 20)
                            return false;

                        result.Append($"![Progress Update Banner {date}]" +
                            $"({mediaLinkConverter.GetGeneratedAndProxyImagePrefix()}" +
                            $"{ProgressUpdateBannerPath}{date})");
                        break;
                    }

                    default:
                        throw new Exception("Logic error in parsing (unimplemented custom tag)");
                }
            }
            else
            {
                // Tag without content
                switch (customTagName)
                {
                    case "puBanner":
                        // Not valid without content
                        return false;
                }

                // TODO: remove when tags are added that support no content
                return false;
            }

            // Successfully processed a custom tag, adjust 'i' so that the outer caller will resume correctly
            i = j;
            return true;
        }

        // Wasn't a valid custom tag
        return false;
    }
}
