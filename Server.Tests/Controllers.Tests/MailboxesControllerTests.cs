namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using NSubstitute;
using Server.Authorization;
using Server.Controllers;
using Server.Models;
using Server.Models.Mailboxes;
using Server.Services;
using Server.Services.Mailboxes;
using Shared;
using Shared.Forms;
using Shared.Models;
using Shared.Models.Enums;
using Xunit;

public class MailboxesControllerTests
{
    [Theory]
    [InlineData(nameof(MailboxesController.ShowHtml))]
    [InlineData(nameof(MailboxesController.Attachment))]
    [InlineData(nameof(MailboxesController.GetRawSource))]
    public async Task PrivateContentRequiresMailboxHeaderAndCsrfToken(string action)
    {
        var metadata = typeof(MailboxesController).GetMethod(action)!.GetCustomAttributes(true);
        var endpoint = new Endpoint(null, new EndpointMetadataCollection(metadata), action);
        var verifier = Substitute.For<ITokenVerifier>();
        var reader = new User("reader@example.invalid", "reader");
        verifier.IsValidCSRFToken("valid-token", reader).Returns(true);
        var middleware = new CSRFCheckerMiddleware(verifier);

        await using var deniedBody = new MemoryStream();
        var directRequest = CreateRequest(endpoint, reader);
        directRequest.Response.Body = deniedBody;
        directRequest.Request.QueryString = new QueryString("?getDangerous=true");
        await middleware.InvokeAsync(directRequest, _ => throw new InvalidOperationException("Request was allowed."));
        Assert.Equal(StatusCodes.Status403Forbidden, directRequest.Response.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", directRequest.Response.ContentType);
        deniedBody.Position = 0;
        using var denial = new StreamReader(deniedBody);
        Assert.Contains("/mailboxes", await denial.ReadToEndAsync());

        var fetch = CreateRequest(endpoint, reader);
        fetch.Request.Headers[AppInfo.MailboxContentRequestHeader] = AppInfo.MailboxContentRequestValue;
        await middleware.InvokeAsync(fetch, _ => throw new InvalidOperationException("Request bypassed CSRF."));
        Assert.Equal(StatusCodes.Status400BadRequest, fetch.Response.StatusCode);

        var accepted = CreateRequest(endpoint, reader);
        accepted.Request.Headers[AppInfo.MailboxContentRequestHeader] = AppInfo.MailboxContentRequestValue;
        accepted.Request.Headers["X-CSRF-Token"] = "valid-token";
        await middleware.InvokeAsync(accepted, context =>
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        Assert.Equal(StatusCodes.Status204NoContent, accepted.Response.StatusCode);
        Assert.Equal("nosniff", accepted.Response.Headers.XContentTypeOptions);
        Assert.Equal("no-store", accepted.Response.Headers.CacheControl);
    }

    [Theory]
    [InlineData(false, GroupType.User)]
    [InlineData(false, GroupType.Admin)]
    [InlineData(true, GroupType.User)]
    public async Task MailboxGrantIsRequiredForListingAndDirectContentAccess(bool sent, GroupType outsiderGroup)
    {
        await using var database = CreateDatabase();
        var reader = new User("reader@example.invalid", "reader");
        var outsider = new User("outsider@example.invalid", "outsider");
        var mailbox = new Mailbox("Support")
        {
            Address = "support@example.invalid",
            SourceId = Guid.NewGuid(),
            SendingEnabled = true,
            Grants = [new MailboxGrant { User = reader }],
        };
        const string plainText = "Private message body";
        const string formattedText = "Private formatted body";
        const string attachmentText = "Private attachment bytes";
        var attachmentBytes = System.Text.Encoding.UTF8.GetBytes(attachmentText);
        var body = new BodyBuilder { TextBody = plainText, HtmlBody = $"<p>{formattedText}</p>" };
        body.Attachments.Add("notes.txt", attachmentBytes, new ContentType("text", "plain"));
        using var email = new MimeMessage();
        email.Body = body.ToMessageBody();
        email.Subject = "Private email";
        using var stream = new MemoryStream();
        await email.WriteToAsync(stream);

        var folder = new MailboxFolder { Mailbox = mailbox, SourceId = mailbox.SourceId, Selectable = true };
        var message = new MailboxMessage
        {
            Folder = folder, Uid = 1, Subject = email.Subject, SizeBytes = stream.Length, Mime = stream.ToArray(),
        };
        var delivery = new MailboxDelivery
        {
            Mailbox = mailbox, SourceId = mailbox.SourceId, Subject = email.Subject, Mime = message.Mime,
            SentAt = DateTime.UtcNow, Status = MailboxDeliveryStatus.Sent,
        };
        await database.Users.AddAsync(outsider);
        await database.MailboxMessages.AddAsync(message);
        await database.MailboxDeliveries.AddAsync(delivery);
        await database.SaveChangesAsync();
        var folderId = sent ? 0 : folder.Id;
        var messageId = sent ? delivery.Id : message.Id;

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build(), NullLogger<MailboxConnections>.Instance);
        var outbox = new MailboxOutbox(database, connections, NullLogger<MailboxOutbox>.Instance);
        var controller = new MailboxesController(database, cache, outbox,
            Substitute.For<IMailboxFolderManager>(), NullLogger<MailboxesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        reader.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));
        outsider.ForceResolveGroupsForTesting(new CachedUserGroups(outsiderGroup));
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = outsider;
        var token = CancellationToken.None;

        Assert.Empty(await controller.List(token));
        await AssertContentDenied();

        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = reader;
        var allowed = Assert.Single(await controller.List(token));
        Assert.Equal(1, allowed.UnreadCount);
        Assert.Equal(stream.Length, allowed.SizeBytes);
        Assert.False(allowed.CanSend);
        var details = await controller.GetMessage(mailbox.Id, folderId, messageId, token);
        Assert.Equal("Private email", details.Value?.Subject);
        Assert.Equal(plainText, details.Value?.Text);
        Assert.True(details.Value?.HasRawSource);
        var source = Assert.IsType<FileContentResult>(await controller.GetRawSource(mailbox.Id, folderId, messageId,
            token));
        Assert.Equal("text/plain; charset=utf-8", source.ContentType);
        Assert.Equal(stream.ToArray(), source.FileContents);
        var html = (await controller.ShowHtml(mailbox.Id, folderId, messageId, false, token)).Value;
        Assert.NotNull(html);
        Assert.Contains(formattedText, html.Document);
        var preview = Assert.IsType<ContentResult>(
            await controller.Attachment(mailbox.Id, folderId, messageId, 0, true, token));
        Assert.Contains(attachmentText, preview.Content);
        var download = Assert.IsType<FileContentResult>(
            await controller.Attachment(mailbox.Id, folderId, messageId, 0, false, token));
        Assert.Equal(attachmentBytes, download.FileContents);
        Assert.IsType<ForbidResult>(await controller.Send(mailbox.Id, new MailboxComposeForm(), null, token));

        database.MailboxGrants.Remove(mailbox.Grants.Single());
        await database.SaveChangesAsync();
        Assert.IsType<NotFoundResult>((await controller.Get(mailbox.Id, token)).Result);
        await AssertContentDenied();

        async Task AssertContentDenied()
        {
            var result = await controller.GetMessage(mailbox.Id, folderId, messageId, token);
            Assert.IsType<NotFoundResult>(result.Result);
            Assert.IsType<NotFoundResult>(await controller.GetRawSource(mailbox.Id, folderId, messageId, token));
            var htmlResult = await controller.ShowHtml(mailbox.Id, folderId, messageId, true, token);
            Assert.IsType<NotFoundResult>(htmlResult.Result);
            Assert.IsType<NotFoundResult>(await controller.Attachment(mailbox.Id, folderId, messageId, 0, true, token));
            Assert.IsType<NotFoundResult>(await controller.Attachment(mailbox.Id, folderId, messageId, 0, false,
                token));
        }
    }

    [Fact]
    public async Task UnreadCountExcludesSpamAndSentFolders()
    {
        await using var database = CreateDatabase();
        var reader = new User("reader@example.invalid", "reader");
        var mailbox = new Mailbox("Support")
        {
            Address = "support@example.invalid",
            SourceId = Guid.NewGuid(),
            Grants = [new MailboxGrant { User = reader }],
        };

        long uid = 0;
        foreach (var kind in new[]
                 {
                     MailboxFolderKind.Inbox, MailboxFolderKind.Other, MailboxFolderKind.Junk, MailboxFolderKind.Sent,
                 })
        {
            var folder = new MailboxFolder
                { Mailbox = mailbox, SourceId = mailbox.SourceId, Selectable = true, Kind = kind };

            // One unread and one read message per folder
            await database.MailboxMessages.AddAsync(new MailboxMessage
                { Folder = folder, Uid = ++uid, Subject = $"Unread {kind}", Mime = [] });
            await database.MailboxMessages.AddAsync(new MailboxMessage
                { Folder = folder, Uid = ++uid, Subject = $"Read {kind}", Mime = [], IsRead = true });
        }

        await database.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = CreateController(database, cache, reader, GroupType.User);

        var info = Assert.Single(await controller.List(CancellationToken.None));

        // Only the inbox and the custom folder unread messages count
        Assert.Equal(2, info.UnreadCount);
    }

    [Fact]
    public async Task AdminSettingsOmitStoredCredentials()
    {
        await using var database = CreateDatabase();
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build(), NullLogger<MailboxConnections>.Instance);
        var controller = new MailboxSettingsController(database, connections,
            NullLogger<MailboxSettingsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var admin = new User("admin@example.invalid", "admin");
        await database.Users.AddAsync(admin);
        await database.SaveChangesAsync();
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = admin;
        const string password = "test mailbox password";
        var token = CancellationToken.None;

        Assert.IsType<OkObjectResult>(await controller.Create(new MailboxSettingsForm
        {
            Name = "Support",
            Address = "support@example.invalid",
            ImapHost = "mail.example.invalid",
            Password = password,
        }, token));

        var mailbox = await database.Mailboxes.SingleAsync(mailbox => mailbox.Address != null, token);
        Assert.NotNull(mailbox.ProtectedPassword);
        Assert.NotEqual(password, mailbox.ProtectedPassword);
        var dto = Assert.Single(await controller.List(token));
        var json = System.Text.Json.JsonSerializer.Serialize(dto);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(mailbox.ProtectedPassword, json);
        Assert.Single(await database.AdminActions.ToListAsync(token));
    }

    private static ApplicationDbContext CreateDatabase()
    {
        return new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    }

    private static MailboxesController CreateController(ApplicationDbContext database, IMemoryCache cache, User user,
        GroupType group)
    {
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build(), NullLogger<MailboxConnections>.Instance);
        var outbox = new MailboxOutbox(database, connections, NullLogger<MailboxOutbox>.Instance);
        var controller = new MailboxesController(database, cache, outbox,
            Substitute.For<IMailboxFolderManager>(), NullLogger<MailboxesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        user.ForceResolveGroupsForTesting(new CachedUserGroups(group));
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = user;
        return controller;
    }

    private static DefaultHttpContext CreateRequest(Endpoint endpoint, User reader)
    {
        var context = new DefaultHttpContext();
        context.SetEndpoint(endpoint);
        context.Items[AppInfo.CurrentUserMiddlewareKey] = reader;
        context.Items[AppInfo.CSRFNeededName] = true;
        return context;
    }
}
