namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Collections.Generic;
using Shared.Models.Pages;

/// <summary>
///   Lookups the <see cref="WikitextConverter"/> needs to turn MediaWiki links into links in the new wiki
/// </summary>
public class MediaWikiConversionContext
{
    public MediaWikiConversionContext(Func<int, string, MediaWikiLinkTarget?> resolveLink,
        Func<string, MediaWikiImageTarget?> resolveImage, Func<string, string?> resolveCategorySlug)
    {
        ResolveLink = resolveLink;
        ResolveImage = resolveImage;
        ResolveCategorySlug = resolveCategorySlug;
    }

    /// <summary>
    ///   Resolves a link target by namespace and database key. Links to redirects that are imported as wiki redirects
    ///   resolve to the redirect itself, other redirects resolve to their final target. Returns null if the target
    ///   will not exist in the new wiki.
    /// </summary>
    public Func<int, string, MediaWikiLinkTarget?> ResolveLink { get; }

    /// <summary>
    ///   Resolves an image by its database key. Returns null if the image is not available.
    /// </summary>
    public Func<string, MediaWikiImageTarget?> ResolveImage { get; }

    /// <summary>
    ///   Resolves a MediaWiki category database key to the permalink of the category in the new wiki
    /// </summary>
    public Func<string, string?> ResolveCategorySlug { get; }
}

/// <summary>
///   Where a MediaWiki page link should point to in the new wiki
/// </summary>
/// <param name="Slug">The new wiki permalink</param>
/// <param name="Private">True if the target is a private (developer only) page</param>
/// <param name="Fragment">Section fragment coming from a redirect (used if the link itself has none)</param>
public record MediaWikiLinkTarget(string Slug, bool Private, string? Fragment = null);

public record MediaWikiImageTarget(string Name, Guid GlobalId, int Width, int Height);

/// <summary>
///   Result of converting a single page
/// </summary>
public class MediaWikiConversionResult
{
    public string Markdown { get; set; } = string.Empty;

    /// <summary>
    ///   Category database keys in the order they appear on the page (no duplicates)
    /// </summary>
    public List<string> Categories { get; } = [];

    /// <summary>
    ///   Category sort keys (the part after the pipe in <c>[[Category:Name|key]]</c>) by category database key
    /// </summary>
    public Dictionary<string, string> CategorySortKeys { get; } = new(StringComparer.Ordinal);

    public ThriveopediaNotice Notice { get; set; }

    public ThriveopediaStages Stages { get; set; }

    /// <summary>
    ///   Database keys of all images the page uses
    /// </summary>
    public HashSet<string> UsedImages { get; } = new(StringComparer.Ordinal);

    /// <summary>
    ///   Things that could not be (fully) converted
    /// </summary>
    public List<string> Warnings { get; } = [];
}
