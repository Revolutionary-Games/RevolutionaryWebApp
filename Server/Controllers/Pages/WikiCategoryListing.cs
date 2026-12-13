namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

/// <summary>
///   Splits the pages of a wiki category into MediaWiki-style sections. Pages with an explicit category order come
///   first under headings like "1." and the rest are grouped by the first letter of their title.
/// </summary>
public static class WikiCategoryListing
{
    /// <summary>
    ///   Categories with at most this many pages are shown as a single plain list
    /// </summary>
    public const int GroupingThreshold = 10;

    /// <summary>
    ///   Titles longer than this make the listing use a single column, as they would not fit in narrow columns
    /// </summary>
    public const int MaxColumnTitleLength = 36;

    /// <summary>
    ///   Heading used for titles that don't start with a letter or a digit
    /// </summary>
    public const string OtherHeading = "#";

    /// <summary>
    ///   Heading for titles starting with a digit. These are not split per digit so that the headings can't be
    ///   confused with the category order headings.
    /// </summary>
    public const string DigitHeading = "0–9";

    public static IReadOnlyList<WikiViewModel.WikiArticleGroup> Group(
        IReadOnlyList<(WikiViewModel.WikiLink Link, int? Order)> articles)
    {
        if (articles.Count <= GroupingThreshold)
            return [];

        var ordered = articles.Where(a => a.Order != null).GroupBy(a => a.Order!.Value).OrderBy(g => g.Key)
            .Select(g => new WikiViewModel.WikiArticleGroup(
                g.Key.ToString(CultureInfo.InvariantCulture) + ".",
                g.Select(a => a.Link).OrderBy(l => l.Title, StringComparer.InvariantCultureIgnoreCase).ToList()));

        var alphabetical = articles.Where(a => a.Order == null)
            .GroupBy(a => HeadingFor(a.Link.Title))
            .OrderBy(g => g.Key switch
            {
                OtherHeading => 0,
                DigitHeading => 1,
                _ => 2,
            }).ThenBy(g => g.Key, StringComparer.InvariantCulture)
            .Select(g => new WikiViewModel.WikiArticleGroup(g.Key,
                g.Select(a => a.Link).OrderBy(l => l.Title, StringComparer.InvariantCultureIgnoreCase).ToList()));

        return ordered.Concat(alphabetical).ToList();
    }

    public static bool FitsInColumns(IEnumerable<WikiViewModel.WikiLink> articles)
    {
        return articles.All(a => a.Title.Length <= MaxColumnTitleLength);
    }

    private static string HeadingFor(string title)
    {
        var trimmed = title.TrimStart();
        if (trimmed.Length == 0)
            return OtherHeading;

        var first = StringInfo.GetNextTextElement(trimmed);
        if (char.IsDigit(first, 0))
            return DigitHeading;

        if (!char.IsLetter(first, 0))
            return OtherHeading;

        return first.ToUpperInvariant();
    }
}
