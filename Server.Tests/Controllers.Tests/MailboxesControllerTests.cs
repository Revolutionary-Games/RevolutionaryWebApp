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

    [Fact]
    public async Task MailboxGrantIsRequiredForListingAndDirectContentAccess()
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
        var folder = new MailboxFolder { Mailbox = mailbox, SourceId = mailbox.SourceId, Selectable = true };
        var message = new MailboxMessage { Folder = folder, Uid = 1, Subject = "Private email", SizeBytes = 10 };
        await database.Users.AddAsync(outsider);
        await database.MailboxMessages.AddAsync(message);
        await database.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build());
        var outbox = new MailboxOutbox(database, connections, NullLogger<MailboxOutbox>.Instance);
        var controller = new MailboxesController(database, cache, outbox, NullLogger<MailboxesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        reader.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));
        outsider.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.Admin));
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = outsider;
        var token = CancellationToken.None;

        Assert.Empty(await controller.List(token));
        Assert.IsType<NotFoundResult>((await controller.GetMessage(mailbox.Id, folder.Id, message.Id, token)).Result);
        Assert.IsType<NotFoundResult>(await controller.ShowHtml(mailbox.Id, folder.Id, message.Id, true, token));
        Assert.IsType<NotFoundResult>(await controller.Attachment(mailbox.Id, folder.Id, message.Id, 0, false, token));

        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = reader;
        var allowed = Assert.Single(await controller.List(token));
        Assert.Equal(1, allowed.UnreadCount);
        Assert.Equal(10, allowed.SizeBytes);
        Assert.False(allowed.CanSend);
        var details = await controller.GetMessage(mailbox.Id, folder.Id, message.Id, token);
        Assert.Equal("Private email", details.Value?.Subject);
        Assert.IsType<ForbidResult>(await controller.Send(mailbox.Id, new MailboxComposeForm(), null, token));

        database.MailboxGrants.Remove(mailbox.Grants.Single());
        await database.SaveChangesAsync();
        Assert.IsType<NotFoundResult>((await controller.Get(mailbox.Id, token)).Result);
    }

    [Fact]
    public async Task AdminSettingsOmitStoredCredentials()
    {
        await using var database = CreateDatabase();
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build());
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

    private static DefaultHttpContext CreateRequest(Endpoint endpoint, User reader)
    {
        var context = new DefaultHttpContext();
        context.SetEndpoint(endpoint);
        context.Items[AppInfo.CurrentUserMiddlewareKey] = reader;
        context.Items[AppInfo.CSRFNeededName] = true;
        return context;
    }
}
