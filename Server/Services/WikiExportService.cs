namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Models.Pages;
using Shared.Models.Pages;
using static Shared.Models.Pages.ThriveopediaExport;

/// <summary>
///   Converts the public wiki categories and articles into the Thriveopedia export format used by the game
/// </summary>
public sealed partial class WikiExportService(WikiContentService content)
{
    private const string ScriptSourceCharacters = "0123456789+-=()";
    private const string Subscripts = "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎";
    private const string Superscripts = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾";

    /// <summary>
    ///   Exports the given wiki content. Links to wiki pages that don't exist are removed and reported as warnings.
    /// </summary>
    public ThriveopediaExport Export(IReadOnlyList<WikiCategory> categories, IReadOnlyList<VersionedPage> articles,
        WikiLinkTargets linkTargets)
    {
        var categoriesById = categories.ToDictionary(c => c.Id);
        var namesByUrl = new Dictionary<string, string>(StringComparer.Ordinal);
        var rootPages = new Dictionary<ThriveopediaSection, SourceArticle>();
        var pagesBySection = new Dictionary<ThriveopediaSection, List<SourceArticle>>();
        var internalNames = new HashSet<string>(StringComparer.Ordinal);
        var english = new Dictionary<string, string>(StringComparer.Ordinal);
        var warnings = new List<string>();

        foreach (var category in categories)
        {
            if (category.ThriveopediaSection is not { } section)
                continue;

            var url = content.PublicBase + WikiRoutes.Category(category.Permalink);
            var name = section + "Root";
            namesByUrl.Add(url, name);
            internalNames.Add(name);
            rootPages.Add(section, new SourceArticle(category.Name, name, Key(section.ToString()) + "_ROOT", url,
                content.Render(category.Introduction ?? string.Empty), category.ThriveopediaStages));
            pagesBySection.Add(section, []);
        }

        foreach (var article in articles)
        {
            if (article.WikiWebOnly || article.Visibility != PageVisibility.Public || article.Deleted ||
                article.Type != PageType.WikiPage || article.Permalink == null ||
                FindSection(categoriesById, article.WikiCategoryId) is not { } section)
            {
                continue;
            }

            var url = content.PublicBase + WikiRoutes.Article(article.Permalink);
            var html = content.Render(article.LatestContent);
            using var document = new HtmlParser().ParseDocument(html);
            var internalName = article.ThriveopediaInternalName ?? FindInternalName(document.Body!) ??
                InvalidInternalName().Replace(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(article.Title),
                    string.Empty);
            if (!WikiRoutes.IsValidSlug(internalName) || !internalNames.Add(internalName))
            {
                throw new InvalidOperationException(
                    $"Set a valid, unique Thriveopedia internal name for {article.Title}");
            }

            namesByUrl.Add(url, internalName);
            pagesBySection[section].Add(new SourceArticle(article.Title, internalName, Key(article.Title), url, html,
                article.ThriveopediaStages, article.ThriveopediaNotice));
        }

        Func<Uri, string?> findMissing = url => content.FindMissingLinkTarget(url, linkTargets);

        Page? Root(ThriveopediaSection section)
        {
            return rootPages.TryGetValue(section, out var root) ?
                ConvertPage(root, namesByUrl, english, findMissing, warnings) :
                null;
        }

        IReadOnlyList<Page> Pages(ThriveopediaSection section)
        {
            return pagesBySection.TryGetValue(section, out var pages) ?
                pages.Select(page => ConvertPage(page, namesByUrl, english, findMissing, warnings)).ToList() : [];
        }

        var wiki = new GameWiki(Root(ThriveopediaSection.Organelles), Pages(ThriveopediaSection.Organelles),
            Root(ThriveopediaSection.Stages), Pages(ThriveopediaSection.Stages),
            Root(ThriveopediaSection.Mechanics), Pages(ThriveopediaSection.Mechanics),
            Root(ThriveopediaSection.Development), Pages(ThriveopediaSection.Development));
        return new ThriveopediaExport(wiki, english, warnings);
    }

    private static Page ConvertPage(SourceArticle article, Dictionary<string, string> namesByUrl,
        Dictionary<string, string> english, Func<Uri, string?> findMissingTarget, List<string> warnings)
    {
        var links = new LinkContext(new Uri(article.Url), namesByUrl, findMissingTarget, article.Title, warnings);

        using var document = new HtmlParser().ParseDocument(article.Html);
        var body = document.Body!;
        var fields = new List<InfoboxField>();
        foreach (var row in body.QuerySelectorAll(".wiki-infobox tbody > tr"))
        {
            if (row.Children.Length != 2)
                continue;

            var label = row.Children[0].TextContent.Trim();
            if (label.Equals("Internal Name", StringComparison.OrdinalIgnoreCase))
                continue;

            var value = row.Children[1].TextContent.Trim();
            if (value.Length == 0)
                value = row.Children[1].QuerySelector("img")?.GetAttribute("alt") ?? string.Empty;

            if (value.Length == 0)
                continue;

            var key = Store(english, "INFO_BOX_" + Key(label), label);
            var translatedValue = NumericField().IsMatch(value) ?
                value :
                Store(english, "WIKI_" + InfoboxValueKey(value), value);
            fields.Add(new InfoboxField(key, translatedValue));
        }

        var pageName = Store(english, "WIKI_PAGE_" + article.TranslationId, article.Title);
        var sections = new List<Section>();
        var blocks = new List<string>();
        string? heading = null;

        void FinishSection()
        {
            if (blocks.Count == 0 && heading != null)
                return;

            var sectionId = heading != null ? Key(heading) : "INTRO";
            var text = blocks.Count > 0 ? string.Join("\n\n", blocks) : EscapeText(article.Title);
            sections.Add(new Section(heading != null ? Store(english, "WIKI_HEADING_" + sectionId, heading) : null,
                Store(english, $"WIKI_{article.TranslationId}_{sectionId}", text, distinct: true)));
            blocks.Clear();
        }

        foreach (var child in body.Children)
        {
            if (child.ClassList.Contains("wiki-infobox") || child.ClassList.Contains("wiki-float-right"))
                continue;

            if (child.LocalName is "h1" or "h2")
            {
                if (blocks.Count > 0)
                    FinishSection();

                heading = child.TextContent.Trim();
            }
            else
            {
                var block = ConvertNode(child, links).Trim();
                if (block.Length > 0)
                    blocks.Add(block);
            }
        }

        if (blocks.Count > 0 || sections.Count == 0)
        {
            if (blocks.Count == 0)
                heading = null;

            FinishSection();
        }

        var stageValues = article.Stages == ThriveopediaStages.Unrestricted ? null :
            Enumerable.Range(0, 9).Where(i => (article.Stages & (ThriveopediaStages)(1 << i)) != 0).ToArray();
        var notice = article.Notice == ThriveopediaNotice.None ? null : article.Notice + "Notice";
        return new Page(pageName, article.InternalName, article.Url, sections, fields, notice, stageValues);
    }

    private static string ConvertNode(INode node, LinkContext links)
    {
        if (node is IText text)
            return EscapeText(text.TextContent);

        if (node is not IElement element || element.LocalName is "script" or "style" or "iframe")
            return string.Empty;

        if (element.GetAttribute("data-wiki-compound") is { } compound && WikiRoutes.IsValidSlug(compound))
        {
            var label = EscapeText(element.GetAttribute("data-wiki-label") ?? string.Empty);
            return $"[thrive:compound type=\"{compound}\"]{label}[/thrive:compound]";
        }

        if (element.GetAttribute("data-wiki-icon") is { } icon && WikiRoutes.IsValidSlug(icon))
            return $"[thrive:icon]{icon}[/thrive:icon]";

        if (element.LocalName == "ol")
        {
            // Ordered lists must stay together to keep the numbering
            var items = element.Children.Where(li => li.LocalName == "li")
                .Select(li => ConvertNode(li, links).Trim());
            return $"[ol]{string.Join('\n', items)}[/ol]";
        }

        if (element.LocalName == "ul")
            return ConvertUnorderedList(element, links);

        if (element.LocalName == "tr")
        {
            return string.Join(" · ", element.Children.Select(child => ConvertNode(child, links))) +
                "\n";
        }

        var children = string.Concat(element.ChildNodes.Select(child =>
            (element.LocalName == "li" && child is IElement { LocalName: "ul" or "ol" } ? "\n" : string.Empty) +
            ConvertNode(child, links)));
        switch (element.LocalName)
        {
            case "h3":
                return $"[b][u]{children}[/u][/b]";
            case "b" or "strong" or "h4" or "h5" or "h6":
                return $"[b]{children}[/b]";
            case "i" or "em":
                return $"[i]{children}[/i]";
            case "code":
                return $"[code]{children}[/code]";
            case "sub":
                return ToScriptCharacters(children, Subscripts);
            case "sup":
                return ToScriptCharacters(children, Superscripts);
            case "br":
                return "\n";
            case "summary":
                return $"[b]{children}[/b]\n";
            case "a":
                return ConvertLink(element.GetAttribute("href"), children, links);
            case "img":
                return ConvertLink(element.GetAttribute("src"), EscapeText(element.GetAttribute("alt") ?? "Image"),
                    links);
            default:
                return children;
        }
    }

    /// <summary>
    ///   Converts an unordered list in the old wiki export format. Loose lists (items separated by blank lines in
    ///   markdown) are written as one list per item. Nested lists are not supported by the game, so the outer list is
    ///   closed before a nested list, which is written as its own list, and then the outer list continues as a new
    ///   list.
    /// </summary>
    private static string ConvertUnorderedList(IElement list, LinkContext links)
    {
        var listItems = list.Children.Where(li => li.LocalName == "li").ToList();
        var loose = listItems.Any(li => li.Children.Any(c => c.LocalName == "p"));

        var blocks = new List<string>();
        var pendingItems = new List<string>();

        void FlushItems()
        {
            if (pendingItems.Count == 0)
                return;

            blocks.Add($"[ul]{string.Join('\n', pendingItems)}[/ul]");
            pendingItems.Clear();
        }

        foreach (var item in listItems)
        {
            var text = string.Concat(item.ChildNodes.Where(c => c is not IElement { LocalName: "ul" or "ol" })
                .Select(c => ConvertNode(c, links))).Trim();

            if (text.Length > 0)
                pendingItems.Add(text);

            if (loose)
                FlushItems();

            foreach (var nested in item.Children.Where(c => c.LocalName is "ul" or "ol"))
            {
                FlushItems();

                var nestedText = ConvertNode(nested, links).Trim();
                if (nestedText.Length > 0)
                    blocks.Add(nestedText);
            }
        }

        FlushItems();
        return string.Join("\n\n", blocks);
    }

    private static string ConvertLink(string? target, string label, LinkContext links)
    {
        if (target == null || target.StartsWith('#') || !Uri.TryCreate(links.BaseUri, target, out var url) ||
            url.Scheme is not ("http" or "https"))
        {
            return label;
        }

        if (links.NamesByUrl.TryGetValue(url.GetLeftPart(UriPartial.Path), out var name))
            return $"[color=#3796e1][url=thriveopedia:{name}]{label}[/url][/color]";

        // Links to wiki pages that don't exist would be broken in the game as well, so only the text is kept
        if (links.FindMissingTarget(url) is { } missing)
        {
            var warning = $"Removed link to missing wiki page \"{missing}\" from \"{links.PageTitle}\"";
            if (!links.Warnings.Contains(warning))
                links.Warnings.Add(warning);

            return label;
        }

        // Keep the same external link scope as Thrive's wiki updater.
        if (url.Host.EndsWith(".wikipedia.org", StringComparison.OrdinalIgnoreCase) ||
            url.Host.EndsWith(".revolutionarygamesstudio.com", StringComparison.OrdinalIgnoreCase) ||
            url.Host.Equals(links.BaseUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            var escaped = url.AbsoluteUri.Replace("[", "%5B").Replace("]", "%5D");
            return $"[color=#3796e1][url={escaped}]{label}[/url][/color]";
        }

        return label;
    }

    private static ThriveopediaSection? FindSection(Dictionary<long, WikiCategory> categories, long? categoryId)
    {
        var visited = new HashSet<long>();
        while (categoryId is { } id && visited.Add(id) && categories.TryGetValue(id, out var category))
        {
            if (category.ThriveopediaSection.HasValue)
                return category.ThriveopediaSection;

            categoryId = category.ParentId;
        }

        return null;
    }

    private static string? FindInternalName(IElement body)
    {
        foreach (var row in body.QuerySelectorAll(".wiki-infobox tbody > tr"))
        {
            if (row.Children.Length == 2 &&
                row.Children[0].TextContent.Trim().Equals("Internal Name", StringComparison.OrdinalIgnoreCase))
            {
                return row.Children[1].TextContent.Trim();
            }
        }

        return null;
    }

    private static string Store(Dictionary<string, string> source, string key, string value, bool distinct = false)
    {
        var candidate = key;
        for (int i = 2; source.TryGetValue(candidate, out var previous); ++i)
        {
            if (!distinct && previous == value)
                return candidate;

            candidate = FormattableString.Invariant($"{key}_{i}");
        }

        source.Add(candidate, value);
        return candidate;
    }

    private static string Key(string source)
    {
        return InvalidKeyCharacters().Replace(source.ToUpperInvariant(), "_").Trim('_');
    }

    /// <summary>
    ///   Creates a key for an infobox value. Commas and opening brackets are spelled out to keep the keys
    ///   compatible with the ones generated by the previous wiki export tool (for example "8 (16)" becomes
    ///   "8_BRACKET_16").
    /// </summary>
    private static string InfoboxValueKey(string value)
    {
        return Key(value.Replace(",", " COMMA ").Replace("(", " BRACKET "));
    }

    /// <summary>
    ///   Converts text to Unicode subscript or superscript characters as Godot's RichTextLabel doesn't support
    ///   sub or sup tags (for example "CO<sub>2</sub>" becomes "CO₂"). Text that can't be fully converted is
    ///   kept as is.
    /// </summary>
    private static string ToScriptCharacters(string text, string characters)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            var index = ScriptSourceCharacters.IndexOf(character == '\u2212' ? '-' : character);
            if (index < 0)
                return text;

            result.Append(characters[index]);
        }

        return result.ToString();
    }

    private static string EscapeText(string source)
    {
        return source.Replace("[", "\u0001").Replace("]", "[rb]").Replace("\u0001", "[lb]");
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidKeyCharacters();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}_\-]", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidInternalName();

    [GeneratedRegex(@"\A[\d,. \-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumericField();

    private sealed record SourceArticle(string Title, string InternalName, string TranslationId, string Url,
        string Html, ThriveopediaStages Stages, ThriveopediaNotice Notice = ThriveopediaNotice.None);

    private sealed record LinkContext(Uri BaseUri, Dictionary<string, string> NamesByUrl,
        Func<Uri, string?> FindMissingTarget, string PageTitle, List<string> Warnings);
}
