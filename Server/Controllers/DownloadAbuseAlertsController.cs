namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using Filters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.CdnStatistics;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Utilities;

/// <summary>
///   Alerts about potential download link abuse detected from the CDN logs
/// </summary>
[APIKeyScope(APIKeyScope.Administration)]
[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
public class DownloadAbuseAlertsController : Controller
{
    private readonly ILogger<DownloadAbuseAlertsController> logger;
    private readonly ApplicationDbContext database;

    public DownloadAbuseAlertsController(ILogger<DownloadAbuseAlertsController> logger, ApplicationDbContext database)
    {
        this.logger = logger;
        this.database = database;
    }

    [HttpGet]
    public async Task<PagedResult<DownloadAbuseAlertDTO>> Get([Required] string sortColumn,
        [Required] SortDirection sortDirection, [Required] [Range(1, int.MaxValue)] int page,
        [Required] [Range(1, 100)] int pageSize, bool showAcknowledged = false)
    {
        IQueryable<DownloadAbuseAlert> query = database.DownloadAbuseAlerts.AsNoTracking().Include(a => a.User);

        if (!showAcknowledged)
            query = query.Where(a => !a.Acknowledged);

        try
        {
            query = query.OrderBy(sortColumn, sortDirection);
        }
        catch (ArgumentException e)
        {
            logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        var result = await query.ToPagedResultAsync(page, pageSize);
        return result.ConvertResult(a => a.GetDTO());
    }

    [HttpGet("unacknowledgedCount")]
    public async Task<int> GetUnacknowledgedCount()
    {
        return await database.DownloadAbuseAlerts.CountAsync(a => !a.Acknowledged);
    }

    [HttpPost("{id:long}/acknowledge")]
    public async Task<IActionResult> Acknowledge([Required] long id)
    {
        var alert = await database.DownloadAbuseAlerts.FindAsync(id);
        if (alert == null)
            return NotFound();

        if (alert.Acknowledged)
            return Ok();

        var user = HttpContext.AuthenticatedUserOrThrow();

        alert.Acknowledged = true;
        alert.AcknowledgedAt = DateTime.UtcNow;
        alert.AcknowledgedById = user.Id;

        await database.AdminActions.AddAsync(new AdminAction($"Download abuse alert {id} acknowledged")
        {
            PerformedById = user.Id,
            TargetUserId = alert.UserId,
        });

        await database.SaveChangesAsync();

        logger.LogInformation("Download abuse alert {Id} acknowledged by {Email}", id, user.Email);
        return Ok();
    }
}
