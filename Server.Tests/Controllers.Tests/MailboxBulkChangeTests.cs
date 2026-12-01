namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Controllers;
using Server.Models;
using Server.Models.Mailboxes;
using Server.Services.Mailboxes;
using Shared;
using Shared.Forms;
using Shared.Models;
using Shared.Models.Enums;
using Xunit;

public sealed class MailboxBulkChangeTests : IClassFixture<RealUnitTestDatabaseFixture>, IAsyncLifetime, IDisposable
{
    private readonly ApplicationDbContext database;
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly string testId = Guid.NewGuid().ToString("N");

    private User reader = null!;
    private User outsider = null!;
    private Mailbox mailbox = null!;
    private Mailbox otherMailbox = null!;
    private MailboxFolder inbox = null!;
    private MailboxFolder junk = null!;
    private MailboxFolder archive = null!;
    private MailboxFolder otherFolder = null!;

    public MailboxBulkChangeTests(RealUnitTestDatabaseFixture fixture)
    {
        database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.GetConnectionStringForAdditionalDatabase()).UseSnakeCaseNamingConvention().Options);
    }

    public async Task InitializeAsync()
    {
        reader = new User($"reader-{testId}@example.invalid", $"reader-{testId}")
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };
        outsider = new User($"outsider-{testId}@example.invalid", $"outsider-{testId}")
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };
        reader.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));
        outsider.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));

        mailbox = new Mailbox($"Support {testId}")
        {
            Address = $"support-{testId}@example.invalid",
            SourceId = Guid.NewGuid(),
            Grants = [new MailboxGrant { User = reader }],
        };
        otherMailbox = new Mailbox($"Other {testId}")
        {
            Address = $"other-{testId}@example.invalid",
            SourceId = Guid.NewGuid(),
            Grants = [new MailboxGrant { User = reader }],
        };

        inbox = CreateFolder(mailbox, "INBOX", MailboxFolderKind.Inbox);
        junk = CreateFolder(mailbox, "Junk", MailboxFolderKind.Junk);
        archive = CreateFolder(mailbox, "Archive", MailboxFolderKind.Other);
        otherFolder = CreateFolder(otherMailbox, "Archive", MailboxFolderKind.Other);

        await database.Users.AddAsync(reader);
        await database.Users.AddAsync(outsider);
        await database.Mailboxes.AddAsync(mailbox);
        await database.Mailboxes.AddAsync(otherMailbox);
        await database.MailboxFolders.AddRangeAsync(inbox, junk, archive, otherFolder);
        await database.SaveChangesAsync();
    }

    [Fact]
    public async Task ReadStateChangesOnlyAffectAccessibleChangeableMessages()
    {
        var first = await AddMessage(inbox, false);
        var second = await AddMessage(inbox, true);
        var pending = await AddMessage(inbox, false, MailboxFolderKind.Junk);
        var foreign = await AddMessage(otherFolder, false);
        var controller = CreateController(reader);

        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkRead,
            MessageIds = [first.Id, second.Id, pending.Id, foreign.Id, first.Id],
        }, CancellationToken.None);

        Assert.Equal(1, result.Value?.Changed);
        Assert.Equal(3, result.Value?.Skipped);

        var stored = await Reload(first, second, pending, foreign);
        Assert.True(stored[first.Id].IsRead);
        Assert.True(stored[first.Id].ReadSyncPending);
        Assert.False(stored[second.Id].ReadSyncPending);
        Assert.False(stored[pending.Id].IsRead);
        Assert.False(stored[foreign.Id].IsRead);

        result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkUnread,
            MessageIds = [first.Id, second.Id],
        }, CancellationToken.None);

        Assert.Equal(2, result.Value?.Changed);
        stored = await Reload(first, second);
        Assert.False(stored[first.Id].IsRead);
        Assert.False(stored[second.Id].IsRead);
        Assert.True(stored[second.Id].ReadSyncPending);
    }

    [Fact]
    public async Task SpamActionsQueueMovesOnlyForMessagesInTheOtherState()
    {
        var inInbox = await AddMessage(inbox, false);
        var inJunk = await AddMessage(junk, false);
        var controller = CreateController(reader);

        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkSpam,
            MessageIds = [inInbox.Id, inJunk.Id],
        }, CancellationToken.None);

        Assert.Equal(1, result.Value?.Changed);
        Assert.Equal(1, result.Value?.Skipped);
        var stored = await Reload(inInbox, inJunk);
        Assert.Equal(MailboxFolderKind.Junk, stored[inInbox.Id].PendingMove);
        Assert.Null(stored[inInbox.Id].PendingMoveFolderId);
        Assert.Null(stored[inJunk.Id].PendingMove);

        result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkNotSpam,
            MessageIds = [inInbox.Id, inJunk.Id],
        }, CancellationToken.None);

        // The inbox message is already waiting to move so only the junk one is changed
        Assert.Equal(1, result.Value?.Changed);
        stored = await Reload(inJunk);
        Assert.Equal(MailboxFolderKind.Inbox, stored[inJunk.Id].PendingMove);
    }

    [Fact]
    public async Task MoveCannotChangeSpamStatus()
    {
        var inInbox = await AddMessage(inbox, false);
        var inJunk = await AddMessage(junk, false);
        var controller = CreateController(reader);

        // Into the spam folder
        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.Move,
            MessageIds = [inInbox.Id],
            FolderId = junk.Id,
        }, CancellationToken.None);
        var error = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains("spam action", error.Value as string);

        // Out of the spam folder, also when mixed with a message that could otherwise be moved
        result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.Move,
            MessageIds = [inJunk.Id, inInbox.Id],
            FolderId = archive.Id,
        }, CancellationToken.None);
        error = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains("spam action", error.Value as string);

        var stored = await Reload(inInbox, inJunk);
        Assert.Null(stored[inInbox.Id].PendingMove);
        Assert.Null(stored[inJunk.Id].PendingMove);
    }

    [Fact]
    public async Task MoveQueuesTheChosenFolderOfTheSameMailbox()
    {
        var first = await AddMessage(inbox, false);
        var alreadyThere = await AddMessage(archive, false);
        var controller = CreateController(reader);

        Assert.IsType<BadRequestObjectResult>((await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.Move,
            MessageIds = [first.Id],
            FolderId = otherFolder.Id,
        }, CancellationToken.None)).Result);

        Assert.IsType<BadRequestObjectResult>((await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.Move,
            MessageIds = [first.Id],
        }, CancellationToken.None)).Result);

        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.Move,
            MessageIds = [first.Id, alreadyThere.Id],
            FolderId = archive.Id,
        }, CancellationToken.None);

        Assert.Equal(1, result.Value?.Changed);
        Assert.Equal(1, result.Value?.Skipped);
        var stored = await Reload(first, alreadyThere);
        Assert.Equal(MailboxFolderKind.Other, stored[first.Id].PendingMove);
        Assert.Equal(archive.Id, stored[first.Id].PendingMoveFolderId);
        Assert.Null(stored[alreadyThere.Id].PendingMove);

        // Deleting the destination folder must not leave a dangling reference
        await database.MailboxFolders.Where(folder => folder.Id == archive.Id).ExecuteDeleteAsync();
        stored = await Reload(first);
        Assert.Equal(MailboxFolderKind.Other, stored[first.Id].PendingMove);
        Assert.Null(stored[first.Id].PendingMoveFolderId);
    }

    [Fact]
    public async Task MovesAreRejectedForPausedMailboxesAndMissingAccess()
    {
        var message = await AddMessage(inbox, false);

        var outsiderResult = await CreateController(outsider).BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkRead,
            MessageIds = [message.Id],
        }, CancellationToken.None);
        Assert.IsType<NotFoundResult>(outsiderResult.Result);

        await database.Mailboxes.Where(item => item.Id == mailbox.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Disabled, true));
        var controller = CreateController(reader);

        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkSpam,
            MessageIds = [message.Id],
        }, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(result.Result);

        // Read state is still synchronized for paused mailboxes once they are resumed
        result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkRead,
            MessageIds = [message.Id],
        }, CancellationToken.None);
        Assert.Equal(1, result.Value?.Changed);
        Assert.Null((await Reload(message))[message.Id].PendingMove);
    }

    public async Task DisposeAsync()
    {
        var mailboxIds = new[] { mailbox.Id, otherMailbox.Id };
        await database.MailboxMessages.Where(message => mailboxIds.Contains(message.Folder.MailboxId))
            .ExecuteDeleteAsync();
        await database.MailboxFolders.Where(folder => mailboxIds.Contains(folder.MailboxId)).ExecuteDeleteAsync();
        await database.MailboxGrants.Where(grant => mailboxIds.Contains(grant.MailboxId)).ExecuteDeleteAsync();
        await database.Mailboxes.Where(item => mailboxIds.Contains(item.Id)).ExecuteDeleteAsync();
        var userIds = new[] { reader.Id, outsider.Id };
        await database.Users.Where(user => userIds.Contains(user.Id)).ExecuteDeleteAsync();
    }

    public void Dispose()
    {
        database.Dispose();
        cache.Dispose();
    }

    private static MailboxFolder CreateFolder(Mailbox owner, string name, MailboxFolderKind kind)
    {
        return new MailboxFolder
        {
            Mailbox = owner, SourceId = owner.SourceId, Name = name, FullName = name, Kind = kind, Selectable = true,
        };
    }

    private async Task<MailboxMessage> AddMessage(MailboxFolder folder, bool read,
        MailboxFolderKind? pendingMove = null)
    {
        var message = new MailboxMessage
        {
            FolderId = folder.Id,
            Uid = Random.Shared.NextInt64(1, int.MaxValue),
            Subject = "Test",
            ReceivedAt = DateTime.UtcNow,
            IsRead = read,
            PendingMove = pendingMove,
        };
        await database.MailboxMessages.AddAsync(message);
        await database.SaveChangesAsync();
        return message;
    }

    private async Task<Dictionary<long, MailboxMessage>> Reload(
        params MailboxMessage[] messages)
    {
        var ids = messages.Select(message => message.Id).ToList();
        return await database.MailboxMessages.AsNoTracking().Where(message => ids.Contains(message.Id))
            .ToDictionaryAsync(message => message.Id);
    }

    private MailboxesController CreateController(User user)
    {
        var connections = new MailboxConnections(new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build());
        var outbox = new MailboxOutbox(database, connections, NullLogger<MailboxOutbox>.Instance);
        var controller = new MailboxesController(database, cache, outbox, NullLogger<MailboxesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = user;
        return controller;
    }
}
