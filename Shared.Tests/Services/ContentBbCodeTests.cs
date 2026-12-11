namespace RevolutionaryWebApp.Shared.Tests.Services;

using NSubstitute;
using Shared.Services;
using Xunit;

public class ContentBbCodeTests
{
    private readonly MarkdownService markdown = new(new HtmlSanitizerService(),
        new MarkdownBbCodeService(Substitute.For<IMediaLinkConverter>()));

    [Fact]
    public void Notice_RendersFixedBox()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("Text\n\n[notice=outdated]\n\nMore");

        Assert.Contains("<div class=\"content-notice content-notice-outdated\" role=\"note\"><strong>Outdated:" +
            "</strong> This page or section contains outdated information.", html);
        Assert.DoesNotContain("[notice", html);
    }

    [Fact]
    public void Notice_ShowsExtraContent()
    {
        var html = markdown.MarkdownToHtmlForWiki("[notice=oldWiki]See [here](https://example.com)[/notice]",
            new WikiMarkdownOptions());

        Assert.Contains("content-notice-oldwiki", html);
        Assert.Contains("old wiki. See <a href=\"https://example.com\">here</a></div>", html);
    }

    [Theory]
    [InlineData("[notice=unknown]")]
    [InlineData("Inline [notice=outdated] is not converted")]
    [InlineData("`[notice=outdated]`")]
    public void Notice_IgnoresInvalidUses(string source)
    {
        Assert.DoesNotContain("content-notice", markdown.MarkdownToHtmlWithAllFeatures(source));
    }

    [Fact]
    public void Collapse_WrapsContent()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse=How do I play?]\n\nDownload **the game**.\n\n- Item\n\n[/collapse]\n\nAfter");

        Assert.Contains("<details class=\"collapsible-section\"><summary>How do I play?</summary>", html);
        Assert.Contains("<strong>the game</strong>", html);
        Assert.Contains("</ul>\n</details>", html);
        Assert.Contains("<p>After</p>", html);
    }

    [Fact]
    public void Collapse_SupportsNestingAndDefaultTitle()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse]\n\n[collapse=Inner]\n\nText\n\n[/collapse]\n\n[/collapse]");

        Assert.Contains("<summary>Show more</summary>", html);
        Assert.Contains("<summary>Inner</summary>", html);
        Assert.Equal(2, html.Split("</details>").Length - 1);
    }

    [Fact]
    public void Collapse_LeavesUnmatchedTags()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[collapse=Open]\n\nText\n\n[/collapse]\n\n[/collapse]");

        Assert.Equal(1, html.Split("</details>").Length - 1);
        Assert.Contains("[/collapse]", html);
    }

    [Fact]
    public void Collapse_WorksOnSingleLine()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse=click to show this]This is basic hidden content[/collapse]");

        Assert.Equal("<details class=\"collapsible-section\"><summary>click to show this</summary>" +
            "<p>This is basic hidden content</p></details>", html.Trim());
    }

    [Fact]
    public void Collapse_WorksOnConsecutiveLines()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse=click to show this]\nThis is basic hidden content\n[/collapse]");

        Assert.Equal("<details class=\"collapsible-section\"><summary>click to show this</summary>" +
            "<p>This is basic hidden content</p></details>", html.Trim());
    }

    [Fact]
    public void Collapse_WorksOnConsecutiveLinesAfterOtherContent()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[notice=outdated]\n\nThis is a test of various formatting.\n\n\n" +
            "[collapse=click to show this]\nThis is basic hidden content\n[/collapse]");

        Assert.Contains("content-notice-outdated", html);
        Assert.Contains("<p>This is a test of various formatting.</p>", html);
        Assert.Contains("<details class=\"collapsible-section\"><summary>click to show this</summary>" +
            "<p>This is basic hidden content</p></details>", html);
        Assert.DoesNotContain("[collapse", html);
        Assert.DoesNotContain("[/collapse]", html);
    }

    [Fact]
    public void Collapse_SingleLineSupportsDefaultTitleAndFormatting()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[collapse]Some **bold** and `code`[/collapse]");

        Assert.Equal("<details class=\"collapsible-section\"><summary>Show more</summary>" +
            "<p>Some <strong>bold</strong> and <code>code</code></p></details>", html.Trim());
    }

    [Fact]
    public void Collapse_SingleLineContentCanHaveMultipleLines()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[collapse=Title]\nFirst line\nSecond line\n[/collapse]");

        Assert.Equal("<details class=\"collapsible-section\"><summary>Title</summary>" +
            "<p>First line\nSecond line</p></details>", html.Trim());
    }

    [Fact]
    public void Collapse_StartTagCanShareParagraphWithContent()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[collapse=Title]\nFirst\n\nSecond\n\n[/collapse]\n\nAfter");

        Assert.Contains("<details class=\"collapsible-section\"><summary>Title</summary><p>First</p>", html);
        Assert.Contains("<p>Second</p>\n</details>", html);
        Assert.Contains("<p>After</p>", html);
        Assert.DoesNotContain("[/collapse]", html);
    }

    [Fact]
    public void Collapse_EndTagCanShareParagraphWithContent()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[collapse=Title]\n\nFirst\n\nSecond\n[/collapse]\n\nAfter");

        Assert.Contains("<details class=\"collapsible-section\"><summary>Title</summary>\n<p>First</p>", html);
        Assert.Contains("<p>Second</p></details>", html);
        Assert.Contains("<p>After</p>", html);
        Assert.DoesNotContain("[collapse", html);
    }

    [Fact]
    public void Collapse_WorksWithHardLineBreaks()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[collapse=Title]  \nHidden  \n[/collapse]");

        Assert.Equal("<details class=\"collapsible-section\"><summary>Title</summary>" +
            "<p>Hidden</p></details>", html.Trim());
    }

    [Fact]
    public void Collapse_MultipleSingleLineSections()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse=A]First[/collapse]\n\n[collapse=B]Second[/collapse]");

        Assert.Contains("<summary>A</summary><p>First</p></details>", html);
        Assert.Contains("<summary>B</summary><p>Second</p></details>", html);
        Assert.Equal(2, html.Split("</details>").Length - 1);
    }

    [Fact]
    public void Collapse_SingleLineInsideOwnParagraphSection()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse=Outer]\n\n[collapse=Inner]Text[/collapse]\n\n[/collapse]");

        Assert.Contains("<details class=\"collapsible-section\"><summary>Outer</summary>", html);
        Assert.Contains("<summary>Inner</summary><p>Text</p></details>", html);
        Assert.Equal(2, html.Split("</details>").Length - 1);
    }

    [Theory]
    [InlineData("[collapse=Title]Text without end")]
    [InlineData("Text before [collapse=Title]Text[/collapse]")]
    [InlineData("[collapse=Title]Text[/collapse] text after")]
    public void Collapse_SingleLineInvalidUsesAreLeftAsIs(string source)
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(source);

        Assert.DoesNotContain("<details", html);
        Assert.Contains("[collapse=Title]", html);
    }

    [Theory]
    [InlineData("`[notice=outdated]`")]
    [InlineData("```\n[notice=outdated]\n\n[collapse=Title]\n\n[/collapse]\n```")]
    [InlineData("<code>[center]x[/center]</code>")]
    [InlineData("`[youtube]abc[/youtube]` and `[steam]1[/steam]`")]
    public void Tags_InsideCodeAreNotConverted(string source)
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(source);

        Assert.DoesNotContain("content-notice", html);
        Assert.DoesNotContain("<details", html);
        Assert.DoesNotContain("class=\"center\"", html);
        Assert.DoesNotContain("iframe", html);
        Assert.DoesNotContain("youtube-placeholder", html);
    }

    [Fact]
    public void Tags_OutsideCodeStillWorkNextToCode()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures(
            "[collapse=Example]\n\n```\n[/collapse]\n```\n\n[center]Centered `[center]`[/center]\n\n[/collapse]");

        Assert.Contains("<details class=\"collapsible-section\"><summary>Example</summary>", html);
        Assert.Contains("<code>[/collapse]\n</code>", html);
        Assert.Contains("<span class=\"center\"><span>Centered <code>[center]</code></span></span>", html);
        Assert.EndsWith("</details>", html.Trim());
    }

    [Fact]
    public void Notice_CanContainCode()
    {
        var html = markdown.MarkdownToHtmlWithAllFeatures("[notice=oldWiki]See `old`[/notice]");

        Assert.Contains("old wiki. See <code>old</code></div>", html);
    }
}
