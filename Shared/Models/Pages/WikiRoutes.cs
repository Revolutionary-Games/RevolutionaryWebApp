namespace RevolutionaryWebApp.Shared.Models.Pages;

using System;
using System.Text.RegularExpressions;

/// <summary>
///   Wiki URL prefixes and helpers for validating, generating, and resolving wiki page slugs and links
/// </summary>
public static partial class WikiRoutes
{
    public const string PublicPrefix = "/wiki/";
    public const string PrivatePrefix = "/private/wiki/";
    public const string EditorPrefix = "/edit/wiki/";
    public const string CategoryPrefix = "Category:";
    public const string LinkPrefix = "wiki:";

    public static bool IsValidSlug(string slug)
    {
        return slug.Length <= AppInfo.MaxPagePermalinkLength && SlugPattern().IsMatch(slug);
    }

    public static bool IsArticleSlug(string slug)
    {
        return IsValidSlug(slug) && !slug.Equals("tree", StringComparison.OrdinalIgnoreCase) &&
            !slug.Equals("search", StringComparison.OrdinalIgnoreCase) &&
            !slug.Equals("recent", StringComparison.OrdinalIgnoreCase) &&
            !slug.Equals("random", StringComparison.OrdinalIgnoreCase) &&
            !slug.Equals("robots.txt", StringComparison.OrdinalIgnoreCase) &&
            !slug.Equals("Page_Tree", StringComparison.OrdinalIgnoreCase);
    }

    public static string GenerateSlug(string title)
    {
        var slug = InvalidSlugCharacters().Replace(title.Normalize(), "_").Trim('_', '-', '.');
        return slug.Length > AppInfo.MaxPagePermalinkLength ? slug[..AppInfo.MaxPagePermalinkLength] : slug;
    }

    public static string Article(string slug)
    {
        return slug == AppInfo.IndexPermalinkName ? string.Empty : Uri.EscapeDataString(slug);
    }

    public static string Category(string slug)
    {
        return CategoryPrefix + Uri.EscapeDataString(slug);
    }

    /// <summary>
    ///   Checks that a wiki redirect target is a page permalink (optionally followed by a section fragment like
    ///   <c>#section-name</c>) or a category (<c>Category:Permalink</c>)
    /// </summary>
    public static bool IsValidRedirectTarget(string target)
    {
        if (target.StartsWith(CategoryPrefix, StringComparison.Ordinal))
            return IsValidSlug(target[CategoryPrefix.Length..]);

        var parts = target.Split('#', 2);
        return IsValidSlug(parts[0]) && (parts.Length < 2 || RedirectFragmentPattern().IsMatch(parts[1]));
    }

    /// <summary>
    ///   Gets the path (relative to the wiki base) a valid redirect target points to
    /// </summary>
    public static string RedirectTargetPath(string target)
    {
        if (target.StartsWith(CategoryPrefix, StringComparison.Ordinal))
            return Category(target[CategoryPrefix.Length..]);

        var parts = target.Split('#', 2);
        return Article(parts[0]) + (parts.Length > 1 ? "#" + parts[1] : string.Empty);
    }

    public static string? ResolveLinkTarget(string target)
    {
        if (!target.StartsWith(LinkPrefix, StringComparison.Ordinal))
            return null;

        var slug = target[LinkPrefix.Length..];
        if (slug.StartsWith(CategoryPrefix, StringComparison.Ordinal))
        {
            slug = slug[CategoryPrefix.Length..];
            return IsValidSlug(slug) ? Category(slug) : null;
        }

        return IsValidSlug(slug) ? Article(slug) : null;
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9_\-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RedirectFragmentPattern();

    [GeneratedRegex(@"\A[\p{L}\p{N}][\p{L}\p{M}\p{N}_.()\-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}_.()\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidSlugCharacters();
}
