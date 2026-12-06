namespace RevolutionaryWebApp.Shared.Tests.Utilities.Tests;

using Shared.Utilities;
using Xunit;

public class MailboxTextFormatTests
{
    [Fact]
    public void TextIsConvertedToEscapedLines()
    {
        Assert.Equal("<div>Hello &lt;b&gt;</div><div><br></div><div>Bye</div>",
            MailboxTextFormat.TextToHtml("Hello <b>\r\n\r\nBye"));
    }

    [Fact]
    public void QuotedLinesBecomeNestedBlockquotes()
    {
        var quote = $"<blockquote type=\"cite\" style=\"{MailboxTextFormat.QuoteStyle}\">";

        Assert.Equal($"<div>Reply</div>{quote}<div>First</div><div><br></div>{quote}<div>Nested</div>" +
            "</blockquote></blockquote><div>After</div>",
            MailboxTextFormat.TextToHtml("Reply\n> First\n>\n>> Nested\nAfter"));
    }

    [Fact]
    public void QuoteMarkersSeparatedBySpacesAreNested()
    {
        var quote = $"<blockquote type=\"cite\" style=\"{MailboxTextFormat.QuoteStyle}\">";

        Assert.Equal($"{quote}{quote}<div>Nested</div></blockquote><div>Outer</div></blockquote>",
            MailboxTextFormat.TextToHtml("> > Nested\n> Outer"));
    }

    [Fact]
    public void QuoteNestingIsLimited()
    {
        // A line like this caused a stack overflow before quotes were limited
        var html = MailboxTextFormat.TextToHtml(new string('>', 200000) + " deep");

        var opened = html.Split("<blockquote ").Length - 1;
        Assert.Equal(MailboxTextFormat.MaxQuoteDepth, opened);
        Assert.Equal(opened, html.Split("</blockquote>").Length - 1);
        Assert.Contains(new string('>', 10).Replace(">", "&gt;") + " deep", html);
    }
}
