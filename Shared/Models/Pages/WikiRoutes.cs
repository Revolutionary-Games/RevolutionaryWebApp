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

    [GeneratedRegex(@"\A[\p{L}\p{N}][\p{L}\p{M}\p{N}_.()\-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}_.()\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidSlugCharacters();
}
