namespace RevolutionaryWebApp.Server.Controllers;

using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Models;
using Services.Mailboxes;
using Shared.Models;
using Shared.Models.Enums;

[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MailboxDeliveriesController(ApplicationDbContext database, MailboxOutbox outbox) : Controller
{
    [HttpGet]
    public async Task<PagedResult<MailboxDeliveryInfo>> List([Range(1, 1000000)] int page = 1,
        [Range(1, 100)] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var query = database.MailboxDeliveries.AsNoTracking()
            .OrderByDescending(delivery => delivery.CreatedAt).ThenByDescending(delivery => delivery.Id)
            .Select(delivery => new MailboxDeliveryInfo
            {
                Id = delivery.Id,
                MailboxId = delivery.MailboxId,
                From = delivery.FromAddress,
                To = delivery.Recipient,
                Subject = delivery.Subject,
                RequestedById = delivery.RequestedById,
                CreatedAt = delivery.CreatedAt,
                SentAt = delivery.SentAt,
                Status = delivery.Status,
                Error = delivery.Error,
            });
        return await query.ToPagedResultAsync(page, pageSize);
    }

    [HttpPost("{id:long}/retry")]
    public async Task<IActionResult> Retry(long id, CancellationToken cancellationToken)
    {
        var result = await outbox.Retry(id, HttpContext.AuthenticatedUserOrThrow().Id, cancellationToken);
        return result switch
        {
            MailboxRetryResult.Queued => Accepted(),
            MailboxRetryResult.NotFound => NotFound(),
            MailboxRetryResult.QuotaExceeded => StatusCode(429, "You have reached your daily mailbox sending limit."),
            _ => Conflict("This delivery cannot be retried. Check the mailbox and current delivery status."),
        };
    }
}
