namespace RevolutionaryWebApp.Client.Tests.Shared.Tests;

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
    public async Task HtmlAndAttachmentRequestsIncludeMailboxHeader()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var http = Services.AddMockHttpClient();
        const string endpoint = "/api/v1/Mailboxes/7/folders/1/messages/1";
        http.When(endpoint + "/html")
            .WithHeaders(AppInfo.MailboxContentRequestHeader, AppInfo.MailboxContentRequestValue)
            .Respond("text/plain", "<p>Message</p>");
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

        await content.WaitForAssertionAsync(() => Assert.Single(content.FindAll("iframe[title='Email content']")));
        await content.FindAll("button").Single(button => button.TextContent.Trim() == "View").ClickAsync();
        await content.WaitForAssertionAsync(() =>
            Assert.Single(content.FindAll("iframe[title='Attachment notes.txt']")));
        await content.FindAll("button").Single(button => button.TextContent.Trim() == "Download").ClickAsync();
        Assert.Equal(2, http.GetMatchCount(attachment));
        JSInterop.VerifyInvoke("downloadFileFromBytes");
    }

    [Fact]
    public async Task OpensMessageWithSameIdAsFolderAndUpdatesReadHighlight()
    {
        ComponentFactories.AddStub<MediaQuery>();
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
        });

        await reader.FindAll("tbody button").Single(button => button.TextContent.Trim() == "New mail").ClickAsync();

        await reader.WaitForAssertionAsync(() =>
        {
            Assert.Contains("Message body", reader.Find("section").TextContent);
            Assert.Contains("New mail", reader.Find("tbody tr.table-active").TextContent);
            Assert.Empty(reader.FindAll("tbody tr.table-info"));
        });
    }
}
