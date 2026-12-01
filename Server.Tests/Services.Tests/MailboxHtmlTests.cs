namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Html.Parser;
using MimeKit;
using Server.Services.Mailboxes;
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
}
