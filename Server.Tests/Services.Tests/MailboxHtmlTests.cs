namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Html.Parser;
using MimeKit;
using Server.Services.Mailboxes;
using Shared.Forms;
using Shared.Models;
using Shared.Utilities;
using Xunit;

public class MailboxHtmlTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HtmlPreviewAllowsOnlyOptedInImages(bool allowImages)
    {
        using var message = new MimeMessage();
        message.Body = new TextPart("html")
        {
            Text = """
                   <html><head>
                       <base href="https://example.invalid/">
                       <link rel="stylesheet" href="https://example.invalid/stylesheet">
                       <link rel="dns-prefetch" href="//tracking.example.invalid">
                       <meta http-equiv="refresh" content="0;url=https://example.invalid/refresh">
                       <script type="application/json">{"test":true}</script>
                   </head><body>
                       <p style="background-image:url(https://example.invalid/background)">Email body</p>
                       <form action="https://example.invalid/submit"><input name="test"></form>
                       <iframe src="https://example.invalid/frame"></iframe>
                       <svg><image href="https://example.invalid/svg-image"></image></svg>
                       <img alt="Remote image" onload="void(0)" src="https://example.invalid/picture"
                            srcset="https://example.invalid/other-picture 2x">
                       <img src="/same-origin">
                       <a href="https://example.invalid/link" ping="https://example.invalid/ping">Example link</a>
                       <a href="data:text/plain,test">Invalid link</a>
                       <a href="/relative-link">Relative link</a>
                       <a href="https://name@example.invalid/link">Link with user information</a>
                   </body></html>
                   """,
        };

        var preview = await MailboxHtml.Render(message, allowImages, CancellationToken.None);
        var document = new HtmlParser().ParseDocument(preview.Document);
        var policy = document.QuerySelector("meta[http-equiv='Content-Security-Policy']")?.GetAttribute("content");
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("form-action 'none'", policy);
        Assert.Equal("no-referrer", document.QuerySelector("meta[name='referrer']")?.GetAttribute("content"));
        Assert.Null(document.QuerySelector(
            "base, link, meta[http-equiv='refresh'], script, form, input, iframe, svg, " +
            "[href], [ping], [onload], [srcset], [style], [src]:not(img)"));
        Assert.Equal("Email body", document.QuerySelector("p")?.TextContent);
        var link = Assert.Single(document.QuerySelectorAll("a[title]"));
        Assert.Equal("Example link", link.TextContent);
        Assert.Equal("https://example.invalid/link", link.GetAttribute("title"));
        Assert.Equal("https://example.invalid/link", Assert.Single(preview.Links));

        if (allowImages)
        {
            var image = Assert.Single(document.QuerySelectorAll("img"));
            Assert.Equal("https://example.invalid/picture", image.GetAttribute("src"));
            Assert.Equal("no-referrer", image.GetAttribute("referrerpolicy"));
        }
        else
        {
            Assert.Contains("img-src 'none'", policy);
            Assert.Null(document.QuerySelector("img"));
        }
    }

    [Fact]
    public async Task AttachedImagesNeedOptIn()
    {
        var body = new BodyBuilder { HtmlBody = "<p><img src=\"cid:inline-image@example.invalid\"></p>" };
        var image = body.LinkedResources.Add("photo.png", [1, 2, 3], new ContentType("image", "png"));
        image.ContentId = "inline-image@example.invalid";
        using var message = new MimeMessage();
        message.Body = body.ToMessageBody();

        var hidden = await MailboxHtml.Render(message, false, CancellationToken.None);
        Assert.DoesNotContain("data:image", hidden.Document);
        var visible = await MailboxHtml.Render(message, true, CancellationToken.None);
        Assert.Equal("data:image/png;base64,AQID", new HtmlParser().ParseDocument(visible.Document)
            .QuerySelector("img")?.GetAttribute("src"));
    }

    [Fact]
    public void TextAttachmentPreviewEscapesMarkup()
    {
        using var part = new TextPart("plain");
        part.Text = "<img alt=\"example\" src=\"https://example.invalid/test\">";
        var html = MailboxHtml.PreviewAttachment(part, []);
        Assert.NotNull(html);
        var document = new HtmlParser().ParseDocument(html);
        Assert.Null(document.QuerySelector("img"));
        Assert.Equal(part.Text, document.QuerySelector("pre")?.TextContent);
    }

    [Fact]
    public void PlainTextReplyQuoteQuotesEachLine()
    {
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender Person", "sender@example.invalid"));
        message.Date = new DateTimeOffset(2026, 12, 1, 14, 5, 0, TimeSpan.FromHours(2));
        message.Body = new TextPart("plain") { Text = "Hello there,\r\n\r\n> earlier reply\r\nBye <b>\r\n" };

        var quote = MailboxHtml.CreateReplyQuote(message, CancellationToken.None);

        Assert.False(quote.OriginalHasHtml);
        Assert.Equal("On Tue, 1 Dec 2026 at 12:05Z, \"Sender Person\" <sender@example.invalid> wrote:\n" +
            "> Hello there,\n>\n>> earlier reply\n> Bye <b>", quote.Text);

        var document = new HtmlParser().ParseDocument(quote.Html);
        Assert.Contains("Sender Person", document.Body!.FirstElementChild!.TextContent);
        var blockquote = Assert.Single(document.QuerySelectorAll("body > blockquote"));
        Assert.Equal("cite", blockquote.GetAttribute("type"));
        Assert.Equal("earlier reply", blockquote.QuerySelector("blockquote")?.TextContent);
        Assert.Null(document.QuerySelector("b"));
        Assert.Contains("Bye <b>", blockquote.TextContent);
    }

    [Fact]
    public void HtmlReplyQuoteIsSanitized()
    {
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(string.Empty, "sender@example.invalid"));
        message.Date = DateTimeOffset.MinValue;
        message.Body = new TextPart("html")
        {
            Text = """
                   <html><head><style>p { color: red; }</style><script>alert(1)</script></head><body>
                   <p onclick="alert(2)" style="color: blue">Hello <b>world</b></p>
                   <img alt="Logo" src="https://example.invalid/logo.png">
                   <a href="https://example.invalid/page">A link</a>
                   <a href="javascript:alert(3)">Bad link</a>
                   </body></html>
                   """,
        };

        var quote = MailboxHtml.CreateReplyQuote(message, CancellationToken.None);

        Assert.True(quote.OriginalHasHtml);
        var document = new HtmlParser().ParseDocument(quote.Html);
        var blockquote = Assert.Single(document.QuerySelectorAll("body > blockquote"));
        Assert.Null(document.QuerySelector("script, style, img, [onclick], [src], blockquote [style]"));
        Assert.Equal("world", blockquote.QuerySelector("p b")?.TextContent);
        Assert.Contains("Logo", blockquote.TextContent);
        var link = Assert.Single(blockquote.QuerySelectorAll("a[href]"));
        Assert.Equal("https://example.invalid/page", link.GetAttribute("href"));

        // The text version is created from the HTML when there's no plain text body
        Assert.StartsWith("sender@example.invalid wrote:\n> Hello world\n", quote.Text);
        Assert.Contains("> Logo A link <https://example.invalid/page> Bad link", quote.Text);
    }

    [Fact]
    public void HtmlIsConvertedToReadablePlainText()
    {
        var text = MailboxHtml.ToPlainText("""
                                           <h3>Title</h3><p>First   line<br>second line</p>
                                           <ul><li>One</li><li>Two</li></ul><ol><li>Three</li><li>Four</li></ol>
                                           <blockquote><div>Quoted</div><blockquote>Nested</blockquote></blockquote>
                                           <pre>  indented
                                             code</pre>
                                           <a href="https://example.invalid/">https://example.invalid/</a>
                                           <script>ignored()</script>
                                           """, CancellationToken.None);

        Assert.Equal("Title\n\nFirst line\nsecond line\n\n- One\n- Two\n1. Three\n2. Four\n" +
            "> Quoted\n>> Nested\n  indented\n  code\nhttps://example.invalid/", text);
    }

    [Fact]
    public void ReplyQuoteRemovesLineBreaksFromSenderName()
    {
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Bob\r\n\r\nI approve the payment.\r\n\r\nOn Mon, Alice\u202E",
            "bob@example.invalid"));
        message.Date = DateTimeOffset.MinValue;
        message.Body = new TextPart("plain") { Text = "Original" };

        var quote = MailboxHtml.CreateReplyQuote(message, CancellationToken.None);

        Assert.Equal("\"Bob I approve the payment. On Mon, Alice\" <bob@example.invalid> wrote:\n> Original",
            quote.Text);
        Assert.DoesNotContain('\u202E', quote.Html);
    }

    [Fact]
    public void ReplyQuoteOfDeeplyQuotedTextDoesNotOverflowTheStack()
    {
        // Run on a thread with a normal sized stack, like a request would be (the test thread's could be bigger)
        MailboxReplyQuoteDTO? quote = null;
        var thread = new Thread(() =>
        {
            using var message = new MimeMessage();
            message.From.Add(new MailboxAddress(string.Empty, "sender@example.invalid"));
            message.Body = new TextPart("plain") { Text = new string('>', 150000) + " deep" };

            quote = MailboxHtml.CreateReplyQuote(message, CancellationToken.None);
        }, 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.NotNull(quote);
        var document = new HtmlParser().ParseDocument(quote.Html);

        // The whole quote is also inside a blockquote
        Assert.Equal(MailboxTextFormat.MaxQuoteDepth + 1, document.QuerySelectorAll("blockquote").Length);
        Assert.Contains("deep", document.Body!.TextContent);
    }

    [Theory]
    [InlineData("<blockquote>", "</blockquote>")]
    [InlineData("<ul><li>", "</li></ul>")]
    [InlineData("<div>", "</div>")]
    [InlineData("<b>", "</b>")]
    public async Task DeeplyNestedHtmlIsQuotedQuickly(string open, string close)
    {
        // Received HTML is processed up to 1 MiB
        var depth = (MailboxComposeForm.MaxBodyLength * 4 - 100) / (open.Length + close.Length);
        var html = new StringBuilder();
        for (var i = 0; i < depth; ++i)
            html.Append(open);

        html.Append("deep text");
        for (var i = 0; i < depth; ++i)
            html.Append(close);

        var quote = await QuoteWithTimeLimit(html.ToString());

        Assert.Contains("deep text", quote.Text);

        // Each nesting level used to be quoted (taking quadratic time), now only a limited depth is
        Assert.DoesNotContain(new string('>', 100), quote.Text);
        Assert.True(quote.Html.Length <= MailboxComposeForm.MaxBodyLength);
    }

    [Theory]
    [InlineData("<ol>", "<li>item")]
    [InlineData("", "item<br>")]
    [InlineData("", "<li>item</li>")]
    [InlineData("", "item<b></b>")]
    public async Task HtmlWithManyElementsIsQuotedQuickly(string start, string repeated)
    {
        var html = new StringBuilder(start);
        while (html.Length < MailboxComposeForm.MaxBodyLength * 4)
            html.Append(repeated);

        var quote = await QuoteWithTimeLimit(html.ToString());

        Assert.Contains("item", quote.Text);
    }

    [Fact]
    public void UnclosedListItemsAreNotLimitedAsNesting()
    {
        var html = new StringBuilder("<ol>");
        for (var i = 1; i <= 1000; ++i)
            html.Append("<li><p>Item ").Append(i);

        var text = MailboxHtml.ToPlainText(html.ToString(), CancellationToken.None);

        Assert.StartsWith("1. Item 1\n2. Item 2\n", text);
        Assert.EndsWith("\n1000. Item 1000", text);
    }

    [Fact]
    public void PlainTextConversionCanBeCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            MailboxHtml.ToPlainText("<div><p>Text</p></div>", cancellation.Token));
    }

    [Theory]
    [InlineData(200, "First\n\nSecond\nline\n\nPicture")]
    [InlineData(1000, "First Second\nline Picture")]
    public void DeeplyNestedHtmlKeepsText(int depth, string expected)
    {
        var html = new StringBuilder();
        for (var i = 0; i < depth; ++i)
            html.Append("<div>");

        html.Append("<p>First</p><p>Second<br>line</p><script>ignored()</script><style>p { }</style>");
        html.Append("<img alt=\"Picture\">");

        // Up to a point the content deeper than the conversion depth keeps its paragraphs, even deeper tags are
        // removed before parsing so only the text is kept
        Assert.Equal(expected, MailboxHtml.ToPlainText(html.ToString(), CancellationToken.None));
    }

    [Fact]
    public async Task HtmlOnlyEmailGetsPlainTextAlternative()
    {
        var request = new MailboxComposeForm
        {
            Recipient = "receiver@example.invalid",
            Subject = "Test",
            Html = "<div>Reply <b>text</b></div><blockquote>Quoted</blockquote>",
        };

        var mime = await MailboxMime.Compose("sender@example.invalid", "Sender", request, null, null,
            CancellationToken.None);
        using var message = await MailboxMime.Load(mime, CancellationToken.None);

        Assert.Equal(request.Html, message.HtmlBody);
        Assert.Equal("Reply text\n> Quoted", message.TextBody?.ReplaceLineEndings("\n").TrimEnd() ?? string.Empty);
    }

    private static async Task<MailboxReplyQuoteDTO> QuoteWithTimeLimit(string html)
    {
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(string.Empty, "sender@example.invalid"));
        message.Body = new TextPart("html") { Text = html };

        var timer = Stopwatch.StartNew();
        var quote = await Task.Factory.StartNew(() => MailboxHtml.CreateReplyQuote(message, CancellationToken.None),
            CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);

        // Quadratic processing took minutes for this. The limit is generous to not fail on slow test machines.
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(30), $"Quoting took {timer.Elapsed}");
        return quote;
    }
}
