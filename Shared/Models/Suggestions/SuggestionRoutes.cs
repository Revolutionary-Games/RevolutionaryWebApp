namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using System.Globalization;
using System.Text;

/// <summary>
///   Helpers for suggestion URLs. Paths returned here are relative to the suggestions base URL (which is either
///   the main site's <c>suggestions/</c> path or the root of the suggestions domain).
/// </summary>
public static class SuggestionRoutes
{
    public const string FallbackSlug = "suggestion";

    /// <summary>
    ///   Generates a lowercase, dash-separated, ASCII URL slug from a title
    /// </summary>
    public static string GenerateSlug(string title)
    {
        var builder = new StringBuilder(title.Length);
        bool previousDash = true;

        foreach (var character in title.Normalize(NormalizationForm.FormD))
        {
            // Drop combining marks so accented letters become their base letter
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;

            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                builder.Append(character);
                previousDash = false;
            }
            else if (character is >= 'A' and <= 'Z')
            {
                builder.Append(char.ToLowerInvariant(character));
                previousDash = false;
            }
            else if (!previousDash)
            {
                builder.Append('-');
                previousDash = true;
            }

            if (builder.Length >= AppInfo.MaxSuggestionSlugLength)
                break;
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length > 0 ? slug : FallbackSlug;
    }

    /// <summary>
    ///   Relative path of a suggestion page
    /// </summary>
    public static string Suggestion(long id, string slug)
    {
        return $"{id}/{slug}";
    }

    public static string Comment(long suggestionId, string slug, long commentId)
    {
        return $"{Suggestion(suggestionId, slug)}#comment-{commentId}";
    }
}
