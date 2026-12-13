namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Authorization;
using Hangfire;
using Hubs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Services;
using Shared.Forms;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Utilities;

[APIKeyScope(APIKeyScope.Wiki)]
[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeGroupMemberFilter(RequiredGroup = GroupType.WikiEditor, AllowDevelopers = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class WikiPagesController(ILogger<WikiPagesController> logger, NotificationsEnabledDb database,
    IBackgroundJobClient jobs, IHubContext<NotificationsHub, INotifications> notifications,
    IDistributedCache cache, WikiContentService content) : BasePageController(database, jobs, notifications, cache)
{
    private const int MaxFullTextSearchResults = 100;

    protected override ILogger Logger => logger;
    protected override PageType HandledPageType => PageType.WikiPage;
    protected override GroupType PrimaryPublisherGroupType => GroupType.WikiEditor;
    protected override GroupType ExtraAccessGroup => GroupType.Developer;

    protected override IQueryable<VersionedPage> EditablePages => CanReadPrivate ? base.EditablePages :
        base.EditablePages.Where(p => p.Visibility != PageVisibility.VisibleToDevelopers);

    private bool CanReadPrivate => HttpContext.HasAuthenticatedUserWithGroup(GroupType.Developer,
        AuthenticationScopeRestriction.None);

    /// <summary>
    ///   Finds all wiki pages that contain a text (case-insensitively) in their title or latest content. This is
    ///   a POST request as this scans all page contents and is therefore expensive.
    /// </summary>
    [HttpPost("fullTextSearch")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
    public async Task<ActionResult<WikiFullTextSearchResult>> FullTextSearch(
        [Required] [FromBody] WikiFullTextSearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.SearchText))
            return BadRequest("Search text must not be only whitespace");

        var searchText = request.SearchText.ToLowerInvariant();

        var pages = await EditablePages.AsNoTracking()
            .Where(p => !p.Deleted && (p.Title.ToLower().Contains(searchText) ||
                p.LatestContent.ToLower().Contains(searchText)))
            .OrderBy(p => p.Title).ThenBy(p => p.Id).Take(MaxFullTextSearchResults + 1)
            .Select(p => new VersionedPageInfo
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
            }).ToListAsync();

        var moreResults = pages.Count > MaxFullTextSearchResults;
        if (moreResults)
            pages.RemoveAt(pages.Count - 1);

        return new WikiFullTextSearchResult
        {
            Pages = pages,
            MoreResults = moreResults,
        };
    }

    [NonAction]
    protected override Task<VersionedPage?> LoadPageForUpdate(long id)
    {
        if (!Database.Database.IsNpgsql() || Database.Database.CurrentTransaction == null)
            return base.LoadPageForUpdate(id);

        var canReadPrivate = CanReadPrivate;
        return Database.VersionedPages.FromSqlInterpolated(
                $"""SELECT * FROM versioned_pages WHERE id = {id} FOR UPDATE""")
            .FirstOrDefaultAsync(p => p.Type == PageType.WikiPage &&
                (canReadPrivate || p.Visibility != PageVisibility.VisibleToDevelopers));
    }

    [NonAction]
    protected override async Task<ActionResult?> ValidatePageProperties(VersionedPageDTO page)
    {
        if (!Enum.IsDefined(page.Visibility))
            return BadRequest("Invalid wiki visibility");

        if (page.Visibility == PageVisibility.VisibleToDevelopers && !CanReadPrivate)
            return this.WorkingForbid("Only developers can create or edit private wiki pages");

        if (!page.WikiCategoryId.HasValue || !await Database.WikiCategories.AnyAsync(c => c.Id == page.WikiCategoryId))
            return BadRequest("Select an existing wiki category");

        if (page.ThriveopediaInternalName is { } name)
        {
            page.ThriveopediaInternalName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            if (page.ThriveopediaInternalName is { } internalName && !WikiRoutes.IsValidSlug(internalName))
                return BadRequest("Invalid Thriveopedia internal name");
        }

        if (!WikiContentService.ValidStages(page.ThriveopediaStages) || !Enum.IsDefined(page.ThriveopediaNotice))
            return BadRequest("Invalid Thriveopedia stage or notice");

        return null;
    }

    [NonAction]
    protected override IQueryable<PageVersion> EditableVersions(long pageId)
    {
        var versions = base.EditableVersions(pageId);
        if (!CanReadPrivate)
        {
            versions = versions.Where(v => v.WikiVisibility == PageVisibility.Public ||
                v.WikiVisibility == PageVisibility.HiddenDraft);
        }

        return versions;
    }

    [NonAction]
    protected override bool ValidatePermalink(string permalink, out ActionResult failure)
    {
        if (!WikiRoutes.IsArticleSlug(permalink))
        {
            failure = BadRequest("Use a wiki permalink made of letters, numbers, underscores, dots, " +
                "parentheses or hyphens, starting with a letter or number");
            return false;
        }

        failure = new OkResult();
        return true;
    }

    [NonAction]
    protected override void RefreshPageSearchText(VersionedPage page)
    {
        page.WikiSearchText = content.GetSearchText(page.LatestContent);
    }
}
