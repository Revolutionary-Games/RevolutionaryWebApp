namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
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
    protected override ILogger Logger => logger;
    protected override PageType HandledPageType => PageType.WikiPage;
    protected override GroupType PrimaryPublisherGroupType => GroupType.WikiEditor;
    protected override GroupType ExtraAccessGroup => GroupType.Developer;

    protected override IQueryable<VersionedPage> EditablePages => CanReadPrivate ? base.EditablePages :
        base.EditablePages.Where(p => p.Visibility != PageVisibility.VisibleToDevelopers);

    private bool CanReadPrivate => HttpContext.HasAuthenticatedUserWithGroup(GroupType.Developer,
        AuthenticationScopeRestriction.None);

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
