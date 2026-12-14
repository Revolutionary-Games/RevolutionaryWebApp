namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using DevCenterCommunication.Models;
using Filters;
using Hangfire;
using Hubs;
using Jobs.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Shared.Utilities;
using SharedBase.Utilities;
using Utilities;

/// <summary>
///   Base type for all controllers that manage <see cref="VersionedPage"/>
/// </summary>
public abstract class BasePageController : Controller
{
    protected readonly NotificationsEnabledDb Database;
    protected readonly IBackgroundJobClient JobClient;
    protected readonly IHubContext<NotificationsHub, INotifications> Notifications;
    protected readonly IDistributedCache Cache;

    public BasePageController(NotificationsEnabledDb database, IBackgroundJobClient jobClient,
        IHubContext<NotificationsHub, INotifications> notifications, IDistributedCache cache)
    {
        Database = database;
        JobClient = jobClient;
        Notifications = notifications;
        Cache = cache;
    }

    /// <summary>
    ///   Set to false when unit testing with an in-memory database that doesn't support transactions
    /// </summary>
    public bool UsePageUpdateTransaction { get; set; } = true;

    protected abstract ILogger Logger { get; }
    protected abstract PageType HandledPageType { get; }

    protected abstract GroupType PrimaryPublisherGroupType { get; }
    protected abstract GroupType ExtraAccessGroup { get; }

    protected virtual IQueryable<VersionedPage> EditablePages =>
        Database.VersionedPages.Where(p => p.Type == HandledPageType);

    [NonAction]
    public static bool CheckPageContentRespectsLimits(string content, out ActionResult? failure)
    {
        // Count images and fail if more than 100
        var imageCount = MediaLinkParser.CountDestinations(content);

        if (imageCount > 100)
        {
            failure = new BadRequestObjectResult("Pages may at most use 100 images");
            return false;
        }

        failure = null;
        return true;
    }

    /// <summary>
    ///   Get a List of pages. Should be overridden in base classes, otherwise this endpoint is exposed without
    ///   authentication.
    /// </summary>
    /// <returns>Page info objects</returns>
    [HttpGet]
    public virtual async Task<PagedResult<VersionedPageInfo>> GetList([Required] string sortColumn,
        [Required] SortDirection sortDirection, [Required] [Range(1, int.MaxValue)] int page,
        [Required] [Range(1, 100)] int pageSize, bool deleted = false)
    {
        IQueryable<VersionedPage> query;

        try
        {
            query = EditablePages.AsNoTracking().OrderBy(sortColumn, sortDirection).Where(p => p.Deleted == deleted);
        }
        catch (ArgumentException e)
        {
            Logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        // Remove big objects from the result (and for convenience convert to the info type at the same time)
        var infoQuery = query.Select(p => new VersionedPageInfo
        {
            Id = p.Id,
            CreatedAt = p.CreatedAt,
            UpdatedAt = p.UpdatedAt,
            Title = p.Title,
            Visibility = p.Visibility,
            Permalink = p.Permalink,
            PublishedAt = p.PublishedAt,
            CreatorId = p.CreatorId,
            LastEditorId = p.LastEditorId,
        });

        var objects = await infoQuery.ToPagedResultAsync(page, pageSize);

        return objects;
    }

    [HttpGet("{id:long}")]
    public virtual async Task<ActionResult<VersionedPageDTO>> GetSingle([Required] long id)
    {
        var page = await EditablePages.FirstOrDefaultAsync(p => p.Id == id);

        if (page == null)
            return NotFound();

        var version = await page.GetCurrentVersion(Database);

        return page.GetDTO(version);
    }

    [HttpPost]
    public virtual async Task<ActionResult> CreatePage([Required] [FromBody] VersionedPageDTO pageDTO)
    {
        if (pageDTO.Visibility != PageVisibility.HiddenDraft)
        {
            return BadRequest("Page cannot start in visible mode");
        }

        var user = HttpContext.AuthenticatedUserOrThrow();

        if (await PagesInSameNamespace().FirstOrDefaultAsync(p =>
                p.Title == pageDTO.Title || (p.Permalink != null && p.Permalink == pageDTO.Permalink)) != null)
        {
            return BadRequest("Page with the given title or permalink already exists");
        }

        if (pageDTO.Permalink != null && !ValidatePermalink(pageDTO.Permalink, out var fail))
            return fail;

        if (await ValidatePageProperties(pageDTO) is { } invalid)
            return invalid;

        // Note that if initial content was to be allowed, CheckPageContentRespectsLimits must be called here
        // And also would need to refresh used media

        var page = new VersionedPage(pageDTO.Title)
        {
            Visibility = pageDTO.Visibility,
            Permalink = pageDTO.Permalink,
            Type = HandledPageType,
            CreatorId = user.Id,
            LastEditComment = "Initial version",
            LastEditorId = user.Id,
            WikiCategoryId = pageDTO.WikiCategoryId,
        };

        await Database.VersionedPages.AddAsync(page);

        await Database.ActionLogEntries.AddAsync(
            new ActionLogEntry($"New page (\"{page.Title.Truncate()}\" type: {page.Type}) created")
            {
                PerformedById = user.Id,
                Extended = $"Title: {page.Title}, permalink: {page.Permalink}",
            });

        await Database.SaveChangesAsync();

        return Ok(page.Id.ToString());
    }

    /// <summary>
    ///   Edits a page and preserves its previous content in the version history.
    /// </summary>
    /// <param name="id">Page to edit</param>
    /// <param name="pageDTO">Updated data</param>
    /// <returns>Action result indicating success (returns new page version as string)</returns>
    [HttpPut("{id:long}")]
    public virtual async Task<ActionResult> UpdatePage([Required] long id,
        [Required] [FromBody] VersionedPageDTO pageDTO)
    {
        await using var transaction = UsePageUpdateTransaction ?
            await Database.Database.BeginTransactionAsync() : null;

        var page = await LoadPageForUpdate(id);

        if (page == null)
            return NotFound();

        if (!CanEdit(page, pageDTO, out var editFail))
            return editFail;

        if (await ValidatePageProperties(pageDTO) is { } invalid)
            return invalid;

        var oldVisibility = page.Visibility;
        var oldPermalink = page.Permalink;
        var oldCategoryId = page.WikiCategoryId;
        var oldTitle = page.Title;
        var wikiPage = page.Type == PageType.WikiPage;
        bool newlyPublished = false;

        if (wikiPage && oldVisibility == PageVisibility.VisibleToDevelopers &&
            pageDTO.Visibility == PageVisibility.Public && pageDTO.LastEditComment == page.LastEditComment)
        {
            // Reusing the private revision's comment when publishing would expose unpublished metadata.
            pageDTO.LastEditComment = null;
        }

        if (pageDTO.Visibility != PageVisibility.HiddenDraft)
        {
            // Needs to have a permalink when a page is visible
            if (string.IsNullOrWhiteSpace(pageDTO.Permalink))
            {
                pageDTO.Permalink = !string.IsNullOrWhiteSpace(page.Permalink) ? page.Permalink : (wikiPage ?
                    WikiRoutes.GenerateSlug(pageDTO.Title) :
                    VersionedPageDTO.GeneratePermalinkFromTitle(pageDTO.Title));
            }

            // Published at is set the first time the page is saved when visible
            if (page.PublishedAt == null)
            {
                page.PublishedAt = DateTime.UtcNow;
                newlyPublished = true;
            }
        }
        else if (string.IsNullOrWhiteSpace(pageDTO.Permalink))
        {
            // Don't override permalink if it is set already
            pageDTO.Permalink = page.Permalink;
        }

        if (pageDTO.Permalink != null && !ValidatePermalink(pageDTO.Permalink, out var fail))
            return fail;

        // Enforce content limits so that someone doesn't create a page with a hundred thousand images
        if (!CheckPageContentRespectsLimits(pageDTO.LatestContent, out var failure))
        {
            if (failure != null)
                return failure;

            return BadRequest("Page content exceeds allowed limits (unknown which limit was violated)");
        }

        if (await PagesInSameNamespace().FirstOrDefaultAsync(p => p.Id != page.Id &&
                (p.Title == pageDTO.Title || (p.Permalink != null && p.Permalink == pageDTO.Permalink))) != null)
        {
            return BadRequest("Page with the given updated title or permalink already exists");
        }

        var user = HttpContext.AuthenticatedUserOrThrow();

        // This is always fetched as that allows more easily returning the latest page version number
        int version = await page.GetCurrentVersion(Database);

        var contentChanged = pageDTO.LatestContent != page.LatestContent;
        if (contentChanged || (wikiPage && oldVisibility != pageDTO.Visibility))
        {
            var mediaError = await CheckReferencedMedia(pageDTO.LatestContent);
            if (mediaError != null)
                return mediaError;

            if (version != pageDTO.VersionNumber)
            {
                return BadRequest($"Page version mismatch. Someone has edited the page while you were editing it. " +
                    $"Your version: {pageDTO.VersionNumber} is not the expected: {version}. Please open a new tab, " +
                    $"copy your changes to it and save there. If this is a problem often it would be possible to add " +
                    $"automatic edit merging in many cases.");
            }

            var previousContent = page.LatestContent;
            var previousComment = page.LastEditComment;
            var previousAuthor = page.LastEditorId;
            var previousUpdatedAt = page.UpdatedAt;

            var (changes, description, _) = ModelUpdateApplyHelper.ApplyUpdateRequestToModel(page, pageDTO);

            if (!changes)
                return Problem("Changes to the model should have been applied, but didn't");

            page.LastEditorId = user.Id;
            page.LastEditComment = pageDTO.LastEditComment;
            page.BumpUpdatedAt();

            var previousVersion = page.CreatePreviousVersion(version, previousContent);
            previousVersion.EditedById = previousAuthor;
            previousVersion.EditComment = previousComment;
            if (wikiPage)
            {
                previousVersion.WikiVisibility = oldVisibility;
                previousVersion.CreatedAt = previousUpdatedAt;
                page.WikiPreviousVisibility = oldVisibility;
            }

            await Database.PageVersions.AddAsync(previousVersion);

            ++version;
            await Database.ActionLogEntries.AddAsync(new ActionLogEntry(
                $"Page {page.Id} (\"{page.Title.Truncate()}\") edited, version is now: {version}", description)
            {
                PerformedById = user.Id,
            });
        }
        else
        {
            // Updating just page properties
            // Don't allow editing just the edit comment
            bool newEditComment = pageDTO.LastEditComment != page.LastEditComment;

            page.LastEditComment = pageDTO.LastEditComment;
            var (changes, description, _) = ModelUpdateApplyHelper.ApplyUpdateRequestToModel(page, pageDTO);

            if (!changes)
            {
                if (newEditComment)
                {
                    return BadRequest("Cannot update only the edit comment. Edit something else as well");
                }

                return Ok("No changes");
            }

            page.BumpUpdatedAt();

            await Database.ActionLogEntries.AddAsync(
                new ActionLogEntry($"Page {page.Id} (\"{page.Title.Truncate()}\") properties updated", description)
                {
                    PerformedById = user.Id,
                });
        }

        if (wikiPage && (contentChanged || page.WikiSearchText == null))
            RefreshPageSearchText(page);

        await Database.SaveChangesAsync();

        if (transaction != null)
            await transaction.CommitAsync();

        page.OnEdited(JobClient);

        if (wikiPage)
        {
            var wasPublic = oldVisibility == PageVisibility.Public;
            var isPublic = page.Visibility == PageVisibility.Public;
            var newPermalink = page.Permalink;
            var directoryChanged = wasPublic != isPublic || (isPublic &&
                (oldTitle != page.Title || oldCategoryId != page.WikiCategoryId || oldPermalink != newPermalink));

            ClearWikiCDNCacheJob.ArticleChanged(JobClient, wasPublic ? oldPermalink : null,
                isPublic ? newPermalink : null, directoryChanged, wasPublic && !isPublic);
        }
        else if (newlyPublished)
        {
            JobClient.Schedule<OnNewPagePublishedJob>(x => x.Execute(page.Id, CancellationToken.None),
                TimeSpan.FromSeconds(65));
        }

        if (contentChanged || (wikiPage && oldVisibility != pageDTO.Visibility))
            await EditNotificationsController.SendEditNotice(Notifications, user, page, true);

        // Return the resulting version number so that the client can stay in-sync on the times the version doesn't
        // increment (for example, on first save)
        // This should not be necessary:
        // await page.GetCurrentVersion(Database)).ToString();
        return Ok(version.ToString(CultureInfo.InvariantCulture));
    }

    [HttpDelete("{id:long}")]
    public virtual async Task<ActionResult> DeleteResource([Required] long id)
    {
        await using var transaction = HandledPageType == PageType.WikiPage && UsePageUpdateTransaction ?
            await Database.Database.BeginTransactionAsync() : null;
        var page = await LoadPageForUpdate(id);

        if (page == null)
            return NotFound();

        if (page.Deleted)
            return BadRequest("Page is already deleted");

        if (page.Visibility != PageVisibility.HiddenDraft)
        {
            if (!HttpContext.HasAuthenticatedUserWithGroup(PrimaryPublisherGroupType,
                    AuthenticationScopeRestriction.None) &&
                !HttpContext.HasAuthenticatedUserWithGroup(ExtraAccessGroup, AuthenticationScopeRestriction.None))
            {
                return this.WorkingForbid("Published pages can only be deleted by users with publishing permission");
            }
        }

        page.Deleted = true;
        page.BumpUpdatedAt();

        await Database.ActionLogEntries.AddAsync(
            new ActionLogEntry($"Page {page.Id} (\"{page.Title.Truncate()}\") deleted")
            {
                PerformedById = HttpContext.AuthenticatedUserOrThrow().Id,
            });

        await Database.SaveChangesAsync();

        if (transaction != null)
            await transaction.CommitAsync();

        if (page.Type == PageType.WikiPage && page.Visibility == PageVisibility.Public)
            ClearWikiCDNCacheJob.ArticleChanged(JobClient, page.Permalink, null, true, true);

        return Ok();
    }

    [HttpPost("{id:long}/restore")]
    public virtual async Task<ActionResult> RestoreResource([Required] long id)
    {
        await using var transaction = UsePageUpdateTransaction ?
            await Database.Database.BeginTransactionAsync() : null;
        var page = await LoadPageForUpdate(id);

        if (page == null)
            return NotFound();

        if (!page.Deleted)
            return BadRequest("Page is not in deleted state");

        if (page.Visibility != PageVisibility.HiddenDraft)
        {
            if (!HttpContext.HasAuthenticatedUserWithGroup(PrimaryPublisherGroupType,
                    AuthenticationScopeRestriction.None) &&
                !HttpContext.HasAuthenticatedUserWithGroup(ExtraAccessGroup, AuthenticationScopeRestriction.None))
            {
                return this.WorkingForbid("Published pages can only be restored by users with publish permission");
            }
        }

        var mediaError = await CheckReferencedMedia(page.LatestContent);
        if (mediaError != null)
            return mediaError;

        page.Deleted = false;
        page.BumpUpdatedAt();

        await Database.ActionLogEntries.AddAsync(
            new ActionLogEntry($"Page {page.Id} (\"{page.Title.Truncate()}\") restored")
            {
                PerformedById = HttpContext.AuthenticatedUserOrThrow().Id,
            });

        await Database.SaveChangesAsync();

        if (transaction != null)
            await transaction.CommitAsync();

        if (page.Type == PageType.WikiPage && page.Visibility == PageVisibility.Public)
            ClearWikiCDNCacheJob.ArticleChanged(JobClient, null, page.Permalink, true);

        return Ok();
    }

    /// <summary>
    ///   Lists historical versions. It is recommended by default to sort by version number in descending order.
    /// </summary>
    /// <returns>List of historical version info</returns>
    [HttpGet("{id:long}/versions")]
    public virtual async Task<ActionResult<PagedResult<PageVersionInfo>>> ListResourceVersions([Required] long id,
        [Required] string sortColumn, [Required] SortDirection sortDirection,
        [Required] [Range(1, int.MaxValue)] int page, [Required] [Range(1, 100)] int pageSize)
    {
        var parentPage = await EditablePages.FirstOrDefaultAsync(p => p.Id == id);

        if (parentPage == null)
            return NotFound();

        IQueryable<PageVersion> query;

        try
        {
            query = EditableVersions(id).AsNoTracking().OrderBy(sortColumn, sortDirection);
        }
        catch (ArgumentException e)
        {
            Logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        // Remove big objects from the result (and for convenience convert to the info type at the same time)
        var infoQuery = query.Select(p => new PageVersionInfo
        {
            PageId = p.PageId,
            Version = p.Version,
            EditComment = p.EditComment,
            Deleted = p.Deleted,
            EditedById = p.EditedById,
            CreatedAt = p.CreatedAt,
            TruncatedDiff = p.ReverseDiff.Length > 100 ? p.ReverseDiff.Substring(0, 100) : p.ReverseDiff,
        });

        var objects = await infoQuery.ToPagedResultAsync(page, pageSize);

        return objects;
    }

    /// <summary>
    ///   Gets historical version of a page. This is a POST request as generating the old text may be expensive if
    ///   there are a lot of newer versions.
    /// </summary>
    /// <returns>The generated old version data or an error</returns>
    [HttpPost("{id:long}/versions/{version:int}")]
    public virtual async Task<ActionResult<PageVersionDTO>> GetResourceHistoricalVersion([Required] long id,
        [Required] int version)
    {
        await using var transaction = HandledPageType == PageType.WikiPage && Database.Database.IsRelational() ?
            await Database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead) : null;
        var parentPage = await EditablePages.FirstOrDefaultAsync(p => p.Id == id);

        if (parentPage == null)
            return NotFound();

        if (parentPage.Deleted)
            return BadRequest("Page is in deleted state");

        var pageVersion = await EditableVersions(id).FirstOrDefaultAsync(v => v.Version == version);

        if (pageVersion == null)
            return NotFound();

        if (pageVersion.Deleted)
            return BadRequest("Version is in deleted state");

        var dto = pageVersion.GetDTO();

        try
        {
            await PageRevisionContent.Resolve(Database, Cache, parentPage, dto);
            if (transaction != null)
                await transaction.CommitAsync();
        }
        catch (Exception e)
        {
            Logger.LogError(e, "Generating old page content with diffs failed for viewing");
            return Problem("Failed to generate old page content");
        }

        return dto;
    }

    [HttpPost("{id:long}/versions/{version:int}/revertTo")]
    public virtual async Task<ActionResult> RevertResourceVersion([Required] long id,
        [Required] int version)
    {
        await using var transaction = UsePageUpdateTransaction ?
            await Database.Database.BeginTransactionAsync() : null;

        var page = await LoadPageForUpdate(id);

        if (page == null)
            return NotFound();

        var pageDTO = page.GetDTO(-1);

        if (!CanEdit(page, pageDTO, out var editFail))
            return editFail;

        // Load version after checking edit permission
        var pageVersion = await EditableVersions(id).FirstOrDefaultAsync(v => v.Version == version);

        if (pageVersion == null)
            return NotFound();

        if (pageVersion.Deleted)
            return BadRequest("Version is in deleted state");

        var user = HttpContext.AuthenticatedUserOrThrow();

        var versionDTO = pageVersion.GetDTO();

        try
        {
            await PageRevisionContent.Resolve(Database, Cache, page, versionDTO);
        }
        catch (Exception e)
        {
            Logger.LogError(e, "Generating old page content with diffs failed for reverting to it");
            return Problem("Failed to generate old page content");
        }

        if (string.IsNullOrWhiteSpace(versionDTO.PageContentAtVersion))
        {
            return BadRequest(
                "Page content is empty at the specified version (or an internal server error caused the version " +
                "text to be be incorrectly determined to be empty)");
        }

        if (versionDTO.PageContentAtVersion == page.LatestContent)
            return Ok("Current text matches old version (not reverted)");

        var mediaError = await CheckReferencedMedia(versionDTO.PageContentAtVersion);
        if (mediaError != null)
            return mediaError;

        // Updating page content to revert to the old version
        pageDTO.LatestContent = versionDTO.PageContentAtVersion;

        var previousContent = page.LatestContent;
        var previousComment = page.LastEditComment;
        var previousAuthor = page.LastEditorId;
        var previousUpdatedAt = page.UpdatedAt;

        var (changes, description, _) = ModelUpdateApplyHelper.ApplyUpdateRequestToModel(page, pageDTO);

        if (!changes)
            return Problem("Changes to the model should have been applied, but didn't");

        page.LastEditorId = user.Id;
        page.LastEditComment = $"Reverted to version {version}";
        page.BumpUpdatedAt();

        var previousVersion = page.CreatePreviousVersion(await page.GetCurrentVersion(Database), previousContent);
        previousVersion.EditedById = previousAuthor;
        previousVersion.EditComment = previousComment;
        if (page.Type == PageType.WikiPage)
        {
            previousVersion.WikiVisibility = page.Visibility;
            previousVersion.CreatedAt = previousUpdatedAt;
        }

        await Database.PageVersions.AddAsync(previousVersion);

        await Database.ActionLogEntries.AddAsync(new ActionLogEntry(
            $"Page {page.Id} (\"{page.Title.Truncate()}\") reverted to version: {version}",
            description)
        {
            PerformedById = user.Id,
        });

        RefreshPageSearchText(page);
        await Database.SaveChangesAsync();

        if (transaction != null)
            await transaction.CommitAsync();

        page.OnEdited(JobClient);

        if (page.Type == PageType.WikiPage && page.Visibility == PageVisibility.Public)
            ClearWikiCDNCacheJob.ArticleChanged(JobClient, null, page.Permalink, false);

        await EditNotificationsController.SendEditNotice(Notifications, user, page, true);

        return Ok();
    }

    [NonAction]
    protected virtual Task<VersionedPage?> LoadPageForUpdate(long id)
    {
        return EditablePages.FirstOrDefaultAsync(p => p.Id == id);
    }

    [NonAction]
    protected virtual Task<ActionResult?> ValidatePageProperties(VersionedPageDTO page)
    {
        page.WikiCategoryId = null;
        page.WikiWebOnly = false;
        page.ThriveopediaInternalName = null;
        page.ThriveopediaStages = ThriveopediaStages.Unrestricted;
        page.ThriveopediaNotice = ThriveopediaNotice.None;
        return Task.FromResult<ActionResult?>(null);
    }

    [NonAction]
    protected virtual IQueryable<PageVersion> EditableVersions(long pageId)
    {
        return Database.PageVersions.Where(v => v.PageId == pageId);
    }

    [NonAction]
    protected virtual void RefreshPageSearchText(VersionedPage page)
    {
    }

    [NonAction]
    protected virtual bool ValidatePermalink(string permalink, out ActionResult failure)
    {
        if (permalink.Contains(' '))
        {
            failure = BadRequest("Permalink cannot have spaces");
            return false;
        }

        foreach (var character in permalink)
        {
            switch (character)
            {
                case <= '"':
                case >= '$' and <= ')':
                case ',':
                case '?':
                case '\\':
                case '`':
                case >= (char)127:
                {
                    failure = BadRequest("Permalink cannot have special characters");
                    return false;
                }
            }
        }

        failure = new OkResult();
        return true;
    }

    private IQueryable<VersionedPage> PagesInSameNamespace()
    {
        var pages = Database.VersionedPages.AsNoTracking();
        return HandledPageType == PageType.WikiPage ?
            pages.Where(p => p.Type == PageType.WikiPage) :
            pages.Where(p => p.Type != PageType.WikiPage);
    }

    private bool CanEdit(VersionedPage page, VersionedPageDTO pageDTO, out ActionResult failResult)
    {
        if (page.Type != HandledPageType)
        {
            failResult = NotFound();
            return false;
        }

        if (page.Deleted)
        {
            failResult = BadRequest("Page is in deleted state");
            return false;
        }

        // Changing visibility requires extra permissions
        if (page.Visibility != pageDTO.Visibility)
        {
            if (!HttpContext.HasAuthenticatedUserWithGroup(PrimaryPublisherGroupType,
                    AuthenticationScopeRestriction.None) &&
                !HttpContext.HasAuthenticatedUserWithGroup(ExtraAccessGroup, AuthenticationScopeRestriction.None))
            {
                failResult = this.WorkingForbid("You lack required permissions to edit visibility");
                return false;
            }

            // Making a developer-only page visible to others (even as a hidden draft) could leak private content,
            // so only admins are allowed to do that
            if (page.Visibility == PageVisibility.VisibleToDevelopers &&
                !HttpContext.HasAuthenticatedUserWithGroup(GroupType.Admin, AuthenticationScopeRestriction.None))
            {
                failResult = this.WorkingForbid(
                    "Only site admins can change the visibility of a page that is visible only to developers");
                return false;
            }
        }

        // Published pages need extra permissions to edit
        if (pageDTO.Visibility != PageVisibility.HiddenDraft)
        {
            if (!HttpContext.HasAuthenticatedUserWithGroup(PrimaryPublisherGroupType,
                    AuthenticationScopeRestriction.None) &&
                !HttpContext.HasAuthenticatedUserWithGroup(ExtraAccessGroup, AuthenticationScopeRestriction.None))
            {
                failResult = this.WorkingForbid("You lack required permissions to edit this as it is not a draft");
                return false;
            }
        }

        failResult = new OkResult();
        return true;
    }

    private async Task<ActionResult?> CheckReferencedMedia(string content)
    {
        var unavailable = await MediaFileLifecycle.FindUnavailablePageMedia(Database, content);
        if (unavailable == null)
            return null;

        var (id, deletedName) = unavailable.Value;
        if (deletedName != null)
            return Conflict($"Media file \"{deletedName}\" is deleted. Restore it or remove it from the page.");

        return BadRequest($"Media file {id} does not exist. Remove it from the page.");
    }
}
