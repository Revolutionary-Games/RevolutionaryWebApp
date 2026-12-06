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
}
