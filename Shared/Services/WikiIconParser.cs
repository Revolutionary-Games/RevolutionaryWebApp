namespace RevolutionaryWebApp.Shared.Services;

using System.Net;
using System.Text.RegularExpressions;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Syntax.Inlines;

/// <summary>
///   Markdown inline parser for Thrive compound and icon tags (<c>[thrive:compound]</c> and <c>[thrive:icon]</c>)
/// </summary>
internal sealed partial class WikiIconParser : InlineParser
{
    public WikiIconParser()
    {
        OpeningCharacters = ['['];
    }

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        var match = IconTag().Match(slice.Text, slice.Start, slice.Length);
        if (!match.Success)
            return false;

        var compound = match.Groups["compound"].Success;
        var type = compound ? "compound" : "icon";
        var name = match.Groups[type].Value;
        var label = WebUtility.HtmlEncode(match.Groups["label"].Value);
        var size = match.Groups["size"].Value;
        processor.Inline = new HtmlInline($"<span class=\"wiki-inline-icon\" data-wiki-{type}=\"{name}\" " +
            $"data-wiki-size=\"{size}\">{label}</span>");
        slice.Start += match.Length;
        return true;
    }

    [GeneratedRegex("\\G\\[thrive:(?:compound type=\"(?<compound>[a-zA-Z0-9_-]{1,48})\"" +
        "(?: size=\"(?<size>[0-9]{1,2}(?:x[0-9]{1,2})?)\")?\\](?<label>[^\\[\\]\\r\\n]{0,120})" +
        "\\[/thrive:compound\\]|icon\\](?<icon>[a-zA-Z0-9_-]{1,48})\\[/thrive:icon\\])",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex IconTag();
}
