namespace RevolutionaryWebApp.Server.Controllers;

using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Models;
using Models.Mailboxes;
using Services;
using Services.Mailboxes;
using Shared.Forms;
using Shared.Models.Enums;

[APIKeyScope(APIKeyScope.Administration)]
[ApiController]
[Route("api/v1/[controller]")]
public class MailController(IMailSender mailSender, ApplicationDbContext database, MailboxConnections connections,
    MailboxOutbox outbox) : Controller
{
    [HttpGet]
    public IActionResult IsConfigured()
    {
        if (!mailSender.Configured)
            return BadRequest("Email is not configured");

        return Ok();
    }

    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    [HttpPost("test")]
    public async Task<IActionResult> SendTestMail([FromBody] [Required] EmailTestRequestForm request,
        CancellationToken cancellationToken)
    {
        var recipient = request.Recipient.Trim();
        if (!MailboxMime.IsAddress(recipient))
            return BadRequest("Enter a single email address.");

        Mailbox? mailbox = null;
        if (request.MailboxId.HasValue)
        {
            mailbox = await database.Mailboxes.AsNoTracking().FirstOrDefaultAsync(m =>
                m.Id == request.MailboxId && m.Address != null && !m.Archived &&
                !m.Disabled && m.SendingEnabled, cancellationToken);
            if (mailbox == null)
                return BadRequest("Select an active mailbox that can send.");
        }
        else if (!mailSender.Configured)
        {
            return BadRequest("Default email sending is not configured.");
        }

        var from = mailbox?.Address ?? connections.DefaultAddress;
        var message = new MailboxComposeForm
        {
            Recipient = recipient,
            Subject = "Test Email from ThriveDevCenter",
            Text = "This is a test email from ThriveDevCenter. If you received this, then things are working.",
            Html = "<p>This is a test email from ThriveDevCenter.</p>" +
                "<p>If you received this, then things are working.</p>",
        };

        var delivery = new MailboxDelivery
        {
            MailboxId = mailbox?.Id,
            SourceId = mailbox?.SourceId ?? default,
            FromAddress = from,
            Recipient = recipient,
            Subject = message.Subject,
            IsTest = true,
            Mime = await MailboxMime.Compose(from, mailbox?.Name ?? connections.DefaultName, message, null, null,
                cancellationToken),
        };

        var userId = HttpContext.AuthenticatedUserOrThrow().Id;
        if (!await outbox.Queue(delivery, userId, true, $"Queued test email from {from}", cancellationToken))
            return StatusCode(429, "You have reached your daily mailbox sending limit.");

        return Accepted(delivery.Id);
    }
}
