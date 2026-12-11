namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using Microsoft.Extensions.Configuration;
using Server.Services;
using Server.Services.MediaWikiImport;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

public class WikitextConverterTests
{
    private static readonly Guid ImageId = Guid.Parse("c815f12d-604c-4e2d-a8ce-6b03992d0046");

    private readonly MediaWikiConversionContext context = new(
        (ns, key) => (ns, key) switch
        {
            (MediaWikiTitle.MainNamespace, "Nucleus") => new MediaWikiLinkTarget("Nucleus", false),
            (MediaWikiTitle.MainNamespace, "Microbe_Stage") => new MediaWikiLinkTarget("Microbe_Stage", false),

            // A target with a section (the importer does this for redirects it doesn't import as wiki redirects)
            (MediaWikiTitle.MainNamespace, "CLA") =>
                new MediaWikiLinkTarget("Contributor_License_Agreement", false, "Signing"),
            (MediaWikiTitle.PrivateNamespace, "Main") => new MediaWikiLinkTarget("Main", true),
            _ => null,
        },
        key => key switch
        {
            "Cell.png" => new MediaWikiImageTarget("Cell.png", ImageId, 1200, 600),
            "Icon.jpg" => new MediaWikiImageTarget("Icon.jpg", ImageId, 200, 200),
            _ => null,
        },
        key => key == "Development_Teams" ? "Teams" : null);

    [Theory]
    [InlineData("'''Bold''' and ''italic'' and '''''both'''''",
        "**Bold** and *italic* and <strong><em>both</em></strong>")]
    [InlineData("''Research'''/Invention''", "<em>Research<strong>/Invention</strong></em>")]
    [InlineData("'''Note:''' a '''[[Nucleus]]'''.", "**Note:** a **[Nucleus](wiki:Nucleus)**.")]
    [InlineData("in'''word'''bold", "in**word**bold")]
    [InlineData("Increases ''' Resistance''' by 8%.", "Increases **Resistance** by 8%.")]
    [InlineData("'''unclosed bold", "**unclosed bold**")]
    [InlineData("== Heading ==\nText", "## Heading\n\nText")]
    [InlineData("=== '''Bold''' heading ===", "### **Bold** heading")]
    [InlineData("Some * stars _ and [brackets] $5", @"Some \* stars \_ and \[brackets\] \$5")]
    [InlineData("snake_case stays", "snake_case stays")]
    [InlineData("1. not a list\n- nor this", "1\\. not a list\n\\- nor this")]
    [InlineData("a <key> b<br>c <s>gone</s>", @"a \<key> b<br>c <s>gone</s>")]
    [InlineData("<code>[thrive:compound type=\"<key>\"]</code>", "`[thrive:compound type=\"<key>\"]`")]
    [InlineData("<nowiki>'''not bold'''</nowiki>", "'''not bold'''")]
    [InlineData("<pre>{{Template}}\n'''x'''</pre>", "```\n{{Template}}\n'''x'''\n```")]
    [InlineData("<code>['''thrive''':compound]</code>", "`[thrive:compound]`")]
    [InlineData("<code><nowiki>&lt;A&gt;</nowiki><br/>\n&nbsp;<nowiki>&lt;/A&gt;</nowiki></code>",
        "```\n<A>\n </A>\n```")]
    [InlineData("Text<!-- hidden -->more", "Textmore")]
    [InlineData("----", "---")]
    public void Convert_FormatsText(string wikitext, string expected)
    {
        Assert.Equal(expected, Convert(wikitext).Markdown);
    }

    [Theory]
    [InlineData("[[Nucleus]]", "[Nucleus](wiki:Nucleus)")]
    [InlineData("[[nucleus|the nucleus]]s", "[the nucleuss](wiki:Nucleus)")]
    [InlineData("[[Microbe Stage#Controls|controls]]", "[controls](wiki:Microbe_Stage#section-controls)")]
    [InlineData("[[CLA]]", "[CLA](wiki:Contributor_License_Agreement#section-signing)")]
    [InlineData("[[Private:Main|private]]", "[private](private-wiki:Main)")]
    [InlineData("[[:Category:Development Teams]]", "[Category:Development Teams](wiki:Category:Teams)")]
    [InlineData("[[#Some section|here]]", "[here](#section-some-section)")]
    [InlineData("[[Not Imported (thing)]]", "[Not Imported (thing)](wiki:Not_Imported_\\(thing\\))")]
    [InlineData("[[User:Someone|Someone]]", "Someone")]
    [InlineData("[https://example.com/a_b The site]", "[The site](https://example.com/a_b)")]
    [InlineData("[https://example.com]", "<https://example.com>")]
    [InlineData("See https://example.com/a_b_c.", "See https://example.com/a_b_c.")]
    public void Convert_ConvertsLinks(string wikitext, string expected)
    {
        Assert.Equal(expected, Convert(wikitext).Markdown);
    }

    [Fact]
    public void Convert_ConvertsLists()
    {
        var result = Convert("* One\n** Nested\n:* Under\n* Two\n# First\n#* Mixed\n:Indented");

        Assert.Equal("- One\n  - Nested\n  - Under\n- Two\n1. First\n   - Mixed<br>Indented", result.Markdown);
    }

    [Fact]
    public void Convert_ConvertsIndentationToQuote()
    {
        Assert.Equal("> Indented\n>\n> Again", Convert(":Indented\n:Again").Markdown);
    }

    [Fact]
    public void Convert_ConvertsTables()
    {
        var result = Convert("""
            {| class="wikitable"
            |-
            ! Sound !! Scene
            |-
            | style="color:red" | [[Nucleus|Org|Mode]] || A | B
            |-
            | Multi
            line
            |}
            """);

        Assert.Equal("| Sound | Scene |\n| --- | --- |\n| [Org\\|Mode](wiki:Nucleus) | A \\| B |\n" +
            "| Multi<br>line |  |", result.Markdown);
    }

    [Fact]
    public void Convert_HandlesCategoriesAndPageTemplates()
    {
        var result = Convert("""
            [[Category:Stages|1]]
            [[category:only_Online]]
            {{outdated}}
            {{ThriveopediaRestrictTo|Microbe multicellular}}
            Text
            """);

        Assert.Equal(["Stages", "Only_Online"], result.Categories);
        Assert.Equal(ThriveopediaNotice.Outdated, result.Notice);
        Assert.Equal(ThriveopediaStages.Microbe | ThriveopediaStages.Multicellular, result.Stages);
        Assert.Equal("Text", result.Markdown);
        Assert.Equal("1", result.CategorySortKeys["Stages"]);
    }

    [Fact]
    public void Convert_SectionNoticesBecomeNoticeBoxes()
    {
        var result = Convert("Intro\n\n== Old ==\n{{Outdated}}\nOld text\n{{References Needed}}\n" +
            "{{OldWiki|url=https://example.com/old}}");

        Assert.Equal(ThriveopediaNotice.None, result.Notice);
        Assert.Equal("Intro\n\n## Old\n\n[notice=outdated]\n\nOld text\n\n[notice=referencesNeeded]\n\n" +
            "[notice=oldWiki]See the old wiki here: https://example.com/old[/notice]", result.Markdown);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Convert_CollapsedTableBecomesCollapsibleSection()
    {
        var result = Convert("""
            {| class="wikitable mw-collapsible mw-collapsed"
            | site.org, "[https://example.com Some ''article'']"
            |-
            | The quoted text
            |}
            """);

        Assert.Equal("[collapse=site.org, \"Some article\"]\n\n> The quoted text\n\n[/collapse]", result.Markdown);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("'''Glucose''' {{CompoundIcon|image=GlucoseIcon.png|internalName=glucose}} is food",
        "[thrive:compound type=\"glucose\"]Glucose[/thrive:compound] is food")]
    [InlineData("{{CompoundIcon|image=OxygenIcon.png|internalName=oxygen}} '''Oxygen:''' gas",
        "[thrive:compound type=\"oxygen\"]Oxygen:[/thrive:compound] gas")]
    [InlineData("symbol {{CompoundIcon|image=OxygenIcon.png|internalName=oxygen}})",
        "symbol [thrive:compound type=\"oxygen\"][/thrive:compound])")]
    [InlineData("'''MP''' {{Icon|image=MPIcon.png|icon=MP}}", "**MP** [thrive:icon]MP[/thrive:icon]")]
    public void Convert_ConvertsIcons(string wikitext, string expected)
    {
        Assert.Equal(expected, Convert(wikitext).Markdown);
    }

    [Fact]
    public void Convert_ConvertsImages()
    {
        var result = Convert("""
            [[File:Cell.png|thumb|The ''player'' cell]]
            Inline [[File:Icon.jpg|50px]] and [[File:Missing.png|thumb|Lost]]
            """);

        Assert.Equal(":::wiki-float-right\n" +
            $"![The player cell](media:webp:{ImageId}:w:900:h:450)\n\nThe *player* cell\n:::\n\n" +
            $"Inline ![Icon](media:jpg:{ImageId}:w:50:h:50) and Lost", result.Markdown);
        Assert.Equal(["Cell.png", "Icon.jpg"], result.UsedImages);
        Assert.Contains("Missing image: Missing.png", result.Warnings);
    }

    [Fact]
    public void Convert_ConvertsReferencesToFootnotes()
    {
        var result = Convert("A<ref name=x>Source '''one'''</ref> B<ref>Two</ref> C<ref name=\"x\" />\n" +
            "== References ==\n<references/>");

        Assert.Equal("A[^1] B[^2] C[^1]\n\n## References\n\n[^1]: Source **one**\n[^2]: Two", result.Markdown);
    }

    [Fact]
    public void Convert_ConvertsInfoBox()
    {
        var result = Convert("""
            {{OrganelleInfoBox
            | organelle = Nucleus
            | icon = Icon.jpg
            | image = Cell.png
            | image_caption = Close-up
            | cost = 70
            | processes = [[Nucleus]]
            | mass = 0.1
            | internalName = nucleus
            }}
            Text
            """);

        Assert.StartsWith(":::wiki-infobox-organelle\n" +
            $"![Nucleus](media:jpg:{ImageId}:w:100:h:100)\n\n" +
            $"![Close-up](media:webp:{ImageId}:w:300:h:150)\n\nClose-up\n\n" +
            "| Field | Value |\n| --- | --- |\n| Base Cost (MP) | 70 |\n", result.Markdown);
        Assert.Contains("| Processes | [Nucleus](wiki:Nucleus) |", result.Markdown);
        Assert.Contains("| Internal Name | nucleus |", result.Markdown);
        Assert.EndsWith(":::\n\nText", result.Markdown);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Convert_ReportsUnknownTemplates()
    {
        var result = Convert("{{Mystery|a=b}}");

        Assert.Equal(@"{{Mystery\|a=b}}", result.Markdown);
        Assert.Contains(result.Warnings, w => w.Contains("Mystery"));
    }

    [Fact]
    public void ConvertedContentRendersInWiki()
    {
        var result = Convert("""
            [[Category:Organelles]]
            {{OrganelleInfoBox
            | icon = Icon.jpg
            | cost = 45
            | internalName = mitochondrion
            }}

            The powerhouse. '''Glucose''' {{CompoundIcon|image=GlucoseIcon.png|internalName=glucose}} into ATP.

            == Requirements ==
            * A '''[[Nucleus]]'''
            [[File:Cell.png|thumb|A cell]]
            {| class="wikitable"
            ! A !! B
            |-
            | 1 || 2
            |}
            """);

        var html = CreateContentService().Render(result.Markdown);

        Assert.Contains("class=\"wiki-infobox wiki-infobox-organelle\"", html);
        Assert.Contains("data-wiki-compound=\"glucose\"", html);
        Assert.Contains("<h2", html);
        Assert.Contains("<strong><a href=\"https://origin.example/wiki/Nucleus\">Nucleus</a></strong>", html);
        Assert.Contains("<figure class=\"wiki-float-right\">", html);
        Assert.Contains("<figcaption class=\"wiki-caption\">A cell</figcaption>", html);
        Assert.Contains("<td>2</td>", html);
    }

    [Fact]
    public void ConvertedNoticesAndCollapsiblesRender()
    {
        var result = Convert("""
            Text
            {{Outdated}}
            {| class="wikitable mw-collapsible mw-collapsed"
            | Source
            |-
            | Quote
            |}
            """);

        var html = CreateContentService().Render(result.Markdown);

        Assert.Contains("content-notice-outdated", html);
        Assert.Contains("<details class=\"collapsible-section\"><summary>Source</summary>", html);
        Assert.Contains("<blockquote>", html);
    }

    [Fact]
    public void RedirectTarget_IsDetected()
    {
        Assert.Equal("Compound System Development",
            WikitextConverter.GetRedirectTarget("#REDIRECT [[Compound System Development]]"));
        Assert.Null(WikitextConverter.GetRedirectTarget("Normal text"));
    }

    private static WikiContentService CreateContentService()
    {
        var configuration = new ConfigurationManager
        {
            ["BaseUrl"] = "https://origin.example/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        };

        var converter = new MediaLinkConverter(configuration);
        var markdown = new MarkdownService(new HtmlSanitizerService(), new MarkdownBbCodeService(converter));
        return new WikiContentService(markdown, configuration);
    }

    private MediaWikiConversionResult Convert(string wikitext)
    {
        return WikitextConverter.Convert(wikitext, "Test page", context);
    }
}
