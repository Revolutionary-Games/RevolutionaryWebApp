namespace RevolutionaryWebApp.Shared.Tests.Services;

using NSubstitute;
using Shared.Services;
using Xunit;

public class FootnoteTests
{
    private readonly MarkdownService markdown = new(new HtmlSanitizerService(),
        new MarkdownBbCodeService(Substitute.For<IMediaLinkConverter>()));

    [Fact]
    public void Footnote_WikiKeepsLinkTargets()
    {
        var html = markdown.MarkdownToHtmlForWiki("Text[^1]\n\n[^1]: This hosts just the main website",
            new WikiMarkdownOptions());

        Assert.Contains("<a id=\"fnref:1\" href=\"#fn:1\">", html);
        Assert.Contains("<li id=\"fn:1\">", html);
        Assert.Contains("<a href=\"#fnref:1\">", html);
    }

    [Fact]
    public void Footnote_LimitedKeepsLinkTargets()
    {
        var html = markdown.MarkdownToHtmlLimited("Text[^note]\n\n[^note]: Note");

        Assert.Contains("id=\"fnref:1\"", html);
        Assert.Contains("id=\"fn:1\"", html);
    }

    [Theory]
    [InlineData("<p id=\"main-outlet\">Text</p>")]
    [InlineData("<p id=\"fn:1x\">Text</p>")]
    [InlineData("<p id=\"fnref:\">Text</p>")]
    public void Sanitizer_RemovesOtherIds(string html)
    {
        Assert.DoesNotContain("id=", new HtmlSanitizerService().SanitizeHtml(html, true));
    }
}
