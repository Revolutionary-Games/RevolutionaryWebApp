namespace RevolutionaryWebApp.Shared.Services;

using System.Text.RegularExpressions;
using Ganss.Xss;
using Models.Pages;

/// <summary>
///   Sanitizes user-provided HTML (mostly rendered Markdown) to only contain safe elements
/// </summary>
public partial class HtmlSanitizerService
{
    private readonly HtmlSanitizer sanitizer = CreateSanitizer();
    private readonly HtmlSanitizer wikiSanitizer = CreateSanitizer(wiki: true);

    public string SanitizeHtml(string html, bool wiki = false)
    {
        return (wiki ? wikiSanitizer : sanitizer).Sanitize(html);
    }

    private static HtmlSanitizer CreateSanitizer(bool wiki = false)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedAttributes.Add("class");

        // Footnote links need their target ids, but other ids are not allowed to avoid clashing with page elements
        sanitizer.RemovingAttribute += (_, args) =>
        {
            if (args.Reason == RemoveReason.NotAllowedAttribute && args.Attribute.Name == "id" &&
                FootnoteIdRegex().IsMatch(args.Attribute.Value))
            {
                args.Cancel = true;
            }
        };

        sanitizer.AllowedClasses.Add("math");
        sanitizer.AllowedClasses.Add("youtube-cookie-form");
        sanitizer.AllowedClasses.Add("form-option");
        sanitizer.AllowedClasses.Add("center");

        sanitizer.AllowedSchemes.Add("mailto");
        if (wiki)
        {
            sanitizer.AllowedClasses.Add("wiki-float-right");
            sanitizer.AllowedClasses.Add("wiki-inline-icon");
            sanitizer.AllowedAttributes.Add("data-wiki-icon");
            sanitizer.AllowedAttributes.Add("data-wiki-compound");
            sanitizer.AllowedAttributes.Add("data-wiki-size");
            sanitizer.AllowedTags.Add("figure");
            sanitizer.AllowedTags.Add("figcaption");

            foreach (var box in WikiInfoBox.Types)
                sanitizer.AllowedClasses.Add(box.ContainerClass);
        }

        return sanitizer;
    }

    [GeneratedRegex(@"^fn(?:ref)?:\d{1,9}$", RegexOptions.None, 100)]
    private static partial Regex FootnoteIdRegex();
}
