namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using Filters;
using Hangfire;
using Jobs.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Utilities;

/// <summary>
///   Manages redirects from unused wiki permalinks to other wiki pages
/// </summary>
[APIKeyScope(APIKeyScope.Wiki)]
[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeGroupMemberFilter(RequiredGroup = GroupType.WikiRedirectEditor, AllowAdmin = true)]
public class WikiRedirectsController(ILogger<WikiRedirectsController> logger, NotificationsEnabledDb database,
    IBackgroundJobClient jobClient) : Controller
{
    [HttpGet]
    public async Task<PagedResult<WikiRedirectDTO>> GetList([Required] string sortColumn,
        [Required] SortDirection sortDirection, [Required] [Range(1, int.MaxValue)] int page,
        [Required] [Range(1, 100)] int pageSize)
    {
        IQueryable<WikiRedirect> query;

        try
        {
            query = database.WikiRedirects.AsNoTracking().OrderBy(sortColumn, sortDirection);
        }
        catch (ArgumentException e)
        {
            logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        var objects = await query.ToPagedResultAsync(page, pageSize);

        return objects.ConvertResult(i => i.GetDTO());
    }

    [HttpPost]
    public async Task<IActionResult> CreateRedirect([Required] [FromBody] WikiRedirectDTO request)
    {
        request.FromSlug = request.FromSlug.Trim();
        request.Target = request.Target.Trim();

        if (!WikiRoutes.IsArticleSlug(request.FromSlug))
            return BadRequest("Invalid wiki permalink to redirect from");

        if (ValidateTarget(request) is { } invalid)
            return invalid;

        if (await database.WikiRedirects.AnyAsync(r => r.FromSlug == request.FromSlug))
            return BadRequest("A redirect from the given permalink already exists");

        if (await database.VersionedPages.AnyAsync(p => p.Type == PageType.WikiPage &&
                p.Permalink == request.FromSlug))
        {
            return BadRequest("A wiki page with that permalink exists, so a redirect would never be used");
        }

        var redirect = new WikiRedirect(request.FromSlug, request.Target);
        var user = HttpContext.AuthenticatedUserOrThrow();

        await database.WikiRedirects.AddAsync(redirect);
        await database.AdminActions.AddAsync(
            new AdminAction($"New wiki redirect created for: {redirect.FromSlug}", "Linking to " + redirect.Target)
            {
                PerformedById = user.Id,
            });

        await database.SaveChangesAsync();
        ClearCache(redirect);

        logger.LogInformation("New wiki redirect {From} -> {To} created by {Email}", redirect.FromSlug,
            redirect.Target, user.Email);

        return Ok();
    }

    [HttpPut]
    public async Task<IActionResult> UpdateRedirect([Required] [FromBody] WikiRedirectDTO request)
    {
        var redirect = await database.WikiRedirects.FindAsync(request.FromSlug);

        if (redirect == null)
            return NotFound();

        request.Target = request.Target.Trim();
        if (ValidateTarget(request) is { } invalid)
            return invalid;

        var (changes, description, _) = ModelUpdateApplyHelper.ApplyUpdateRequestToModel(redirect, request);

        if (!changes)
            return Ok();

        redirect.UpdatedAt = DateTime.UtcNow;

        var user = HttpContext.AuthenticatedUserOrThrow();
        await database.AdminActions.AddAsync(new AdminAction($"Wiki redirect {redirect.FromSlug} edited",
            description)
        {
            PerformedById = user.Id,
        });

        await database.SaveChangesAsync();
        ClearCache(redirect);

        logger.LogInformation("Wiki redirect {From} edited by {Email}, changes: {Description}", redirect.FromSlug,
            user.Email, description);
        return Ok();
    }

    [HttpDelete]
    public async Task<IActionResult> DeleteRedirect([Required] string from)
    {
        var redirect = await database.WikiRedirects.FindAsync(from);

        if (redirect == null)
            return NotFound();

        var user = HttpContext.AuthenticatedUserOrThrow();

        database.WikiRedirects.Remove(redirect);

        await database.AdminActions.AddAsync(
            new AdminAction($"Wiki redirect {redirect.FromSlug} deleted", JsonSerializer.Serialize(redirect.GetDTO()))
            {
                PerformedById = user.Id,
            });

        await database.SaveChangesAsync();
        ClearCache(redirect);

        logger.LogInformation("Wiki redirect {From} deleted by {Email}", redirect.FromSlug, user.Email);
        return Ok();
    }

    [NonAction]
    private BadRequestObjectResult? ValidateTarget(WikiRedirectDTO request)
    {
        if (!WikiRoutes.IsValidRedirectTarget(request.Target))
        {
            return BadRequest("Invalid target. Use a page permalink, optionally with a section " +
                "(Page#section-name), or a category (Category:Permalink)");
        }

        if (request.Target.Split('#', 2)[0] == request.FromSlug)
            return BadRequest("Cannot redirect to itself");

        return null;
    }

    [NonAction]
    private void ClearCache(WikiRedirect redirect)
    {
        // The CDN may have cached the "not found" page or the previous redirect
        ClearWikiCDNCacheJob.ArticleChanged(jobClient, redirect.FromSlug, null, false);
    }
}
