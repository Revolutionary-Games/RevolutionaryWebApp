namespace RevolutionaryWebApp.Shared.Services;

using Ganss.Xss;
using Models.Pages;

public class HtmlSanitizerService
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
}
