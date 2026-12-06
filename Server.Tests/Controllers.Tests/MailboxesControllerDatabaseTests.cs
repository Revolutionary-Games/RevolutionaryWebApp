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
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Server.Controllers;
using Server.Models;
using Server.Models.Mailboxes;
using Server.Services.Mailboxes;
using Shared;
using Shared.Forms;
using Shared.Models;
using Shared.Models.Enums;
using Xunit;

public sealed class MailboxesControllerDatabaseTests : IClassFixture<RealUnitTestDatabaseFixture>, IAsyncLifetime,
    IDisposable
{
    private readonly ApplicationDbContext database;
    private readonly DbContextOptions<ApplicationDbContext> databaseOptions;
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly string testId = Guid.NewGuid().ToString("N");
    private readonly IMailboxFolderManager folderManager = Substitute.For<IMailboxFolderManager>();

    private User reader = null!;
    private User sender = null!;
    private User admin = null!;
    private User outsider = null!;
    private Mailbox mailbox = null!;
    private Mailbox otherMailbox = null!;
    private MailboxFolder inbox = null!;
    private MailboxFolder junk = null!;
    private MailboxFolder archive = null!;
    private MailboxFolder otherFolder = null!;

    public MailboxesControllerDatabaseTests(RealUnitTestDatabaseFixture fixture)
    {
        databaseOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.GetConnectionStringForAdditionalDatabase()).UseSnakeCaseNamingConvention().Options;
        database = new ApplicationDbContext(databaseOptions);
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
        sender = new User($"sender-{testId}@example.invalid", $"sender-{testId}")
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };
        admin = new User($"admin-{testId}@example.invalid", $"admin-{testId}")
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };
        reader.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));
        sender.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));
        admin.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.Admin));
        outsider.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));

        mailbox = new Mailbox($"Support {testId}")
        {
            Address = $"support-{testId}@example.invalid",
            SourceId = Guid.NewGuid(),
            Grants =
            [
                new MailboxGrant { User = reader },
                new MailboxGrant { User = sender, CanSend = true },
                new MailboxGrant { User = admin },
            ],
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
        await database.Users.AddRangeAsync(sender, admin, outsider);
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
    public async Task ReadStateChangesByAdminWithMailboxAccessAreNotAdminActions()
    {
        var first = await AddMessage(inbox, false);
        var second = await AddMessage(inbox, false);
        var controller = CreateController(admin);

        Assert.IsType<OkResult>(await controller.SetRead(mailbox.Id, first.Id,
            new MailboxMessageChange { Value = true }, CancellationToken.None));
        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkUnread,
            MessageIds = [first.Id, second.Id],
        }, CancellationToken.None);
        Assert.Equal(1, result.Value?.Changed);

        result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.MarkRead,
            MessageIds = [first.Id, second.Id],
        }, CancellationToken.None);
        Assert.Equal(2, result.Value?.Changed);

        var stored = await Reload(first, second);
        Assert.True(stored[first.Id].IsRead);
        Assert.True(stored[second.Id].IsRead);
        Assert.False(await database.AdminActions.AnyAsync(action => action.PerformedById == admin.Id));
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
    public async Task MessageMovesByAdminWithMailboxAccessAreNotAdminActions()
    {
        var first = await AddMessage(inbox, false);
        var second = await AddMessage(inbox, false);
        var controller = CreateController(admin);

        Assert.IsType<AcceptedResult>(await controller.SetSpam(mailbox.Id, first.Id,
            new MailboxMessageChange { Value = true }, CancellationToken.None));

        var result = await controller.BulkChange(mailbox.Id, new MailboxBulkMessageChange
        {
            Action = MailboxBulkAction.Move,
            MessageIds = [second.Id],
            FolderId = archive.Id,
        }, CancellationToken.None);
        Assert.Equal(1, result.Value?.Changed);

        var stored = await Reload(first, second);
        Assert.Equal(MailboxFolderKind.Junk, stored[first.Id].PendingMove);
        Assert.Equal(archive.Id, stored[second.Id].PendingMoveFolderId);
        Assert.False(await database.AdminActions.AnyAsync(action => action.PerformedById == admin.Id));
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

    [Fact]
    public async Task FolderChangesRequireSendPermissionOrAdmin()
    {
        var token = CancellationToken.None;
        var controller = CreateController(reader);

        var created = await controller.CreateFolder(mailbox.Id, new MailboxFolderCreateForm { Name = "Projects" },
            token);
        Assert.IsType<ForbidResult>(created.Result);
        var renamed = await controller.RenameFolder(mailbox.Id, archive.Id,
            new MailboxFolderRenameForm { Name = "Stored" }, token);
        Assert.IsType<ForbidResult>(renamed.Result);
        Assert.IsType<ForbidResult>(await controller.DeleteFolder(mailbox.Id, archive.Id, token));
        Assert.Empty(folderManager.ReceivedCalls());

        Assert.False((await controller.Get(mailbox.Id, token)).Value?.CanManageFolders);
        Assert.True((await CreateController(sender).Get(mailbox.Id, token)).Value?.CanManageFolders);
        Assert.True((await CreateController(admin).Get(mailbox.Id, token)).Value?.CanManageFolders);

        // Admins don't need the send permission
        folderManager.Create(Arg.Any<Mailbox>(), null, "Projects", Arg.Any<CancellationToken>())
            .Returns(new RemoteMailboxFolder("Projects", "Projects", '/', MailboxFolderKind.Other, true));
        created = await CreateController(admin).CreateFolder(mailbox.Id,
            new MailboxFolderCreateForm { Name = "Projects" }, token);
        Assert.Equal("Projects", created.Value?.FullName);
    }

    [Fact]
    public async Task RenameFolderUpdatesTheFolderAndItsSubfolders()
    {
        var token = CancellationToken.None;
        var controller = CreateController(sender);
        var child = CreateFolder(mailbox, "Archive/Sub", MailboxFolderKind.Other);
        var grandchild = CreateFolder(mailbox, "Archive/Sub/Deep", MailboxFolderKind.Other);
        var similar = CreateFolder(mailbox, "ArchiveOld", MailboxFolderKind.Other);
        await database.MailboxFolders.AddRangeAsync(child, grandchild, similar);
        await database.SaveChangesAsync(token);

        var result = await controller.RenameFolder(mailbox.Id, archive.Id,
            new MailboxFolderRenameForm { Name = "Junk" }, token);
        Assert.IsType<BadRequestObjectResult>(result.Result);
        result = await controller.RenameFolder(mailbox.Id, inbox.Id, new MailboxFolderRenameForm { Name = "Main" },
            token);
        Assert.IsType<ConflictObjectResult>(result.Result);
        result = await controller.RenameFolder(mailbox.Id, otherFolder.Id,
            new MailboxFolderRenameForm { Name = "Stored" }, token);
        Assert.IsType<NotFoundResult>(result.Result);

        folderManager.Rename(Arg.Any<Mailbox>(), "Archive", "Failing", Arg.Any<CancellationToken>())
            .ThrowsAsync(new MailboxFolderException("A folder with that name already exists."));
        result = await controller.RenameFolder(mailbox.Id, archive.Id,
            new MailboxFolderRenameForm { Name = "Failing" }, token);
        Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Equal("Archive", await FolderName(archive.Id));

        folderManager.Rename(Arg.Any<Mailbox>(), "Archive", "Stored", Arg.Any<CancellationToken>())
            .Returns(new RemoteMailboxFolder("Stored", "Stored", '/', MailboxFolderKind.Other, true));
        result = await controller.RenameFolder(mailbox.Id, archive.Id,
            new MailboxFolderRenameForm { Name = " Stored " }, token);

        Assert.Equal(archive.Id, result.Value?.Id);
        Assert.Equal("Stored", result.Value?.FullName);
        Assert.Equal("Stored", await FolderName(archive.Id));
        Assert.Equal("Stored/Sub", await FolderName(child.Id));
        Assert.Equal("Stored/Sub/Deep", await FolderName(grandchild.Id));
        Assert.Equal("ArchiveOld", await FolderName(similar.Id));
    }

    [Fact]
    public async Task RenameFolderReplacesFoldersAlreadySynchronizedWithTheNewName()
    {
        var token = CancellationToken.None;
        var child = CreateFolder(mailbox, "Archive/Sub", MailboxFolderKind.Other);
        var synchronized = CreateFolder(mailbox, "Stored", MailboxFolderKind.Other);
        await database.MailboxFolders.AddRangeAsync(child, synchronized);
        await database.SaveChangesAsync(token);

        folderManager.Rename(Arg.Any<Mailbox>(), "Archive", "Stored", Arg.Any<CancellationToken>())
            .Returns(new RemoteMailboxFolder("Stored", "Stored", '/', MailboxFolderKind.Other, true));
        var result = await CreateController(sender).RenameFolder(mailbox.Id, archive.Id,
            new MailboxFolderRenameForm { Name = "Stored" }, token);

        Assert.Equal(synchronized.Id, result.Value?.Id);
        Assert.Null(await FolderName(archive.Id));
        Assert.Null(await FolderName(child.Id));
    }

    [Fact]
    public async Task FolderChangesWaitForTheMailboxSynchronizationLock()
    {
        folderManager.Delete(Arg.Any<Mailbox>(), archive.FullName, Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        // This stands in for the synchronization holding the lock while it updates the folder list
        await using var synchronizationDatabase = new ApplicationDbContext(databaseOptions);
        Task<IActionResult> deleting;
        await using (await MailboxAdvisoryLock.AcquireAsync(synchronizationDatabase, mailbox.Id))
        {
            deleting = CreateController(sender).DeleteFolder(mailbox.Id, archive.Id, CancellationToken.None);
            await Task.Delay(TimeSpan.FromMilliseconds(500));

            Assert.False(deleting.IsCompleted);
            Assert.Empty(folderManager.ReceivedCalls());
        }

        Assert.IsType<OkResult>(await deleting);
        Assert.Single(folderManager.ReceivedCalls());
    }

    [Fact]
    public async Task CreatedFolderNotReportedByTheServerIsLeftForSynchronization()
    {
        folderManager.Create(Arg.Any<Mailbox>(), null, "Hidden", Arg.Any<CancellationToken>())
            .Returns((RemoteMailboxFolder?)null);

        var result = await CreateController(sender).CreateFolder(mailbox.Id,
            new MailboxFolderCreateForm { Name = "Hidden" }, CancellationToken.None);

        Assert.IsType<AcceptedResult>(result.Result);
        Assert.False(await database.MailboxFolders.AnyAsync(folder =>
            folder.MailboxId == mailbox.Id && folder.Name == "Hidden"));
    }

    [Fact]
    public async Task CreateFolderValidatesAndStoresTheServerFolder()
    {
        var controller = CreateController(sender);
        var token = CancellationToken.None;

        var result = await controller.CreateFolder(mailbox.Id, new MailboxFolderCreateForm { Name = "spam" }, token);
        Assert.IsType<BadRequestObjectResult>(result.Result);

        result = await controller.CreateFolder(mailbox.Id, new MailboxFolderCreateForm { Name = "Bad\nname" }, token);
        Assert.IsType<BadRequestObjectResult>(result.Result);

        result = await controller.CreateFolder(mailbox.Id,
            new MailboxFolderCreateForm { Name = "Projects", ParentId = otherFolder.Id }, token);
        Assert.IsType<BadRequestObjectResult>(result.Result);

        result = await CreateController(outsider).CreateFolder(mailbox.Id,
            new MailboxFolderCreateForm { Name = "Projects" }, token);
        Assert.IsType<NotFoundResult>(result.Result);

        await folderManager.DidNotReceiveWithAnyArgs().Create(null!, null, null!, token);

        folderManager.Create(Arg.Any<Mailbox>(), "Archive", "Projects", Arg.Any<CancellationToken>())
            .Returns(new RemoteMailboxFolder("Archive/Projects", "Projects", '/', MailboxFolderKind.Other, true));

        result = await controller.CreateFolder(mailbox.Id,
            new MailboxFolderCreateForm { Name = " Projects ", ParentId = archive.Id }, token);
        var created = Assert.IsType<MailboxFolderDTO>(result.Value);
        Assert.Equal("Archive/Projects", created.FullName);
        Assert.Equal(MailboxFolderKind.Other, created.Kind);

        var stored = await database.MailboxFolders.AsNoTracking().SingleAsync(folder => folder.Id == created.Id);
        Assert.Equal(mailbox.Id, stored.MailboxId);
        Assert.Equal(mailbox.SourceId, stored.SourceId);
        Assert.Equal('/', stored.Delimiter);
    }

    [Fact]
    public async Task CreateFolderHandlesServerErrorsAndAlreadySynchronizedFolders()
    {
        var controller = CreateController(sender);
        var token = CancellationToken.None;

        folderManager.Create(Arg.Any<Mailbox>(), null, "Failing", Arg.Any<CancellationToken>())
            .ThrowsAsync(new MailboxFolderException("A folder with that name already exists."));
        var result = await controller.CreateFolder(mailbox.Id, new MailboxFolderCreateForm { Name = "Failing" }, token);
        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Equal("A folder with that name already exists.", conflict.Value);

        // Synchronization may have stored the new folder before the request saves it
        folderManager.Create(Arg.Any<Mailbox>(), null, "Archive2", Arg.Any<CancellationToken>())
            .Returns(new RemoteMailboxFolder(archive.FullName, archive.Name, '/', MailboxFolderKind.Other, true));
        result = await controller.CreateFolder(mailbox.Id, new MailboxFolderCreateForm { Name = "Archive2" }, token);
        Assert.Equal(archive.Id, result.Value?.Id);
        Assert.Equal(1, await database.MailboxFolders.CountAsync(folder =>
            folder.MailboxId == mailbox.Id && folder.FullName == archive.FullName, token));
    }

    [Fact]
    public async Task DeleteFolderPreventsDeletingSpecialOrNonEmptyFolders()
    {
        var controller = CreateController(sender);
        var token = CancellationToken.None;

        Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, inbox.Id, token));
        Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, junk.Id, token));
        Assert.IsType<NotFoundResult>(await controller.DeleteFolder(mailbox.Id, otherFolder.Id, token));
        Assert.IsType<NotFoundResult>(await CreateController(outsider).DeleteFolder(mailbox.Id, archive.Id, token));

        var message = await AddMessage(archive, false);
        var error = Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, archive.Id, token));
        Assert.Contains("not empty", error.Value as string);

        // An email waiting to be moved into the folder also counts
        await database.MailboxMessages.Where(item => item.Id == message.Id).ExecuteUpdateAsync(set => set
            .SetProperty(item => item.FolderId, inbox.Id)
            .SetProperty(item => item.PendingMove, MailboxFolderKind.Other)
            .SetProperty(item => item.PendingMoveFolderId, archive.Id), token);
        error = Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, archive.Id, token));
        Assert.Contains("waiting to be moved", error.Value as string);
        await database.MailboxMessages.Where(item => item.Id == message.Id).ExecuteDeleteAsync(token);

        var child = CreateFolder(mailbox, "Archive/Sub", MailboxFolderKind.Other);
        await database.MailboxFolders.AddAsync(child, token);
        await database.SaveChangesAsync(token);
        error = Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, archive.Id, token));
        Assert.Contains("subfolders", error.Value as string);

        await folderManager.DidNotReceiveWithAnyArgs().Delete(null!, null!, token);

        // The server has the final say on whether the folder is empty
        folderManager.Delete(Arg.Any<Mailbox>(), child.FullName, Arg.Any<CancellationToken>())
            .ThrowsAsync(new MailboxFolderException("The folder is not empty on the mail server."));
        Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, child.Id, token));
        Assert.True(await database.MailboxFolders.AnyAsync(folder => folder.Id == child.Id, token));

        folderManager.Delete(Arg.Any<Mailbox>(), child.FullName, Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        Assert.IsType<OkResult>(await controller.DeleteFolder(mailbox.Id, child.Id, token));
        Assert.False(await database.MailboxFolders.AnyAsync(folder => folder.Id == child.Id, token));

        Assert.IsType<OkResult>(await controller.DeleteFolder(mailbox.Id, archive.Id, token));
        Assert.False(await database.MailboxFolders.AnyAsync(folder => folder.Id == archive.Id, token));
    }

    [Fact]
    public async Task FoldersCannotBeChangedInPausedMailboxes()
    {
        await database.Mailboxes.Where(item => item.Id == mailbox.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Disabled, true));
        var controller = CreateController(sender);

        var result = await controller.CreateFolder(mailbox.Id, new MailboxFolderCreateForm { Name = "Projects" },
            CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.IsType<ConflictObjectResult>(await controller.DeleteFolder(mailbox.Id, archive.Id,
            CancellationToken.None));
        Assert.Empty(folderManager.ReceivedCalls());
    }

    public async Task DisposeAsync()
    {
        var mailboxIds = new[] { mailbox.Id, otherMailbox.Id };
        await database.MailboxMessages.Where(message => mailboxIds.Contains(message.Folder.MailboxId))
            .ExecuteDeleteAsync();
        await database.MailboxFolders.Where(folder => mailboxIds.Contains(folder.MailboxId)).ExecuteDeleteAsync();
        await database.MailboxGrants.Where(grant => mailboxIds.Contains(grant.MailboxId)).ExecuteDeleteAsync();
        await database.Mailboxes.Where(item => mailboxIds.Contains(item.Id)).ExecuteDeleteAsync();
        var userIds = new[] { reader.Id, sender.Id, admin.Id, outsider.Id };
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
            Delimiter = '/',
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

    private Task<string?> FolderName(long folderId)
    {
        return database.MailboxFolders.AsNoTracking().Where(folder => folder.Id == folderId)
            .Select(folder => folder.FullName).SingleOrDefaultAsync();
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
            new ConfigurationBuilder().Build(), NullLogger<MailboxConnections>.Instance);
        var outbox = new MailboxOutbox(database, connections, NullLogger<MailboxOutbox>.Instance);
        var controller = new MailboxesController(database, cache, outbox, folderManager,
            NullLogger<MailboxesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.HttpContext.Items[AppInfo.CurrentUserMiddlewareKey] = user;
        return controller;
    }
}
