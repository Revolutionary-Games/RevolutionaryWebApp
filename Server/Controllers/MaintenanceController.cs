namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using Filters;
using Hangfire;
using Jobs.Maintenance;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Utilities;

[APIKeyScope(APIKeyScope.Administration)]
[ApiController]
[Route("api/v1/[controller]")]
public class MaintenanceController : Controller
{
    private readonly ILogger<MaintenanceController> logger;
    private readonly NotificationsEnabledDb database;
    private readonly IBackgroundJobClient jobClient;

    public MaintenanceController(ILogger<MaintenanceController> logger, NotificationsEnabledDb database,
        IBackgroundJobClient jobClient)
    {
        this.logger = logger;
        this.database = database;
        this.jobClient = jobClient;
    }

    [HttpGet]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public async Task<PagedResult<ExecutedMaintenanceOperationDTO>> Get([Required] string sortColumn,
        [Required] SortDirection sortDirection, [Required] [Range(1, int.MaxValue)] int page,
        [Required] [Range(1, 100)] int pageSize)
    {
        IQueryable<ExecutedMaintenanceOperation> query;

        try
        {
            query = database.ExecutedMaintenanceOperations.AsNoTracking().OrderBy(sortColumn, sortDirection);
        }
        catch (ArgumentException e)
        {
            logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        var objects = await query.ToPagedResultAsync(page, pageSize);

        return objects.ConvertResult(i => i.GetDTO());
    }

    [HttpPost("start")]
    [RequireSudoMode]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public async Task<IActionResult> StartMaintenanceOperation([FromBody] string operationName)
    {
        if (string.IsNullOrWhiteSpace(operationName))
        {
            return BadRequest("No operation type specified");
        }

        (string Name, string? ExtraDescription, Action<IBackgroundJobClient, long> Start) operation;

        try
        {
            operation = EnumerateMaintenanceOperations().First(t => t.Name == operationName);
        }
        catch (InvalidOperationException)
        {
            return BadRequest("Bad operation type specified");
        }

        // Ensure a maintenance of that type is not running yet
        var conflict = await database.ExecutedMaintenanceOperations.FirstOrDefaultAsync(o =>
            o.FinishedAt == null && o.OperationType == operation.Name);

        var hourCutoff = DateTime.UtcNow - TimeSpan.FromHours(1);

        // Give a one-hour grace period to retry a failing job
        if (conflict != null && conflict.CreatedAt > hourCutoff)
        {
            return BadRequest("A maintenance operation of that type is already running (please make sure it can " +
                "finish or wait an hour to retry)");
        }

        var user = HttpContext.AuthenticatedUserOrThrow();

        // And also ensure there haven't been too many ran maintenance operations
        var operationCount = await database.ExecutedMaintenanceOperations.CountAsync(o =>
            (o.PerformedById == null || o.PerformedById == user.Id) && o.CreatedAt > hourCutoff);

        if (operationCount > 30)
        {
            return BadRequest("Too many maintenance operations have ran very recently");
        }

        await database.AdminActions.AddAsync(new AdminAction($"Maintenance operation {operation.Name} started")
        {
            PerformedById = user.Id,
        });

        var operationData = new ExecutedMaintenanceOperation(operation.Name)
        {
            PerformedById = user.Id,
        };

        await database.ExecutedMaintenanceOperations.AddAsync(operationData);

        await database.SaveChangesAsync();

        logger.LogInformation("Started maintenance operation {Name}, by {Email}, operation id: {Id}", operation.Name,
            user.Email, operationData.Id);

        try
        {
            operation.Start(jobClient, operationData.Id);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to start maintenance operation");

            operationData.Failed = true;
            operationData.ExtendedDescription = "Failed to queue job for running";

            await database.SaveChangesAsync();

            return Problem("Internal server error starting the operation");
        }

        return Ok();
    }

    [HttpGet("available")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public IEnumerable<AvailableMaintenanceOperation> GetAvailableMaintenanceOperations()
    {
        return EnumerateMaintenanceOperations()
            .Select(t => new AvailableMaintenanceOperation(t.Name, t.ExtraDescription ?? "No description"));
    }

    [NonAction]
    private static IEnumerable<(string Name, string? ExtraDescription, Action<IBackgroundJobClient, long> Start)>
        EnumerateMaintenanceOperations()
    {
        yield return ("recountFolders", "Recount all folder items (fixes inaccurate counts)", StartFolderRecount);
        yield return ("cleanSessions", "Delete all sessions that are older than one hour", StartCleanSessions);
        yield return ("cleanStaticCDN", "Purge static assets from CDN", CleanStaticCDN);
        yield return ("backfillMediaDimensions", "Read missing original image dimensions from media storage",
            StartBackfillMediaDimensions);
        yield return ("backfillPngWebpPreviews", "Generate WebP previews for existing PNG uploads",
            StartBackfillPngWebpPreviews);
        yield return ("optimizeOldNewsImages",
            "Update PNG media links in news posts published over six months ago",
            StartOptimizeOldNewsImages);

        yield return ("clearOldCIImages", "Mark all CI images for deletion, and schedule cleanup in 90 days",
            StartClearOldCIImages);

        yield return ("cleanDuplicateDictionaryLanguages",
            "Remove empty duplicate dictionary entries for equivalent languages; fail if multiple entries contain " +
            "translations or explanations", StartCleanDuplicateDictionaryLanguages);

        yield return ("refreshWikiSearchText",
            "Regenerate the full-text search text of all wiki pages (needed after search text extraction changes)",
            StartRefreshWikiSearchText);

        /*yield return ("importFiderSuggestions",
            "Import suggestions from the old Fider suggestions site (from a database dump in temp/fider-import). " +
            "Already imported suggestions are skipped", StartFiderSuggestionsImport);*/

        // Import jobs turned off until we need them again (not yet)
        // yield return ("importMediaWiki",
        //     "Import the old MediaWiki wiki pages (from temp/mediawiki-import). Requires the wiki " +
        //     "categories to exist", StartMediaWikiImport);

        // Not required for now
        // yield return ("importWordPress", "Import WordPress posts (from temp/wordpress-import)",
        //     StartWordPressImportPosts);
    }

    [NonAction]
    private static void StartCleanSessions(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<ClearAllSlightlyInactiveSessions>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartFolderRecount(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<RecountFolderItemsJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartWordPressImportPosts(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<ImportWordPressPosts>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartFiderSuggestionsImport(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<ImportFiderSuggestions>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartMediaWikiImport(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<ImportMediaWikiPages>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void CleanStaticCDN(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<CleanStaticCDNJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartBackfillMediaDimensions(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<BackfillMediaDimensionsJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartBackfillPngWebpPreviews(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<BackfillPngWebpPreviewsJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartOptimizeOldNewsImages(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<OptimizeOldNewsImagesJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartClearOldCIImages(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<ClearOldCIImagesPrepareJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartCleanDuplicateDictionaryLanguages(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<CleanDuplicateDictionaryLanguagesJob>(x => x.Execute(operationId, CancellationToken.None));
    }

    [NonAction]
    private static void StartRefreshWikiSearchText(IBackgroundJobClient jobClient, long operationId)
    {
        jobClient.Enqueue<RefreshWikiSearchTextJob>(x => x.Execute(operationId, CancellationToken.None));
    }
}
