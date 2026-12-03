namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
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
using Server.Controllers;
using Server.Jobs.RegularlyScheduled;
using Server.Models;
using Server.Models.Mailboxes;
using Server.Services.Mailboxes;
using Shared;
using Shared.Forms;
using Shared.Models;
using Shared.Models.Enums;
using Xunit;

public class NotifyNewMailboxMessagesJobTests
{
    [Fact]
    public async Task NewEmailsAreMergedUntilTheNotificationIsRead()
    {
        await using var database = CreateDatabase();
        var (mailbox, inbox, reader, _) = await CreateMailbox(database);
        await AddMessage(database, inbox, "Before subscribing");
        await SetNotifications(database, mailbox, reader, true);

        var job = new NotifyNewMailboxMessagesJob(NullLogger<NotifyNewMailboxMessagesJob>.Instance, database);
        await job.Execute(CancellationToken.None);
        Assert.Empty(await database.UserNotifications.ToListAsync());

        await AddMessage(database, inbox, "First");
        await job.Execute(CancellationToken.None);
        var notification = Assert.Single(await database.UserNotifications.ToListAsync());
        Assert.Equal(reader.Id, notification.UserId);
        Assert.Equal(UserNotificationType.MailboxNewMail, notification.Type);
        Assert.Equal(1, notification.CombinedCount);
        Assert.Equal("New email in Support: First", notification.Message);
        Assert.Equal($"/mailboxes/{mailbox.Id}", notification.TargetPath);

        // Running again without new emails must not change anything
        await job.Execute(CancellationToken.None);
        Assert.Equal(1, (await database.UserNotifications.SingleAsync()).CombinedCount);

        await AddMessage(database, inbox, "Second");
        await AddMessage(database, inbox, "Third");
        await job.Execute(CancellationToken.None);
        notification = Assert.Single(await database.UserNotifications.ToListAsync());
        Assert.Equal(3, notification.CombinedCount);
        Assert.Equal("3 new emails in Support.", notification.Message);

        notification.ReadAt = DateTime.UtcNow;
        await database.SaveChangesAsync();
        await AddMessage(database, inbox, "After reading");
        await job.Execute(CancellationToken.None);
        var notifications = await database.UserNotifications.OrderBy(item => item.Id).ToListAsync();
        Assert.Equal(2, notifications.Count);
        Assert.Null(notifications[1].ReadAt);
        Assert.Equal(1, notifications[1].CombinedCount);
        Assert.Equal("New email in Support: After reading", notifications[1].Message);
    }

    [Fact]
    public async Task OnlyNewUnreadInboxEmailsForSubscribersAreNotified()
    {
        await using var database = CreateDatabase();
        var (mailbox, inbox, reader, other) = await CreateMailbox(database);
        var junk = new MailboxFolder
        {
            Mailbox = mailbox, SourceId = mailbox.SourceId, Kind = MailboxFolderKind.Junk, Selectable = true,
        };
        await database.MailboxFolders.AddAsync(junk);
        await SetNotifications(database, mailbox, reader, true);

        await AddMessage(database, junk, "Spam");
        await AddMessage(database, inbox, "Already read", isRead: true);
        await AddMessage(database, inbox, "Deleted", deleted: true);
        await AddMessage(database, inbox, "Old resync", receivedAt: DateTime.UtcNow.AddDays(-3));

        var job = new NotifyNewMailboxMessagesJob(NullLogger<NotifyNewMailboxMessagesJob>.Instance, database);
        await job.Execute(CancellationToken.None);
        Assert.Empty(await database.UserNotifications.ToListAsync());

        // Skipped emails are not reconsidered later
        await AddMessage(database, inbox, "Wanted");
        await job.Execute(CancellationToken.None);
        var notification = Assert.Single(await database.UserNotifications.ToListAsync());
        Assert.Equal(1, notification.CombinedCount);
        Assert.Equal(reader.Id, notification.UserId);
        Assert.DoesNotContain(await database.UserNotifications.ToListAsync(), item => item.UserId == other.Id);
    }

    [Fact]
    public async Task DisablingOrLosingAccessStopsNotifications()
    {
        await using var database = CreateDatabase();
        var (mailbox, inbox, reader, other) = await CreateMailbox(database);
        await SetNotifications(database, mailbox, reader, true);
        await SetNotifications(database, mailbox, other, true);
        var job = new NotifyNewMailboxMessagesJob(NullLogger<NotifyNewMailboxMessagesJob>.Instance, database);

        await SetNotifications(database, mailbox, reader, false);
        database.MailboxGrants.RemoveRange(await database.MailboxGrants.Where(grant => grant.UserId == other.Id)
            .ToListAsync());
        await database.SaveChangesAsync();

        await AddMessage(database, inbox, "Nobody should hear about this");
        await job.Execute(CancellationToken.None);
        Assert.Empty(await database.UserNotifications.ToListAsync());
    }

    [Fact]
    public async Task OnlyUsersWithAccessCanChangeNotifications()
    {
        await using var database = CreateDatabase();
        var (mailbox, _, reader, _) = await CreateMailbox(database);
        var outsider = new User("outsider@example.invalid", "outsider");
        await database.Users.AddAsync(outsider);
        await database.SaveChangesAsync();

        var denied = await SetNotifications(database, mailbox, outsider, true);
        Assert.IsType<NotFoundResult>(denied);

        Assert.IsType<OkResult>(await SetNotifications(database, mailbox, reader, true));
        var controller = CreateController(database, reader);
        var info = await controller.Get(mailbox.Id, CancellationToken.None);
        Assert.True(info.Value?.NotifyNewMail);

        mailbox.Archived = true;
        await database.SaveChangesAsync();
        Assert.IsType<NotFoundResult>(await SetNotifications(database, mailbox, reader, false));
    }

    private static ApplicationDbContext CreateDatabase()
    {
        return new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    }

    private static async Task<(Mailbox Mailbox, MailboxFolder Inbox, User Reader, User Other)> CreateMailbox(
        ApplicationDbContext database)
    {
        var reader = new User("reader@example.invalid", "reader");
        var other = new User("other@example.invalid", "other");
        var mailbox = new Mailbox("Support")
        {
            Address = "support@example.invalid",
            SourceId = Guid.NewGuid(),
            Grants = [new MailboxGrant { User = reader }, new MailboxGrant { User = other }],
        };
        var inbox = new MailboxFolder
        {
            Mailbox = mailbox, SourceId = mailbox.SourceId, Kind = MailboxFolderKind.Inbox, Selectable = true,
        };
        await database.MailboxFolders.AddAsync(inbox);
        await database.SaveChangesAsync();
        return (mailbox, inbox, reader, other);
    }

    private static async Task AddMessage(ApplicationDbContext database, MailboxFolder folder, string subject,
        bool isRead = false, bool deleted = false, DateTime? receivedAt = null)
    {
        var uid = await database.MailboxMessages.CountAsync() + 1;
        await database.MailboxMessages.AddAsync(new MailboxMessage
        {
            Folder = folder, Uid = uid, Subject = subject, IsRead = isRead, RemoteDeleted = deleted,
            ReceivedAt = receivedAt ?? DateTime.UtcNow,
        });
        await database.SaveChangesAsync();
    }

    private static MailboxesController CreateController(ApplicationDbContext database, User user)
    {
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build(), NullLogger<MailboxConnections>.Instance);
        var outbox = new MailboxOutbox(database, connections, NullLogger<MailboxOutbox>.Instance);
        var controller = new MailboxesController(database, new MemoryCache(new MemoryCacheOptions()), outbox,
            Substitute.For<IMailboxFolderManager>(), NullLogger<MailboxesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        user.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = user;
        return controller;
    }

    private static Task<IActionResult> SetNotifications(ApplicationDbContext database, Mailbox mailbox, User user,
        bool enabled)
    {
        return CreateController(database, user).SetNewMailNotifications(mailbox.Id,
            new MailboxNotificationChange { Enabled = enabled }, CancellationToken.None);
    }
}
