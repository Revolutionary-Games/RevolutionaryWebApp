namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Collections.Generic;
using System.Globalization;
using Models.Pages;
using Services;
using Shared.Models.Pages;

public sealed class WikiViewModel
{
    public required string Title { get; init; }
    public required string PublicBase { get; init; }
    public required string PrivateBase { get; init; }
    public required string ReadingBase { get; init; }
    public required string EditorBase { get; init; }
    public required string AssetBase { get; init; }
    public bool Private { get; init; }
    public bool Preview { get; init; }
    public string? CanonicalUrl { get; set; }
    public RenderedPage? Article { get; set; }
    public List<RenderingLayoutPart>? Sidebar { get; init; }
    public string? Slug { get; set; }

    /// <summary>
    ///   When set, the edit button links directly to the editor of this page instead of the wiki page list
    /// </summary>
    public long? EditPageId { get; set; }

    public string EditUrl => EditPageId is { } id ?
        EditorBase + id.ToString(CultureInfo.InvariantCulture) :
        EditorBase;

    public WikiLink? Category { get; set; }

    /// <summary>
    ///   Page-level notice shown above the article
    /// </summary>
    public ThriveopediaNotice Notice { get; set; }

    public IReadOnlyList<WikiDirectoryNode> Directory { get; set; } = [];
    public IReadOnlyList<WikiLink> DirectoryArticles { get; set; } = [];

    /// <summary>
    ///   When the directory has many articles, they are shown in these sections instead of a single list
    /// </summary>
    public IReadOnlyList<WikiArticleGroup> DirectoryArticleGroups { get; set; } = [];

    /// <summary>
    ///   Minimum column width (in "ch" units) for the grouped article list, based on the article title lengths
    /// </summary>
    public int DirectoryColumnWidth { get; set; }

    public IReadOnlyList<WikiRevision> Revisions { get; set; } = [];
    public int? CurrentRevision { get; set; }
    public int? DisplayedRevision { get; set; }
    public int? NextRevisionCursor { get; set; }
    public IReadOnlyList<WikiRecentEdit> RecentEdits { get; set; } = [];
    public string? SearchTerm { get; set; }
    public IReadOnlyList<WikiSearchHit> SearchResults { get; set; } = [];

    public sealed record WikiLink(string Title, string Path);

    public sealed record WikiDirectoryNode(WikiLink Link, IReadOnlyList<WikiDirectoryNode> Children,
        IReadOnlyList<WikiLink> Articles);

    public sealed record WikiArticleGroup(string Heading, IReadOnlyList<WikiLink> Articles);

    public sealed record WikiRevision(int Version, DateTime At, string? Author, string? Comment);

    /// <summary>
    ///   An edit in the recent edits list. <see cref="PrivatePage"/> tells whether the page is currently only
    ///   readable through the developer wiki.
    /// </summary>
    public sealed record WikiRecentEdit(string Title, string Slug, int Version, bool Current, DateTime At,
        string? Author, string? Comment, bool PrivatePage);
}
