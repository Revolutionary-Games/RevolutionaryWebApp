namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using MailKit;
using MailKit.Net.Imap;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MailboxSettingsController(ApplicationDbContext database, MailboxConnections connections,
    ILogger<MailboxSettingsController> logger) : Controller
{
    [HttpGet]
    public Task<List<MailboxSettingsDTO>> List(CancellationToken cancellationToken)
    {
        return database.Mailboxes.AsNoTracking().Where(mailbox => mailbox.Address != null)
            .OrderBy(mailbox => mailbox.Archived).ThenBy(mailbox => mailbox.Name).ThenBy(mailbox => mailbox.Id)
            .Select(mailbox => new MailboxSettingsDTO
            {
                Id = mailbox.Id,
                Version = mailbox.Version,
                Name = mailbox.Name,
                Address = mailbox.Address!,
                Active = !mailbox.Disabled && !mailbox.Archived,
                Archived = mailbox.Archived,
                ImapHost = mailbox.ImapHost!,
                ImapPort = mailbox.ImapPort!.Value,
                SendingEnabled = mailbox.SendingEnabled,
                SmtpHost = mailbox.SmtpHost,
                SmtpPort = mailbox.SmtpPort,
                Grants = mailbox.Grants.OrderBy(grant => grant.User.UserName).Select(grant => new MailboxGrantDTO
                {
                    UserId = grant.UserId,
                    UserName = grant.User.DisplayName ?? grant.User.UserName,
                    CanSend = grant.CanSend,
                }).ToList(),
            }).ToListAsync(cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Create(MailboxSettingsForm request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Password))
            return BadRequest("Enter the mailbox password.");

        var validationError = await ValidateSettings(request, cancellationToken);
        if (validationError != null)
            return BadRequest(validationError);

        var mailbox = new Mailbox(request.Name.Trim())
        {
            SourceId = Guid.NewGuid(),
        };
        ApplySettings(mailbox, request);
        await database.Mailboxes.AddAsync(mailbox, cancellationToken);

        var action = new AdminAction($"Mailbox {mailbox.Address} created", DescribeChange(request))
        {
            PerformedById = HttpContext.AuthenticatedUserOrThrow().Id,
        };
        await database.AdminActions.AddAsync(action, cancellationToken);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
                                          {
                                              SqlState: PostgresErrorCodes.UniqueViolation,
                                              ConstraintName: "ix_mailboxes_normalized_address",
                                          })
        {
            return Conflict("A mailbox already uses that email address.");
        }

        logger.LogInformation("Mailbox {MailboxId} created by user {UserId}", mailbox.Id, action.PerformedById);
        return Ok(mailbox.Id);
    }

    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, MailboxSettingsForm request, CancellationToken cancellationToken)
    {
        var mailbox = await database.Mailboxes.Include(mailbox => mailbox.Grants)
            .FirstOrDefaultAsync(mailbox => mailbox.Id == id && mailbox.Address != null && !mailbox.Archived,
                cancellationToken);
        if (mailbox == null)
            return NotFound();

        if (mailbox.Version != request.Version)
            return Conflict("This mailbox has changed. Reopen its settings and try again.");

        var validationError = await ValidateSettings(request, cancellationToken);
        if (validationError != null)
            return BadRequest(validationError);

        var addressChanged = !string.Equals(mailbox.Address, request.Address.Trim(), StringComparison.Ordinal);
        var imapChanged = addressChanged || !string.Equals(mailbox.ImapHost, request.ImapHost.Trim(),
            StringComparison.OrdinalIgnoreCase) || mailbox.ImapPort != request.ImapPort;
        var smtpChanged = request.SendingEnabled && (!string.Equals(mailbox.SmtpHost, request.SmtpHost?.Trim(),
            StringComparison.OrdinalIgnoreCase) || mailbox.SmtpPort != request.SmtpPort);
        if ((imapChanged || smtpChanged) && string.IsNullOrEmpty(request.Password))
            return BadRequest("Re-enter the mailbox password when changing its address or mail server.");

        if (imapChanged)
        {
            mailbox.SourceId = Guid.NewGuid();
            mailbox.LastReceivedEmailUtc = null;
        }

        ApplySettings(mailbox, request);

        var userId = HttpContext.AuthenticatedUserOrThrow().Id;
        await database.AdminActions.AddAsync(new AdminAction($"Mailbox {id} settings updated", DescribeChange(request))
        {
            PerformedById = userId,
        }, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await database.SaveChangesAsync(cancellationToken);

            if (imapChanged)
            {
                // IMAP UIDs from the previous endpoint cannot be reused at the new endpoint.
                await database.MailboxFolders.Where(folder => folder.MailboxId == id &&
                    folder.SourceId != mailbox.SourceId).ExecuteDeleteAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("This mailbox has changed. Reopen its settings and try again.");
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
                                          {
                                              SqlState: PostgresErrorCodes.UniqueViolation,
                                              ConstraintName: "ix_mailboxes_normalized_address",
                                          })
        {
            return Conflict("A mailbox already uses that email address.");
        }

        logger.LogInformation("Mailbox {MailboxId} updated by user {UserId}", id, userId);
        return Ok();
    }

    [HttpDelete("{id:long}")]
    public Task<IActionResult> Archive(long id, CancellationToken cancellationToken)
    {
        return SetArchived(id, true, cancellationToken);
    }

    [HttpPost("{id:long}/restore")]
    public Task<IActionResult> Restore(long id, CancellationToken cancellationToken)
    {
        return SetArchived(id, false, cancellationToken);
    }

    [HttpPost("{id:long}/testImap")]
    public async Task<IActionResult> TestImap(long id, CancellationToken cancellationToken)
    {
        var mailbox = await database.Mailboxes.AsNoTracking().FirstOrDefaultAsync(mailbox =>
            mailbox.Id == id && mailbox.Address != null && !mailbox.Archived, cancellationToken);
        if (mailbox == null)
            return NotFound();

        await database.AdminActions.AddAsync(new AdminAction($"Tested IMAP connection for mailbox {id}")
        {
            PerformedById = HttpContext.AuthenticatedUserOrThrow().Id,
        }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await using var client = new ImapClient();
            await connections.ConnectImap(client, mailbox, timeout.Token);
            await client.Inbox.OpenAsync(FolderAccess.ReadOnly, timeout.Token);
            return Ok();
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("IMAP test failed for mailbox {MailboxId}: {ErrorType}", id, e.GetType().Name);
            return Problem("The IMAP connection failed. Check the saved server, port, password, and TLS settings.",
                statusCode: 502);
        }
    }

    private static string DescribeChange(MailboxSettingsForm request)
    {
        var grants = string.Join(", ", request.Grants.OrderBy(grant => grant.UserId).Select(grant =>
            $"{grant.UserId} ({(grant.CanSend ? "read/send" : "read")})"));
        return $"Name: {request.Name.Trim()}, address: {request.Address.Trim()}, active: {request.Active}, " +
            $"IMAP: {request.ImapHost.Trim()}:{request.ImapPort}, SMTP enabled: {request.SendingEnabled}, " +
            $"SMTP: {request.SmtpHost?.Trim()}:{request.SmtpPort}, " +
            $"password set: {!string.IsNullOrEmpty(request.Password)}, grants: {grants}";
    }

    private async Task<string?> ValidateSettings(MailboxSettingsForm request, CancellationToken cancellationToken)
    {
        if (request.Name.Any(char.IsControl))
            return "Enter a single-line mailbox name.";

        if (!MailboxMime.IsAddress(request.Address.Trim()))
            return "Enter a single email address.";

        if (request.Grants.Any(grant => grant == null! || grant.UserId < 1))
            return "Select a valid account for each grant.";

        var userIds = request.Grants.Select(grant => grant.UserId).Distinct().ToArray();
        if (userIds.Length != request.Grants.Count)
            return "Each account can have only one access grant.";

        if (await database.Users.CountAsync(user => userIds.Contains(user.Id), cancellationToken) != userIds.Length)
            return "One or more accounts no longer exist.";

        return null;
    }

    private void ApplySettings(Mailbox mailbox, MailboxSettingsForm request)
    {
        mailbox.Name = request.Name.Trim();
        mailbox.Address = request.Address.Trim();
        mailbox.NormalizedAddress = mailbox.Address.ToUpperInvariant();
        mailbox.Disabled = !request.Active;
        mailbox.ImapHost = request.ImapHost.Trim();
        mailbox.ImapPort = request.ImapPort;
        mailbox.SendingEnabled = request.SendingEnabled;
        if (request.SendingEnabled)
        {
            mailbox.SmtpHost = request.SmtpHost!.Trim();
            mailbox.SmtpPort = request.SmtpPort;
        }

        if (!string.IsNullOrEmpty(request.Password))
            mailbox.ProtectedPassword = connections.ProtectPassword(request.Password);

        mailbox.Version = Guid.NewGuid();

        var requested = request.Grants.ToDictionary(grant => grant.UserId);
        foreach (var existing in mailbox.Grants.ToList())
        {
            if (requested.Remove(existing.UserId, out var replacement))
            {
                existing.CanSend = replacement.CanSend;
            }
            else
            {
                mailbox.Grants.Remove(existing);
            }
        }

        foreach (var grant in requested.Values)
            mailbox.Grants.Add(new MailboxGrant { UserId = grant.UserId, CanSend = grant.CanSend });
    }

    private async Task<IActionResult> SetArchived(long id, bool archived, CancellationToken cancellationToken)
    {
        var mailbox = await database.Mailboxes.FirstOrDefaultAsync(mailbox =>
            mailbox.Id == id && mailbox.Address != null, cancellationToken);
        if (mailbox == null)
            return NotFound();

        if (mailbox.Archived == archived)
            return Ok();

        mailbox.Archived = archived;
        mailbox.Version = Guid.NewGuid();
        if (!archived)
            mailbox.Disabled = true;

        var userId = HttpContext.AuthenticatedUserOrThrow().Id;
        var action = archived ? "archived" : "restored";
        await database.AdminActions.AddAsync(new AdminAction($"Mailbox {id} {action}") { PerformedById = userId },
            cancellationToken);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("This mailbox changed. Refresh its settings and try again.");
        }

        logger.LogInformation("Mailbox {MailboxId} {Action} by user {UserId}", id, action, userId);
        return Ok();
    }
}
