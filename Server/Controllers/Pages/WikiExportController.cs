namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Models;
using Services;
using Shared.Models.Enums;

[ApiController]
[Route("api/v1/wiki/export")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
[APIKeyScope(APIKeyScope.Wiki)]
public class WikiExportController(ApplicationDbContext database, WikiExportService exporter) : Controller
{
    private static readonly JsonSerializerOptions RegistryJson = new();

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var categories = await database.WikiCategories.AsNoTracking().OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var articles = await WikiQueries.Articles(database).Where(p => !p.WikiWebOnly && p.WikiCategoryId != null)
            .OrderBy(p => p.WikiCategoryOrder == null).ThenBy(p => p.WikiCategoryOrder).ThenBy(p => p.Title)
            .ThenBy(p => p.Id).ToListAsync(cancellationToken);
        var linkTargets = await WikiLinkTargets.Load(database, cancellationToken);

        try
        {
            return Json(exporter.Export(categories, articles, linkTargets), RegistryJson);
        }
        catch (InvalidOperationException e)
        {
            return Problem(e.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }
}
