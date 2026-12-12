namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Authorization;
using DevCenterCommunication.Models;
using Hangfire;
using Jobs.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Npgsql;
using Services;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Utilities;

[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeGroupMemberFilter(RequiredGroup = GroupType.WikiEditor, AllowDevelopers = true)]
public class WikiCategoriesController(NotificationsEnabledDb database, IBackgroundJobClient jobs,
    ILogger<WikiCategoriesController> logger) : Controller
{
    [HttpGet]
    public async Task<List<WikiCategoryDTO>> GetList()
    {
        var categories = await database.WikiCategories.AsNoTracking().OrderBy(c => c.Name).ThenBy(c => c.Id)
            .ToListAsync();
        return categories.Select(c => c.GetDTO()).ToList();
    }

    [HttpPost]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public Task<ActionResult<WikiCategoryDTO>> Create(WikiCategoryDTO request)
    {
        return Save(null, request);
    }

    [HttpPut("{id:long}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public Task<ActionResult<WikiCategoryDTO>> Update(long id, WikiCategoryDTO request)
    {
        return Save(id, request);
    }

    [HttpDelete("{id:long}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public async Task<IActionResult> Delete(long id)
    {
        var category = await database.WikiCategories.FindAsync(id);
        if (category == null)
            return NotFound();

        if (await database.WikiCategories.AnyAsync(c => c.ParentId == id) ||
            await database.VersionedPages.AnyAsync(p => p.WikiCategoryId == id))
        {
            return Conflict("Move the category's pages and subcategories before deleting it");
        }

        var user = HttpContext.AuthenticatedUserOrThrow();
        database.WikiCategories.Remove(category);
        await database.AdminActions.AddAsync(new AdminAction($"Deleted wiki category {category.Name} ({id})")
        {
            PerformedById = user.Id,
        });

        try
        {
            await database.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
                                          {
                                              SqlState: PostgresErrorCodes.ForeignKeyViolation,
                                          })
        {
            return Conflict("This category is now in use");
        }

        ClearWikiCDNCacheJob.LayoutChanged(jobs);
        logger.LogInformation("Wiki category {CategoryId} deleted by {UserId}", id, user.Id);
        return NoContent();
    }

    private static bool IsCategoryConflict(Exception? failure)
    {
        return failure is PostgresException
        {
            SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.UniqueViolation or
            PostgresErrorCodes.ForeignKeyViolation,
        };
    }

    [NonAction]
    private async Task<ActionResult<WikiCategoryDTO>> Save(long? id, WikiCategoryDTO request)
    {
        var slug = string.IsNullOrWhiteSpace(request.Permalink) ?
            WikiRoutes.GenerateSlug(request.Name) :
            request.Permalink;
        if (!WikiRoutes.IsValidSlug(slug))
            return BadRequest("Enter a valid category permalink");

        if (!WikiContentService.ValidStages(request.ThriveopediaStages) ||
            (request.ThriveopediaSection is { } section && !Enum.IsDefined(section)))
        {
            return BadRequest("Invalid Thriveopedia settings");
        }

        if (request.Introduction != null &&
            !BasePageController.CheckPageContentRespectsLimits(request.Introduction, out var failure))
        {
            return failure ?? BadRequest("Too many images in category introduction");
        }

        // Concurrent reparenting of two categories must not be able to form a cycle.
        await using var transaction = database.Database.IsRelational() ?
            await database.Database.BeginTransactionAsync(IsolationLevel.Serializable) :
            null;

        if (request.Introduction != null &&
            await MediaFileLifecycle.FindUnavailablePageMedia(database, request.Introduction) is { } unavailable)
        {
            return BadRequest(
                $"Media file {unavailable.Id} is unavailable. Restore it or remove it from the introduction");
        }

        var hierarchy = await database.WikiCategories.AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => c.ParentId);
        var ancestors = new HashSet<long>();
        for (var parent = request.ParentId; parent is { } parentId;)
        {
            if (parentId == id || !ancestors.Add(parentId))
                return BadRequest("A category cannot be its own ancestor");

            if (!hierarchy.TryGetValue(parentId, out parent))
                return BadRequest("The parent category does not exist");
        }

        if (await database.WikiCategories.AnyAsync(c => c.Id != id &&
                (c.Permalink == slug ||
                    (request.ThriveopediaSection.HasValue && c.ThriveopediaSection == request.ThriveopediaSection))))
        {
            return Conflict("That permalink or Thriveopedia section is already assigned to another category");
        }

        WikiCategory? category;
        if (id.HasValue)
        {
            category = await database.WikiCategories.FindAsync(id.Value);
            if (category == null)
                return NotFound();
        }
        else
        {
            category = new WikiCategory();
            await database.WikiCategories.AddAsync(category);
        }

        category.Name = request.Name;
        category.Permalink = slug;
        category.ParentId = request.ParentId;
        category.Introduction = request.Introduction;
        category.ThriveopediaSection = request.ThriveopediaSection;
        category.ThriveopediaStages = request.ThriveopediaStages;
        category.BumpUpdatedAt();

        var user = HttpContext.AuthenticatedUserOrThrow();
        await database.AdminActions.AddAsync(
            new AdminAction($"{(id.HasValue ? "Updated" : "Created")} wiki category {category.Name}")
            {
                PerformedById = user.Id,
            });

        try
        {
            await database.SaveChangesAsync();
            if (transaction != null)
                await transaction.CommitAsync();
        }
        catch (DbUpdateException e) when (IsCategoryConflict(e.InnerException))
        {
            return Conflict("The wiki categories changed while saving. Reload and try again");
        }
        catch (PostgresException e) when (IsCategoryConflict(e))
        {
            return Conflict("The wiki categories changed while saving. Reload and try again");
        }

        ClearWikiCDNCacheJob.LayoutChanged(jobs);
        logger.LogInformation("Wiki category {CategoryId} saved by {UserId}", category.Id, user.Id);
        return category.GetDTO();
    }
}
