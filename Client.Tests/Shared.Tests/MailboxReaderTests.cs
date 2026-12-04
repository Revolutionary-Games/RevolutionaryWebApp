namespace RevolutionaryWebApp.Client.Tests.Shared.Tests;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using BlazorPagination;
using BlazorPro.BlazorSize;
using Bunit;
using Client.Shared.Mailboxes;
using RevolutionaryWebApp.Shared;
using RevolutionaryWebApp.Shared.Models;
using RevolutionaryWebApp.Shared.Models.Enums;
using RichardSzalay.MockHttp;
using Xunit;

public class MailboxReaderTests : BunitContext
{
    /// <summary>
    ///   The components chain multiple HTTP requests before rendering, which can exceed the default wait time on slow
    ///   CI machines
    /// </summary>
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task RawSourceIncludesHeadersAndRendersAsText()
    {
        var http = Services.AddMockHttpClient();
        const string endpoint = "/api/v1/Mailboxes/7/folders/1/messages/1";
        const string rawSource = "Subject: Test message\nContent-Type: text/html\n\n<p>Raw body</p>";
        var source = http.When(endpoint + "/source")
            .WithHeaders(AppInfo.MailboxContentRequestHeader, AppInfo.MailboxContentRequestValue)
            .Respond("text/plain", rawSource);
        var content = Render<MailboxMessageContent>(parameters => parameters
            .Add(component => component.Endpoint, endpoint)
            .Add(component => component.Message, new MailboxMessageDTO
            {
                HasRawSource = true, ContentUnavailable = "The email is not in a readable MIME format.",
            }));

        Assert.Equal(0, http.GetMatchCount(source));
        await content.FindAll("button").Single(button => button.TextContent.Trim() == "View raw source").ClickAsync();
        Assert.Equal(rawSource, content.Find("pre").TextContent);
        Assert.Empty(content.FindAll("pre p"));

        await content.FindAll("button").Single(button => button.TextContent.Trim() == "Close raw source").ClickAsync();
        Assert.Empty(content.FindAll("pre"));
    }

    [Fact]
    public async Task HtmlAndAttachmentRequestsUseSandboxAndRequireImageOptIn()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var http = Services.AddMockHttpClient();
        const string endpoint = "/api/v1/Mailboxes/7/folders/1/messages/1";
        var hiddenImages = http.When(endpoint + "/html").WithQueryString("images", "false")
            .WithHeaders(AppInfo.MailboxContentRequestHeader, AppInfo.MailboxContentRequestValue)
            .RespondJson(new MailboxHtmlPreviewDTO { Document = "<p>Message</p>" });
        const string visibleImageDocument = "<img src=\"https://example.invalid/picture\">";
        var visibleImages = http.When(endpoint + "/html").WithQueryString("images", "true")
            .WithHeaders(AppInfo.MailboxContentRequestHeader, AppInfo.MailboxContentRequestValue)
            .RespondJson(new MailboxHtmlPreviewDTO { Document = visibleImageDocument });
        var attachment = http.When(endpoint + "/attachments/0")
            .WithHeaders(AppInfo.MailboxContentRequestHeader, AppInfo.MailboxContentRequestValue)
            .Respond("text/plain", "Attachment");
        var content = Render<MailboxMessageContent>(parameters => parameters
            .Add(component => component.Endpoint, endpoint)
            .Add(component => component.Message, new MailboxMessageDTO
            {
                HasHtml = true,
                Attachments = [new MailboxAttachmentDTO { Index = 0, FileName = "notes.txt", CanPreview = true }],
            }));

        await content.WaitForAssertionAsync(() => Assert.Equal(string.Empty,
            content.Find("iframe[title='Email content']").GetAttribute("sandbox")), WaitTimeout);
        Assert.Equal(1, http.GetMatchCount(hiddenImages));
        Assert.Equal(0, http.GetMatchCount(visibleImages));

        await content.FindAll("button").Single(button => button.TextContent.Trim() == "Load images").ClickAsync();
        Assert.Equal(1, http.GetMatchCount(visibleImages));
        var frame = content.Find("iframe[title='Email content']");
        Assert.Equal(string.Empty, frame.GetAttribute("sandbox"));
        Assert.Equal(visibleImageDocument, frame.GetAttribute("srcdoc"));

        await content.FindAll("button").Single(button => button.TextContent.Trim() == "View").ClickAsync();
        await content.WaitForAssertionAsync(() => Assert.Equal(string.Empty,
            content.Find("iframe[title='Attachment notes.txt']").GetAttribute("sandbox")), WaitTimeout);
        await content.FindAll("button").Single(button => button.TextContent.Trim() == "Download").ClickAsync();
        Assert.Equal(2, http.GetMatchCount(attachment));
        JSInterop.VerifyInvoke("downloadFileFromBytes");
    }

    [Fact]
    public async Task DisplayingLinkDestinationsDoesNotOpenThem()
    {
        const string destination = "https://example.invalid/page";
        JSInterop.SetupVoid("openMailboxLink", destination).SetVoidResult();
        var http = Services.AddMockHttpClient();
        const string endpoint = "/api/v1/Mailboxes/7/folders/1/messages/1";
        http.When(endpoint + "/html").WithQueryString("images", "false")
            .RespondJson(new MailboxHtmlPreviewDTO { Document = "<p>Message</p>", Links = [destination] });
        var content = Render<MailboxMessageContent>(parameters => parameters
            .Add(component => component.Endpoint, endpoint)
            .Add(component => component.Message, new MailboxMessageDTO { HasHtml = true }));

        var showLinks = await content.WaitForElementAsync("button[aria-expanded='false']", WaitTimeout);
        Assert.Equal("Show links", showLinks.TextContent.Trim());
        Assert.Empty(content.FindAll("ul[aria-label='Email link destinations']"));
        await showLinks.ClickAsync();

        var destinations = content.Find("ul[aria-label='Email link destinations']");
        Assert.Empty(destinations.QuerySelectorAll("[href]"));
        Assert.Empty(JSInterop.Invocations);

        await destinations.QuerySelector("button")!.ClickAsync();
        Assert.Equal(destination, JSInterop.VerifyInvoke("openMailboxLink").Arguments.Single());
    }

    [Fact]
    public async Task OpensMessageWithSameIdAsFolderAndUpdatesReadHighlight()
    {
        ComponentFactories.AddStub<MediaQuery>();
        JSInterop.SetupVoid("scrollToElement", "mailbox-message-view", true, "start").SetVoidResult();
        JSInterop.SetupVoid("registerDragDataSource",
                invocation => Equals(invocation.Arguments[1], "application/x-revolutionary-mailbox-messages"))
            .SetVoidResult();
        var http = Services.AddMockHttpClient();
        const string endpoint = "/api/v1/Mailboxes/7";
        http.When(endpoint).RespondJson(new MailboxInfo { Id = 7, Name = "Support", Active = true });
        http.When(endpoint + "/folders").RespondJson(new[]
        {
            new MailboxFolderDTO
            {
                Id = 1, Name = "Inbox", FullName = "INBOX", Selectable = true, Kind = MailboxFolderKind.Inbox,
            },
        });

        var message = new MailboxMessageDTO { Id = 1, Subject = "New mail", Text = "Message body" };
        var results = new PagedResult<MailboxMessageInfo>
        {
            CurrentPage = 1,
            PageCount = 1,
            Results = [message, new MailboxMessageInfo { Id = 2, Subject = "Old mail", IsRead = true }],
        };
        http.When(endpoint + "/folders/1/messages").Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(results),
        });
        http.When(endpoint + "/folders/1/messages/1").RespondJson(message);
        http.When(HttpMethod.Put, endpoint + "/messages/1/read").Respond(_ =>
        {
            message.IsRead = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var reader = Render<MailboxReader>(parameters => parameters.Add(component => component.MailboxId, 7));
        await reader.WaitForAssertionAsync(() =>
        {
            Assert.Equal(2, reader.FindAll("tbody tr").Count);
            Assert.Contains("New mail", reader.Find("tbody tr.table-info").TextContent);
        }, WaitTimeout);

        await reader.FindAll("tbody button").Single(button => button.TextContent.Trim() == "New mail").ClickAsync();

        await reader.WaitForAssertionAsync(() =>
        {
            Assert.Contains("Message body", reader.Find("section").TextContent);
            Assert.Contains("New mail", reader.Find("tbody tr.table-active").TextContent);
            Assert.Empty(reader.FindAll("tbody tr.table-info"));
        }, WaitTimeout);

        JSInterop.VerifyInvoke("scrollToElement");
        JSInterop.VerifyInvoke("registerDragDataSource");
    }
}
