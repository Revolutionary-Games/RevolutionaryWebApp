namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Configuration;
using Shared.Models.Pages;
using Shared.Services;
using Utilities;

/// <summary>
///   Renders wiki markdown to HTML and extracts searchable text, and provides the configured wiki base URLs
/// </summary>
public sealed partial class WikiContentService
{
    private const int MaxIndexedCharacters = 100_000;

    private static readonly ThriveopediaStages AllStages = Enum.GetValues<ThriveopediaStages>()
        .Aggregate(ThriveopediaStages.Unrestricted, (all, value) => all | value);

    private readonly MarkdownService markdown;
    private readonly WikiMarkdownOptions options;

    public WikiContentService(MarkdownService markdown, IConfiguration configuration)
    {
        this.markdown = markdown;
        var appBase = configuration.GetBaseUrl();
        CDNBase = configuration.GetWikiCDNBaseUrl();
        PublicBase = (CDNBase ?? new Uri(appBase, "wiki/")).AbsoluteUri;
        PrivateBase = new Uri(appBase, "private/wiki/").AbsoluteUri;
        EditorBase = new Uri(appBase, "edit/wiki/").AbsoluteUri;
        AssetBase = configuration.GetCDNPrefixWWW();
        if (AssetBase.Length == 0)
            AssetBase = appBase.AbsoluteUri.TrimEnd('/');

        var icons = new Dictionary<(string, string), string>();
        foreach (var type in new[] { "compound", "icon" })
        {
            foreach (var icon in configuration.GetSection($"Wiki:Icons:{type}").GetChildren())
            {
                if (Uri.TryCreate(appBase, icon.Value, out var uri) && uri.Scheme is "https" or "http" &&
                    uri.Fragment.Length == 0 && uri.UserInfo.Length == 0)
                {
                    icons[(type, icon.Key)] = uri.AbsoluteUri;
                }
            }
        }

        options = new WikiMarkdownOptions(PublicBase, PrivateBase, AssetBase,
            (type, name) => icons.GetValueOrDefault((type, name)));
    }

    public Uri? CDNBase { get; }
    public string PublicBase { get; }
    public string PrivateBase { get; }
    public string EditorBase { get; }
    public string AssetBase { get; }

    public static bool ValidStages(ThriveopediaStages stages)
    {
        return (stages & ~AllStages) == ThriveopediaStages.Unrestricted;
    }

    public string Render(string source)
    {
        return markdown.MarkdownToHtmlForWiki(source, options);
    }

    public string GetSearchText(string source)
    {
        using var document = new HtmlParser().ParseDocument(Render(source));
        var blocks = document.Body!.QuerySelectorAll("p, h1, h2, h3, h4, h5, h6, li, th, td, figcaption");

        // Infobox fields are put last so that they are searchable but search result snippets prefer the article
        // prose (otherwise for example the organelle internal name field would start the snippet)
        const string infoBoxSelector = "aside." + WikiInfoBox.RenderedClass;
        var orderedBlocks = blocks.Where(b => b.Closest(infoBoxSelector) == null)
            .Concat(blocks.Where(b => b.Closest(infoBoxSelector) != null)).Select(b => b.TextContent);

        var plainText = string.Join(' ', blocks.Length > 0 ? orderedBlocks : [document.Body.TextContent]);
        plainText = Whitespace().Replace(plainText, " ").Trim();
        return plainText.Length > MaxIndexedCharacters ? plainText[..MaxIndexedCharacters] : plainText;
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
