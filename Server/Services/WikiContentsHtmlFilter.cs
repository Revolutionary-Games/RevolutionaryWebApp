namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

internal sealed class WikiContentsHtmlFilter : IPageHtmlFilter
{
    public bool WantsToProcess(string html, PageHtmlContext context)
    {
        return context.IsWiki && context.RenderHeadingAnchors;
    }

    public ValueTask<bool> Process(IHtmlElement body, PageHtmlContext context)
    {
        var document = body.Owner!;
        var sections = body.QuerySelectorAll("h1[id], h2[id], h3[id], h4[id], h5[id], h6[id]");
        var list = document.CreateElement("ul");
        var levels = new Stack<(int Level, IElement List)>();
        IElement? firstSection = null;

        foreach (var section in sections)
        {
            var title = section.TextContent.Trim();
            if (title.Length == 0 || section.Closest(".wiki-infobox, .wiki-float-right") != null)
                continue;

            firstSection ??= section;
            var level = section.LocalName[1] - '0';
            while (levels.Count > 0 && levels.Peek().Level > level)
                levels.Pop();

            if (levels.Count == 0)
            {
                levels.Push((level, list));
            }
            else if (levels.Peek().Level < level)
            {
                var subList = document.CreateElement("ul");
                levels.Peek().List.LastElementChild!.AppendChild(subList);
                levels.Push((level, subList));
            }

            var item = document.CreateElement("li");
            var link = document.CreateElement("a");
            link.SetAttribute("href", "#" + Uri.EscapeDataString(section.Id!));
            link.TextContent = title;
            item.AppendChild(link);
            levels.Peek().List.AppendChild(item);
        }

        if (firstSection == null)
            return ValueTask.FromResult(false);

        var toc = document.CreateElement("nav");
        toc.ClassName = "wiki-contents";
        toc.SetAttribute("aria-label", "Contents");
        var details = document.CreateElement("details");
        details.SetAttribute("open", string.Empty);
        var titleElement = document.CreateElement("summary");
        titleElement.TextContent = "Contents";
        details.AppendChild(titleElement);
        details.AppendChild(list);
        toc.AppendChild(details);

        // Put the contents after the lead, immediately before the first section.
        while (firstSection.ParentElement is { } parent && parent != body)
            firstSection = parent;

        body.InsertBefore(toc, firstSection);
        return ValueTask.FromResult(true);
    }
}
