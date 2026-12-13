namespace RevolutionaryWebApp.Shared.Models.Pages;

using System.Collections.Generic;
using System.Text;

public sealed record WikiInfoBox(string ContainerClass, string Heading, IReadOnlyList<string> Fields)
{
    /// <summary>
    ///   CSS class that all rendered infoboxes (the aside elements) have
    /// </summary>
    public const string RenderedClass = "wiki-infobox";

    public static WikiInfoBox Organelle { get; } = new("wiki-infobox-organelle", "Organelle details",
    [
        "Base Cost (MP)", "Requires Nucleus", "Processes", "Enzymes", "Density", "Size (Hexes)",
        "Osmoregulation Cost", "Storage", "Unique", "Upgrades", "Internal Name",
    ]);

    public static WikiInfoBox Stage { get; } = new("wiki-infobox-stage", "Stage details",
    [
        "Gameplay Type", "Previous Stage", "Next Stage", "Editors", "Internal Name",
    ]);

    public static IReadOnlyList<WikiInfoBox> Types { get; } = [Organelle, Stage];

    public string MarkdownTemplate()
    {
        var result = new StringBuilder();
        result.Append(":::").AppendLine(ContainerClass);
        result.AppendLine("| Field | Value |").AppendLine("| --- | --- |");
        foreach (var field in Fields)
            result.Append("| ").Append(field).AppendLine(" | |");

        return result.Append(":::").ToString();
    }
}
