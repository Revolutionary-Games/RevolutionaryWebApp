namespace RevolutionaryWebApp.Shared.Models.Pages;

using System.Collections.Generic;

// These records are only read through JSON serialization when exported for the game
// ReSharper disable NotAccessedPositionalProperty.Global

/// <summary>
///   The game's wiki.json registry and the English source for its translation keys.
/// </summary>
public sealed record ThriveopediaExport(ThriveopediaExport.GameWiki Wiki, IReadOnlyDictionary<string, string> English)
{
    public sealed record GameWiki(Page? OrganellesRoot, IReadOnlyList<Page> Organelles,
        Page? StagesRoot, IReadOnlyList<Page> Stages, Page? MechanicsRoot, IReadOnlyList<Page> Mechanics,
        Page? DevelopmentRoot, IReadOnlyList<Page> DevelopmentPages);

    public sealed record Page(string Name, string InternalName, string Url, IReadOnlyList<Section> Sections,
        IReadOnlyList<InfoboxField> InfoboxData, string? NoticeSceneName, IReadOnlyList<int>? RestrictedToStages);

    public sealed record Section(string? SectionHeading, string SectionBody);

    public sealed record InfoboxField(string Name, string DisplayedValue);
}

// ReSharper restore NotAccessedPositionalProperty.Global
