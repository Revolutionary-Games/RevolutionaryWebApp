namespace RevolutionaryWebApp.Shared.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Models.Pages;

internal static class WikiMarkup
{
    private const string FloatClass = "wiki-float-right";
    private const string CaptionClass = "wiki-caption";

    private static readonly Dictionary<string, (string Label, string File)> Compounds = new(StringComparer.Ordinal)
    {
        ["atp"] = ("ATP", "ATP.svg"),
        ["ammonia"] = ("Ammonia", "Ammonia.svg"),
        ["phosphates"] = ("Phosphates", "Phosphates.svg"),
        ["hydrogensulfide"] = ("Hydrogen Sulfide", "HydrogenSulfide.svg"),
        ["glucose"] = ("Glucose", "Glucose.svg"),
        ["oxytoxy"] = ("Oxytoxy", "Oxytoxy.svg"),
        ["mucilage"] = ("Mucilage", "Mucilage.svg"),
        ["iron"] = ("Iron", "Iron.svg"),
        ["oxygen"] = ("Oxygen", "Oxygen.svg"),
        ["carbondioxide"] = ("Carbon Dioxide", "CarbonDioxide.svg"),
        ["nitrogen"] = ("Nitrogen", "Nitrogen.svg"),
        ["sunlight"] = ("Sunlight", "Sunlight.svg"),
        ["temperature"] = ("Temperature", "Temperature.svg"),
        ["radiation"] = ("Radiation", "Radiation.svg"),
        ["luciferase"] = ("Luciferase", "Luciferase.svg"),
    };

    private static readonly Dictionary<string, (string Label, string File)> Icons = new(StringComparer.Ordinal)
    {
        ["ConditionFulfilled"] = ("Yes", "RequirementFulfilled.webp"),
        ["ConditionInsufficient"] = ("No", "RequirementInsufficient.webp"),
        ["StorageIcon"] = ("Storage", "StorageIcon.webp"),
        ["OsmoIcon"] = ("Osmoregulation", "osmoregulationIcon.webp"),
        ["MovementIcon"] = ("Movement", "SpeedIcon.webp"),
        ["MP"] = ("Mutation points", "MP.webp"),
        ["Pressure"] = ("Pressure", "Pressure.svg"),
        ["HealthIcon"] = ("Health", "HealthIcon.webp"),
    };

    public static string? ResolveLink(string destination, WikiMarkdownOptions options)
    {
        bool privateLink = destination.StartsWith("private-wiki:", StringComparison.Ordinal);
        var prefix = privateLink ? "private-wiki:" : WikiRoutes.LinkPrefix;
        if (!destination.StartsWith(prefix, StringComparison.Ordinal))
            return destination;

        var parts = destination[prefix.Length..].Split('#', 2);
        var slug = Uri.UnescapeDataString(parts[0]);
        var baseUrl = privateLink ? options.PrivateBase : options.PublicBase;

        string path;
        if (!privateLink && slug.StartsWith(WikiRoutes.CategoryPrefix, StringComparison.Ordinal))
        {
            var category = slug[WikiRoutes.CategoryPrefix.Length..];
            if (!WikiRoutes.IsValidSlug(category))
                return null;

            path = WikiRoutes.Category(category);
        }
        else
        {
            if (!WikiRoutes.IsValidSlug(slug))
                return null;

            path = WikiRoutes.Article(slug);
        }

        var fragment = parts.Length > 1 ? "#" + Uri.EscapeDataString(Uri.UnescapeDataString(parts[1])) :
            string.Empty;
        return baseUrl + path + fragment;
    }

    public static string Decorate(string html, WikiMarkdownOptions options)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var body = document.Body!;

        foreach (var icon in body.QuerySelectorAll(".wiki-inline-icon"))
            RenderIcon(document, icon, options);

        foreach (var box in WikiInfoBox.Types)
        {
            foreach (var container in body.QuerySelectorAll("div." + box.ContainerClass))
            {
                var aside = document.CreateElement("aside");
                aside.ClassName = WikiInfoBox.RenderedClass + " " + box.ContainerClass;
                aside.SetAttribute("aria-label", box.Heading);
                var heading = document.CreateElement("div");
                heading.ClassName = "wiki-infobox-heading";
                heading.TextContent = box.Heading;
                aside.AppendChild(heading);
                MoveChildren(container, aside);

                foreach (var table in aside.QuerySelectorAll("table"))
                {
                    // Present field names as row headers, and omit unused fields from the template.
                    table.QuerySelector("thead")?.Remove();
                    foreach (var row in table.QuerySelectorAll("tbody > tr"))
                    {
                        if (row.Children.Length != 2)
                            continue;

                        if (string.IsNullOrWhiteSpace(row.Children[1].TextContent) &&
                            row.Children[1].QuerySelector("img") == null)
                        {
                            row.Remove();
                            continue;
                        }

                        var field = row.Children[0];
                        var header = document.CreateElement("th");
                        header.SetAttribute("scope", "row");
                        MoveChildren(field, header);
                        field.Replace(header);
                    }
                }

                container.Replace(aside);
            }
        }

        foreach (var container in body.QuerySelectorAll("div." + FloatClass))
        {
            if (container.FirstElementChild?.QuerySelector("img") == null)
                continue;

            var figure = document.CreateElement("figure");
            figure.ClassName = FloatClass;
            MoveChildren(container, figure);
            if (figure.Children.Length == 2 && figure.LastElementChild is { LocalName: "p" } paragraph)
            {
                var caption = document.CreateElement("figcaption");
                caption.ClassName = CaptionClass;
                MoveChildren(paragraph, caption);
                paragraph.Replace(caption);
            }

            container.Replace(figure);
        }

        return body.InnerHtml;
    }

    private static void RenderIcon(IDocument document, IElement element, WikiMarkdownOptions options)
    {
        var compound = element.GetAttribute("data-wiki-compound");
        var name = compound ?? element.GetAttribute("data-wiki-icon");
        if (string.IsNullOrEmpty(name))
            return;

        var type = compound != null ? "compound" : "icon";
        var lookup = compound != null ? Compounds : Icons;
        var label = element.TextContent.Trim();
        lookup.TryGetValue(name, out var builtIn);
        var displayName = builtIn.Label ?? name;

        if (compound != null)
        {
            element.SetAttribute("data-wiki-label", label);
            var text = document.CreateElement("strong");
            text.TextContent = label.Length > 0 ? label : displayName;
            element.ReplaceChildren(text, document.CreateTextNode(" "));
        }
        else
        {
            element.TextContent = string.Empty;
        }

        var configured = options.ResolveIcon?.Invoke(type, name);
        var source = configured ?? (builtIn.File != null ? $"{options.AssetBase}/images/wiki/{builtIn.File}" : null);
        if (source == null)
        {
            if (compound == null)
                element.TextContent = displayName;

            return;
        }

        var size = element.GetAttribute("data-wiki-size")?.Split('x', 2) ?? [];
        var width = size.Length > 0 ? IconSize(size[0]) : "20";
        var height = size.Length > 1 ? IconSize(size[1]) : width;
        var image = document.CreateElement("img");
        image.SetAttribute("src", source + MarkdownBbCodeService.DisabledImageViewerFragment);
        image.SetAttribute("width", width);
        image.SetAttribute("height", height);
        image.SetAttribute("alt", compound == null ? displayName : string.Empty);
        element.AppendChild(image);
    }

    private static string IconSize(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0)
            return size.ToString(CultureInfo.InvariantCulture);

        return "20";
    }

    private static void MoveChildren(IElement from, IElement to)
    {
        foreach (var child in from.ChildNodes.ToArray())
            to.AppendChild(child);
    }
}
