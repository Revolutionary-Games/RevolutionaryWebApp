namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Models;
using Models.Mailboxes;
using Npgsql;
using Services.Mailboxes;
using Shared.Forms;
using Shared.Models;
using Shared.Models.Enums;

[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.User)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MailboxesController(ApplicationDbContext database, IMemoryCache cache, MailboxOutbox outbox,
    IMailboxFolderManager folderManager, ILogger<MailboxesController> logger) : Controller
{
    // This virtual folder lists copies of successful SMTP deliveries stored by this app.
    private const long AppSentFolderId = 0;

    [HttpGet]
    public async Task<List<MailboxInfo>> List(CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var userId = user.Id;
        var admin = user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin);
        var items = await AccessibleMailboxes(userId).OrderBy(mailbox => mailbox.Name).ThenBy(mailbox => mailbox.Id)
            .Select(mailbox => new
            {
                mailbox.Id, mailbox.SourceId, mailbox.LastReceivedEmailUtc,
                Details = new MailboxInfo
                {
                    Id = mailbox.Id,
                    Name = mailbox.Name,
                    Address = mailbox.Address!,
                    Active = !mailbox.Disabled,
                    CanSend = !mailbox.Disabled && mailbox.SendingEnabled &&
                        mailbox.Grants.Any(grant => grant.UserId == userId && grant.CanSend),
                    NotifyNewMail = mailbox.Grants.Any(grant =>
                        grant.UserId == userId && grant.NotifyNewMailSince != null),
                    CanManageFolders = admin || mailbox.Grants.Any(grant => grant.UserId == userId && grant.CanSend),
                    UnreadCount = database.MailboxMessages.Count(message => message.Folder.MailboxId == mailbox.Id &&
                        message.Folder.SourceId == mailbox.SourceId && message.Folder.Kind != MailboxFolderKind.Sent &&
                        !message.RemoteDeleted && !message.IsRead),
                },
            }).ToListAsync(cancellationToken);

        foreach (var item in items)
        {
            item.Details.LastReceivedAt = item.LastReceivedEmailUtc;
            item.Details.SizeBytes = await cache.GetOrCreateAsync((typeof(Mailbox), item.Id, item.SourceId),
                async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                    return await database.MailboxMessages.Where(message => !message.RemoteDeleted &&
                            message.Folder.MailboxId == item.Id && message.Folder.SourceId == item.SourceId)
                        .SumAsync(message => message.SizeBytes, cancellationToken);
                });
        }

        return items.Select(item => item.Details).ToList();
    }

    [HttpGet("{id:long}")]
    public async Task<ActionResult<MailboxInfo>> Get(long id, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var userId = user.Id;
        var admin = user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin);
        var mailbox = await AccessibleMailboxes(userId).Where(mailbox => mailbox.Id == id).Select(mailbox =>
            new MailboxInfo
            {
                Id = mailbox.Id,
                Name = mailbox.Name,
                Address = mailbox.Address!,
                Active = !mailbox.Disabled,
                CanSend = !mailbox.Disabled && mailbox.SendingEnabled &&
                    mailbox.Grants.Any(grant => grant.UserId == userId && grant.CanSend),
                NotifyNewMail = mailbox.Grants.Any(grant =>
                    grant.UserId == userId && grant.NotifyNewMailSince != null),
                CanManageFolders = admin || mailbox.Grants.Any(grant => grant.UserId == userId && grant.CanSend),
            }).SingleOrDefaultAsync(cancellationToken);

        if (mailbox == null)
            return NotFound();

        return mailbox;
    }

    [HttpGet("{id:long}/folders")]
    public async Task<ActionResult<List<MailboxFolderDTO>>> Folders(long id, CancellationToken cancellationToken)
    {
        var userId = HttpContext.AuthenticatedUserOrThrow().Id;
        if (!await AccessibleMailboxes(userId).AnyAsync(mailbox => mailbox.Id == id, cancellationToken))
            return NotFound();

        var folders = await database.MailboxFolders.AsNoTracking()
            .Where(folder => folder.SourceId == folder.Mailbox.SourceId &&
                AccessibleMailboxes(userId).Any(mailbox => mailbox.Id == folder.MailboxId && mailbox.Id == id))
            .OrderBy(folder => folder.Kind != MailboxFolderKind.Inbox).ThenBy(folder => folder.FullName)
            .Select(folder => new MailboxFolderDTO
            {
                Id = folder.Id,
                Name = folder.Name,
                FullName = folder.FullName,
                Delimiter = folder.Delimiter,
                Kind = folder.Kind,
                Selectable = folder.Selectable,
            }).ToListAsync(cancellationToken);
        if (await SentMessages(id, userId).AnyAsync(cancellationToken))
        {
            folders.Add(new MailboxFolderDTO
            {
                Id = AppSentFolderId,
                Name = "Sent from this app",
                FullName = "Sent from this app",
                Kind = MailboxFolderKind.Sent,
                Selectable = true,
            });
        }

        return folders;
    }

    [HttpPost("{id:long}/folders")]
    public async Task<ActionResult<MailboxFolderDTO>> CreateFolder(long id, [FromBody] MailboxFolderCreateForm request,
        CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var (mailbox, error) = await FindMailboxForFolderChange(id, user, cancellationToken);
        if (mailbox == null)
            return error!;

        var name = request.Name.Trim();
        var nameError = ValidateFolderName(name);
        if (nameError != null)
            return BadRequest(nameError);

        // Folder changes take turns with the synchronization of the folder list, see MailboxSynchronizer
        await using var folderLock = await MailboxAdvisoryLock.AcquireAsync(database, id, cancellationToken);

        string? parentName = null;
        if (request.ParentId != null)
        {
            parentName = await CurrentFolders(id).Where(folder => folder.Id == request.ParentId)
                .Select(folder => folder.FullName).SingleOrDefaultAsync(cancellationToken);
            if (parentName == null)
                return BadRequest("The parent folder does not exist.");
        }

        RemoteMailboxFolder? created;
        try
        {
            created = await folderManager.Create(mailbox, parentName, name, cancellationToken);
        }
        catch (MailboxFolderException e)
        {
            return Conflict(e.Message);
        }

        // From here on the server has the new folder, so the database must be updated even if the request is cancelled
        if (created == null)
        {
            await AuditAdmin(user, $"Created folder in mailbox {id}", CancellationToken.None);
            logger.LogInformation("User {UserId} created a folder in mailbox {MailboxId}, which was not reported " +
                "back by the mail server", user.Id, id);
            return Accepted();
        }

        var folder = new MailboxFolder
        {
            MailboxId = id,
            SourceId = mailbox.SourceId,
            FullName = created.FullName,
            Name = created.Name,
            Delimiter = created.Delimiter,
            Kind = created.Kind,
            Selectable = created.Selectable,
        };

        await database.MailboxFolders.AddAsync(folder, CancellationToken.None);
        try
        {
            await database.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException)
        {
            // The lock should prevent this, but in case the synchronization already stored the folder, that is used
            database.Entry(folder).State = EntityState.Detached;
            folder = await CurrentFolders(id).FirstOrDefaultAsync(existing => existing.FullName == created.FullName,
                CancellationToken.None);
            if (folder == null)
                throw;
        }

        await AuditAdmin(user, $"Created folder {folder.Id} in mailbox {id}", CancellationToken.None);

        logger.LogInformation("User {UserId} created folder {FolderId} in mailbox {MailboxId}", user.Id, folder.Id,
            id);
        return ToDTO(folder);
    }

    [HttpPut("{id:long}/folders/{folderId:long}")]
    public async Task<ActionResult<MailboxFolderDTO>> RenameFolder(long id, long folderId,
        [FromBody] MailboxFolderRenameForm request, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var (mailbox, error) = await FindMailboxForFolderChange(id, user, cancellationToken);
        if (mailbox == null)
            return error!;

        var name = request.Name.Trim();
        var nameError = ValidateFolderName(name);
        if (nameError != null)
            return BadRequest(nameError);

        // Folder changes take turns with the synchronization of the folder list, see MailboxSynchronizer
        await using var folderLock = await MailboxAdvisoryLock.AcquireAsync(database, id, cancellationToken);

        var folder = await CurrentFolders(id).SingleOrDefaultAsync(folder => folder.Id == folderId, cancellationToken);
        if (folder == null)
            return NotFound();

        if (folder.Kind != MailboxFolderKind.Other)
            return Conflict("The inbox, spam, and sent folders can't be renamed.");

        if (folder.Name == name)
            return ToDTO(folder);

        RemoteMailboxFolder renamed;
        try
        {
            renamed = await folderManager.Rename(mailbox, folder.FullName, name, cancellationToken);
        }
        catch (MailboxFolderException e)
        {
            return Conflict(e.Message);
        }

        // From here on the server has the new name, so the database must be updated even if the request is cancelled.
        // Subfolders have the renamed folder as part of their full names, so they are renamed as well. This is done in
        // one transaction as otherwise a partial update would make the synchronization delete the subfolders.
        var folders = CurrentFolders(id);
        var oldPrefix = folder.FullName + folder.Delimiter;
        var newPrefix = renamed.FullName + folder.Delimiter;
        var hasChildren = folder.Delimiter != null;
        var renamedInPlace = true;

        await using (var transaction = await database.Database.BeginTransactionAsync(CancellationToken.None))
        {
            try
            {
                await folders.Where(existing => existing.Id == folderId).ExecuteUpdateAsync(set => set
                    .SetProperty(existing => existing.FullName, renamed.FullName)
                    .SetProperty(existing => existing.Name, renamed.Name), CancellationToken.None);

                if (hasChildren)
                {
                    await folders.Where(child => child.FullName.StartsWith(oldPrefix)).ExecuteUpdateAsync(set =>
                        set.SetProperty(child => child.FullName,
                            child => newPrefix + child.FullName.Substring(oldPrefix.Length)), CancellationToken.None);
                }

                await transaction.CommitAsync(CancellationToken.None);
            }
            catch (Exception e) when (IsUniqueViolation(e))
            {
                // A unique violation aborts the whole transaction, so the cleanup is done outside it
                await transaction.RollbackAsync(CancellationToken.None);
                renamedInPlace = false;
            }
        }

        if (!renamedInPlace)
        {
            // The lock should prevent this, but in case the synchronization already stored the folders with their
            // new names, the old rows are stale
            await folders.Where(existing => existing.FullName == folder.FullName ||
                    (hasChildren && existing.FullName.StartsWith(oldPrefix)))
                .ExecuteDeleteAsync(CancellationToken.None);
        }

        var updated = await CurrentFolders(id).FirstOrDefaultAsync(existing => existing.FullName == renamed.FullName,
            CancellationToken.None);

        await AuditAdmin(user, $"Renamed folder {folderId} in mailbox {id}", CancellationToken.None);

        logger.LogInformation("User {UserId} renamed folder {FolderId} in mailbox {MailboxId}", user.Id, folderId, id);

        if (updated == null)
            return NotFound();

        return ToDTO(updated);
    }

    [HttpDelete("{id:long}/folders/{folderId:long}")]
    public async Task<IActionResult> DeleteFolder(long id, long folderId, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var (mailbox, error) = await FindMailboxForFolderChange(id, user, cancellationToken);
        if (mailbox == null)
            return error!;

        // Folder changes take turns with the synchronization of the folder list, see MailboxSynchronizer
        await using var folderLock = await MailboxAdvisoryLock.AcquireAsync(database, id, cancellationToken);

        var folder = await CurrentFolders(id).Where(folder => folder.Id == folderId)
            .Select(folder => new { folder.FullName, folder.Delimiter, folder.Kind })
            .SingleOrDefaultAsync(cancellationToken);
        if (folder == null)
            return NotFound();

        if (folder.Kind != MailboxFolderKind.Other)
            return Conflict("The inbox, spam, and sent folders can't be deleted.");

        if (await database.MailboxMessages.AnyAsync(message => message.FolderId == folderId && !message.RemoteDeleted,
                cancellationToken))
        {
            return Conflict("The folder is not empty. Move its emails to another folder first.");
        }

        if (await database.MailboxMessages.AnyAsync(message => message.PendingMoveFolderId == folderId,
                cancellationToken))
        {
            return Conflict("Emails are waiting to be moved into this folder. Try again after they have moved.");
        }

        if (folder.Delimiter != null)
        {
            var prefix = folder.FullName + folder.Delimiter;
            if (await CurrentFolders(id).AnyAsync(child => child.FullName.StartsWith(prefix), cancellationToken))
                return Conflict("The folder has subfolders. Delete them first.");
        }

        try
        {
            await folderManager.Delete(mailbox, folder.FullName, cancellationToken);
        }
        catch (MailboxFolderException e)
        {
            return Conflict(e.Message);
        }

        // The folder is gone from the server, so the database must be updated even if the request is cancelled
        await database.MailboxFolders.Where(existing => existing.Id == folderId)
            .ExecuteDeleteAsync(CancellationToken.None);
        await AuditAdmin(user, $"Deleted folder {folderId} in mailbox {id}", CancellationToken.None);

        logger.LogInformation("User {UserId} deleted folder {FolderId} in mailbox {MailboxId}", user.Id, folderId, id);
        return Ok();
    }

    [HttpGet("{id:long}/folders/{folderId:long}/messages")]
    public async Task<ActionResult<PagedResult<MailboxMessageInfo>>> ListMessages(long id, long folderId,
        [Range(1, 1000000)] int page = 1, [Range(1, 100)] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var userId = HttpContext.AuthenticatedUserOrThrow().Id;
        if (!await AccessibleMailboxes(userId).AnyAsync(mailbox => mailbox.Id == id, cancellationToken))
            return NotFound();

        if (folderId == AppSentFolderId)
        {
            var sent = SentMessages(id, userId).OrderByDescending(delivery => delivery.SentAt)
                .ThenByDescending(delivery => delivery.Id).Select(delivery => new MailboxMessageInfo
                {
                    Id = delivery.Id,
                    Subject = delivery.Subject,
                    Correspondent = delivery.Recipient,
                    ReceivedAt = delivery.SentAt!.Value,
                    IsRead = true,
                });

            return await sent.ToPagedResultAsync(page, pageSize);
        }

        var messages = Messages(id, userId).Where(message => message.FolderId == folderId)
            .OrderByDescending(message => message.ReceivedAt).ThenByDescending(message => message.Id)
            .Select(message => new MailboxMessageInfo
            {
                Id = message.Id,
                Subject = message.Subject,
                Correspondent = message.Sender,
                ReceivedAt = message.ReceivedAt,
                IsRead = message.IsRead,
                PendingMove = message.PendingMove,
                MoveError = message.PendingMove == null ? message.MoveError : null,
            });

        return await messages.ToPagedResultAsync(page, pageSize);
    }

    [HttpGet("{id:long}/folders/{folderId:long}/messages/{messageId:long}")]
    public async Task<ActionResult<MailboxMessageDTO>> GetMessage(long id, long folderId, long messageId,
        CancellationToken cancellationToken)
    {
        var stored = await GetMessageContent(id, folderId, messageId, cancellationToken);
        if (stored == null)
            return NotFound();

        if (stored.Mime == null)
        {
            stored.Details.ContentUnavailable = "This message exceeds the 32 MiB limit for cached email content.";
            return stored.Details;
        }

        stored.Details.HasRawSource = true;
        try
        {
            using var message = await MailboxMime.Load(stored.Mime, cancellationToken);
            MailboxMime.FillDetails(stored.Details, message);
        }
        catch (FormatException)
        {
            stored.Details.ContentUnavailable = "The email is not in a readable MIME format.";
        }

        return stored.Details;
    }

    [HttpGet("{id:long}/folders/{folderId:long}/messages/{messageId:long}/source")]
    [RequireMailboxContentHeader]
    public async Task<IActionResult> GetRawSource(long id, long folderId, long messageId,
        CancellationToken cancellationToken)
    {
        var stored = await GetMessageContent(id, folderId, messageId, cancellationToken);
        if (stored?.Mime == null)
            return NotFound();

        return File(stored.Mime, "text/plain; charset=utf-8");
    }

    [HttpGet("{id:long}/folders/{folderId:long}/messages/{messageId:long}/html")]
    [RequireMailboxContentHeader]
    public async Task<ActionResult<MailboxHtmlPreviewDTO>> ShowHtml(long id, long folderId, long messageId, bool images,
        CancellationToken cancellationToken)
    {
        var stored = await GetMessageContent(id, folderId, messageId, cancellationToken);
        if (stored?.Mime == null)
            return NotFound();

        try
        {
            using var message = await MailboxMime.Load(stored.Mime, cancellationToken);

            return await MailboxHtml.Render(message, images, cancellationToken);
        }
        catch (FormatException)
        {
            return BadRequest("The email is not in a readable MIME format.");
        }
    }

    [HttpGet("{id:long}/folders/{folderId:long}/messages/{messageId:long}/attachments/{index:int}")]
    [RequireMailboxContentHeader]
    public async Task<IActionResult> Attachment(long id, long folderId, long messageId, int index, bool preview,
        CancellationToken cancellationToken)
    {
        var stored = await GetMessageContent(id, folderId, messageId, cancellationToken);
        if (stored?.Mime == null || index < 0)
            return NotFound();

        try
        {
            using var message = await MailboxMime.Load(stored.Mime, cancellationToken);
            var part = MailboxMime.GetAttachments(message).ElementAtOrDefault(index);
            if (part == null)
                return NotFound();

            var data = await MailboxMime.DecodeAttachment(part, cancellationToken);
            if (!preview)
                return File(data, "application/octet-stream", MailboxMime.AttachmentName(part));

            var html = MailboxHtml.PreviewAttachment(part, data);
            if (html == null)
                return BadRequest("This attachment has no inline preview. Download it to view it.");

            return Content(html, "text/plain; charset=utf-8");
        }
        catch (FormatException)
        {
            return BadRequest("The email attachment is not in a readable MIME format.");
        }
    }

    [HttpPut("{id:long}/messages/{messageId:long}/read")]
    public async Task<IActionResult> SetRead(long id, long messageId, MailboxMessageChange request,
        CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var messages = Messages(id, user.Id).Where(message => message.Id == messageId);
        var message = await messages.Select(message => new { message.IsRead, message.PendingMove })
            .SingleOrDefaultAsync(cancellationToken);
        if (message == null)
            return NotFound();

        if (message.PendingMove != null)
            return Conflict("This message is waiting to be moved.");

        var read = request.Value!.Value;
        if (message.IsRead == read)
            return Ok();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var updated = await messages.Where(m => m.PendingMove == null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.IsRead, read)
                .SetProperty(m => m.ReadSyncPending, true), cancellationToken);
        if (updated == 0)
            return Conflict("This message has changed. Try again.");

        await AuditAdmin(user, $"Marked message {messageId} in mailbox {id} as {(read ? "read" : "unread")}",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Ok();
    }

    [HttpPut("{id:long}/messages/{messageId:long}/spam")]
    public async Task<IActionResult> SetSpam(long id, long messageId, MailboxMessageChange request,
        CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var messages = Messages(id, user.Id).Where(message => message.Id == messageId);
        var message = await messages.Select(message => new
        {
            message.PendingMove, message.Folder.Kind, message.Folder.Mailbox.Disabled,
        }).SingleOrDefaultAsync(cancellationToken);
        if (message == null)
            return NotFound();

        if (message.Disabled || message.PendingMove != null)
            return Conflict("The mailbox is paused or the message is already waiting to be moved.");

        var spam = request.Value!.Value;
        if (spam == (message.Kind == MailboxFolderKind.Junk))
            return Ok();

        var destination = spam ? MailboxFolderKind.Junk : MailboxFolderKind.Inbox;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var updated = await messages.Where(m => m.PendingMove == null && !m.Folder.Mailbox.Disabled)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.PendingMove, destination)
                .SetProperty(m => m.PendingMoveFolderId, (long?)null)
                .SetProperty(m => m.MoveError, (string?)null), cancellationToken);
        if (updated == 0)
            return Conflict("This message has changed. Try again.");

        await AuditAdmin(user, $"Queued move of message {messageId} in mailbox {id} to {destination}",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Accepted();
    }

    [HttpPut("{id:long}/messages/bulk")]
    public async Task<ActionResult<MailboxBulkChangeResult>> BulkChange(long id,
        [FromBody] MailboxBulkMessageChange request, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var mailbox = await AccessibleMailboxes(user.Id).Where(mailbox => mailbox.Id == id)
            .Select(mailbox => new { mailbox.Disabled }).SingleOrDefaultAsync(cancellationToken);
        if (mailbox == null)
            return NotFound();

        var action = request.Action!.Value;
        var ids = request.MessageIds.Distinct().ToList();

        // Messages already waiting for a move are skipped as their folder is about to change
        var messages = Messages(id, user.Id).Where(message => ids.Contains(message.Id) &&
            message.PendingMove == null);

        MailboxFolderKind destinationKind;
        long? destinationFolderId = null;
        string destinationName;

        switch (action)
        {
            case MailboxBulkAction.MarkRead:
            case MailboxBulkAction.MarkUnread:
            {
                var read = action == MailboxBulkAction.MarkRead;

                await using var readTransaction = await database.Database.BeginTransactionAsync(cancellationToken);
                var changed = await messages.Where(message => message.IsRead != read)
                    .ExecuteUpdateAsync(set => set.SetProperty(message => message.IsRead, read)
                        .SetProperty(message => message.ReadSyncPending, true), cancellationToken);

                if (changed > 0)
                {
                    await AuditAdmin(user,
                        $"Marked {changed} messages in mailbox {id} as {(read ? "read" : "unread")}",
                        cancellationToken);
                }

                await readTransaction.CommitAsync(cancellationToken);

                logger.LogInformation("User {UserId} marked {Count} messages in mailbox {MailboxId} as {State}",
                    user.Id, changed, id, read ? "read" : "unread");
                return new MailboxBulkChangeResult { Changed = changed, Skipped = ids.Count - changed };
            }

            case MailboxBulkAction.MarkSpam:
                destinationKind = MailboxFolderKind.Junk;
                destinationName = nameof(MailboxFolderKind.Junk);
                messages = messages.Where(message => message.Folder.Kind != MailboxFolderKind.Junk);
                break;
            case MailboxBulkAction.MarkNotSpam:
                destinationKind = MailboxFolderKind.Inbox;
                destinationName = nameof(MailboxFolderKind.Inbox);
                messages = messages.Where(message => message.Folder.Kind == MailboxFolderKind.Junk);
                break;
            case MailboxBulkAction.Move:
            {
                if (request.FolderId == null)
                    return BadRequest("Select a destination folder.");

                var destination = await database.MailboxFolders.AsNoTracking()
                    .Where(folder => folder.Id == request.FolderId && folder.MailboxId == id &&
                        folder.SourceId == folder.Mailbox.SourceId && folder.Selectable)
                    .Select(folder => new { folder.Id, folder.Kind }).SingleOrDefaultAsync(cancellationToken);
                if (destination == null)
                    return BadRequest("The destination folder does not exist.");

                // Spam status changes go through the spam actions so that they apply the spam folder rules
                if (destination.Kind == MailboxFolderKind.Junk ||
                    await messages.AnyAsync(message => message.Folder.Kind == MailboxFolderKind.Junk,
                        cancellationToken))
                {
                    return BadRequest("Emails can't be moved into or out of the spam folder. " +
                        "Use the mark as spam or not spam action instead.");
                }

                destinationKind = destination.Kind;
                destinationFolderId = destination.Id;
                destinationName = $"folder {destination.Id}";
                messages = messages.Where(message => message.FolderId != destination.Id);
                break;
            }

            default:
                return BadRequest("Unknown action.");
        }

        if (mailbox.Disabled)
            return Conflict("The mailbox is paused so messages cannot be moved.");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var queued = await messages.Where(message => !message.Folder.Mailbox.Disabled)
            .ExecuteUpdateAsync(set => set.SetProperty(message => message.PendingMove, destinationKind)
                .SetProperty(message => message.PendingMoveFolderId, destinationFolderId)
                .SetProperty(message => message.MoveError, (string?)null), cancellationToken);

        if (queued > 0)
        {
            await AuditAdmin(user, $"Queued move of {queued} messages in mailbox {id} to {destinationName}",
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("User {UserId} queued move of {Count} messages in mailbox {MailboxId} to {Destination}",
            user.Id, queued, id, destinationName);
        return new MailboxBulkChangeResult { Changed = queued, Skipped = ids.Count - queued };
    }

    [HttpPut("{id:long}/notifications")]
    public async Task<IActionResult> SetNewMailNotifications(long id, MailboxNotificationChange request,
        CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var grant = await database.MailboxGrants.FirstOrDefaultAsync(grant => grant.MailboxId == id &&
            grant.UserId == user.Id && grant.Mailbox.Address != null && !grant.Mailbox.Archived, cancellationToken);
        if (grant == null)
            return NotFound();

        var enabled = request.Enabled!.Value;
        if (enabled == (grant.NotifyNewMailSince != null))
            return Ok();

        if (enabled)
        {
            // Only emails arriving from now on are notified about
            grant.NotifyNewMailSince = DateTime.UtcNow;
            grant.NotifiedMessageId = await database.MailboxMessages
                .Where(message => message.Folder.MailboxId == id)
                .MaxAsync(message => (long?)message.Id, cancellationToken) ?? 0;
        }
        else
        {
            grant.NotifyNewMailSince = null;
        }

        await database.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} {Action} new email notifications for mailbox {MailboxId}", user.Id,
            enabled ? "enabled" : "disabled", id);
        return Ok();
    }

    [HttpPost("{id:long}/send")]
    [RequestSizeLimit(MailboxMime.MaxSendRequestBytes)]
    public async Task<IActionResult> Send(long id, [FromForm] MailboxComposeForm request,
        [FromForm] IFormFileCollection? attachments, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var mailbox = await AccessibleMailboxes(user.Id).Where(mailbox => mailbox.Id == id)
            .Select(mailbox => new
            {
                mailbox.SourceId, mailbox.Address, mailbox.Name,
                CanSend = !mailbox.Disabled && mailbox.SendingEnabled &&
                    mailbox.Grants.Any(grant => grant.UserId == user.Id && grant.CanSend),
            }).SingleOrDefaultAsync(cancellationToken);

        if (mailbox == null)
            return NotFound();

        if (!mailbox.CanSend)
            return Forbid();

        request.Recipient = request.Recipient.Trim();
        if (!MailboxMime.IsAddress(request.Recipient) || request.Subject.Any(char.IsControl))
            return BadRequest("Enter one valid recipient and a single-line subject.");

        if (string.IsNullOrWhiteSpace(request.Text) && string.IsNullOrWhiteSpace(request.Html))
            return BadRequest("Enter an email body.");

        if (attachments != null && (attachments.Count > MailboxComposeForm.MaxAttachments ||
                attachments.Sum(file => file.Length) > MailboxComposeForm.MaxAttachmentBytes))
        {
            return BadRequest("Attach at most 10 files totaling 10 MiB.");
        }

        byte[]? originalMime = null;
        if (request.ReplyToMessageId.HasValue)
        {
            var original = await Messages(id, user.Id).Where(message => message.Id == request.ReplyToMessageId)
                .Select(message => new { message.Mime }).SingleOrDefaultAsync(cancellationToken);
            if (original == null)
                return NotFound();

            originalMime = original.Mime;
        }

        byte[] mime;
        try
        {
            using var original = originalMime == null ? null : await MailboxMime.Load(originalMime, cancellationToken);
            mime = await MailboxMime.Compose(mailbox.Address!, mailbox.Name, request, attachments, original,
                cancellationToken);
        }
        catch (FormatException)
        {
            return BadRequest("The message could not be composed from the supplied email data.");
        }

        var admin = user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin);
        var delivery = new MailboxDelivery
        {
            MailboxId = id,
            SourceId = mailbox.SourceId,
            FromAddress = mailbox.Address!,
            Recipient = request.Recipient,
            Subject = request.Subject,
            RequiresGrant = true,
            Mime = mime,
        };

        if (!await outbox.Queue(delivery, user.Id, admin, admin ? $"Queued email from mailbox {id}" : null,
                cancellationToken))
        {
            return StatusCode(429, "You have reached your daily mailbox sending limit.");
        }

        logger.LogInformation("Mailbox delivery {DeliveryId} queued for mailbox {MailboxId} by user {UserId}",
            delivery.Id, id, user.Id);
        return Accepted(delivery.Id);
    }

    private static string? ValidateFolderName(string name)
    {
        if (name.Length == 0 || name.Any(char.IsControl) || name is "." or "..")
            return "Enter a folder name without control characters.";

        // The synchronization would treat folders with these names as special folders
        if (MailboxSynchronizer.FolderKindFromName(name) != MailboxFolderKind.Other)
            return "That name is reserved for the inbox, spam, or sent folder.";

        return null;
    }

    private static bool IsUniqueViolation(Exception exception)
    {
        return (exception as PostgresException ?? exception.InnerException as PostgresException)?.SqlState ==
            PostgresErrorCodes.UniqueViolation;
    }

    private static MailboxFolderDTO ToDTO(MailboxFolder folder)
    {
        return new MailboxFolderDTO
        {
            Id = folder.Id,
            Name = folder.Name,
            FullName = folder.FullName,
            Delimiter = folder.Delimiter,
            Kind = folder.Kind,
            Selectable = folder.Selectable,
        };
    }

    private IQueryable<Mailbox> AccessibleMailboxes(long userId)
    {
        return database.Mailboxes.AsNoTracking().Where(mailbox => mailbox.Address != null && !mailbox.Archived &&
            mailbox.Grants.Any(grant => grant.UserId == userId));
    }

    /// <summary>
    ///   Finds a mailbox whose folders the user wants to change. Only users who can send from the mailbox and admins
    ///   are allowed to change the folders.
    /// </summary>
    /// <returns>The mailbox or the error to respond with</returns>
    private async Task<(Mailbox? Mailbox, ActionResult? Error)> FindMailboxForFolderChange(long id, User user,
        CancellationToken cancellationToken)
    {
        var mailbox = await AccessibleMailboxes(user.Id).SingleOrDefaultAsync(mailbox => mailbox.Id == id,
            cancellationToken);
        if (mailbox == null)
            return (null, NotFound());

        if (!user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin) && !await database.MailboxGrants
                .AnyAsync(grant => grant.MailboxId == id && grant.UserId == user.Id && grant.CanSend,
                    cancellationToken))
        {
            return (null, Forbid());
        }

        if (mailbox.Disabled)
            return (null, Conflict("The mailbox is paused so its folders can't be changed."));

        return (mailbox, null);
    }

    private IQueryable<MailboxFolder> CurrentFolders(long id)
    {
        return database.MailboxFolders.AsNoTracking().Where(folder => folder.MailboxId == id &&
            folder.SourceId == folder.Mailbox.SourceId);
    }

    private IQueryable<MailboxMessage> Messages(long id, long userId)
    {
        return database.MailboxMessages.AsNoTracking().Where(message => !message.RemoteDeleted &&
            message.Folder.MailboxId == id && message.Folder.SourceId == message.Folder.Mailbox.SourceId &&
            AccessibleMailboxes(userId).Any(mailbox => mailbox.Id == message.Folder.MailboxId));
    }

    private IQueryable<MailboxDelivery> SentMessages(long id, long userId)
    {
        return database.MailboxDeliveries.AsNoTracking().Where(delivery =>
            !delivery.IsTest && delivery.MailboxId == id && delivery.Status == MailboxDeliveryStatus.Sent &&
            delivery.SentAt != null && AccessibleMailboxes(userId).Any(mailbox =>
                mailbox.Id == delivery.MailboxId && mailbox.SourceId == delivery.SourceId));
    }

    private async Task<StoredMessage?> GetMessageContent(long id, long folderId, long messageId,
        CancellationToken cancellationToken)
    {
        var userId = HttpContext.AuthenticatedUserOrThrow().Id;
        if (folderId == AppSentFolderId)
        {
            return await SentMessages(id, userId).Where(delivery => delivery.Id == messageId)
                .Select(delivery => new StoredMessage(delivery.Mime, new MailboxMessageDTO
                {
                    Id = delivery.Id,
                    Subject = delivery.Subject,
                    Correspondent = delivery.Recipient,
                    ReceivedAt = delivery.SentAt!.Value,
                    IsRead = true,
                })).SingleOrDefaultAsync(cancellationToken);
        }

        return await Messages(id, userId).Where(message => message.FolderId == folderId && message.Id == messageId)
            .Select(message => new StoredMessage(message.Mime, new MailboxMessageDTO
            {
                Id = message.Id,
                Subject = message.Subject,
                Correspondent = message.Sender,
                ReceivedAt = message.ReceivedAt,
                IsRead = message.IsRead,
                PendingMove = message.PendingMove,
                MoveError = message.PendingMove == null ? message.MoveError : null,
            })).SingleOrDefaultAsync(cancellationToken);
    }

    private async Task AuditAdmin(User user, string action, CancellationToken cancellationToken)
    {
        if (!user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin))
            return;

        await database.AdminActions.AddAsync(new AdminAction(action) { PerformedById = user.Id }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
    }

    private sealed record StoredMessage(byte[]? Mime, MailboxMessageDTO Details);
}
