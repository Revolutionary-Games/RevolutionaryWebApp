namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Models;
using Models.Pages;
using Services;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Utilities;
using static WikiViewModel;

/// <summary>
///   Server-rendered wiki pages for the public CDN and developer-only pages on the application origin.
/// </summary>
[Route("wiki")]
public class WikiController(ApplicationDbContext database, IPageRenderer pageRenderer, WikiContentService content,
    CustomMemoryCache memoryCache, IDistributedCache revisionCache) : Controller
{
    private const int HistoryPageSize = 30;
    private const int RecentEditsCount = 50;

    private static readonly TimeSpan MinimumRevisionCacheTime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan HistoryCacheTime = TimeSpan.FromMinutes(5);

    [HttpGet("{**slug}")]
    public async Task<IActionResult> Article(string? slug)
    {
        slug = slug?.TrimEnd('/');
        if (slug != null && !WikiRoutes.IsArticleSlug(slug))
            return await MissingPage(false);

        return RedirectToCDN(slug != null ? WikiRoutes.Article(slug) : string.Empty) ??
            await GetArticle(slug, false);
    }

    [HttpGet("~/private/wiki/{**slug}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> PrivateArticle(string? slug)
    {
        return GetArticle(slug?.TrimEnd('/'), true);
    }

    [HttpGet("tree")]
    [HttpGet("Page_Tree")]
    public async Task<IActionResult> Tree()
    {
        if (RedirectToCDN("tree") is { } redirect)
            return redirect;

        return await ShowDirectory(null, false);
    }

    [HttpGet("~/private/wiki/tree")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
    public Task<IActionResult> PrivateTree()
    {
        return ShowDirectory(null, true);
    }

    [HttpGet("recent")]
    public async Task<IActionResult> RecentEdits()
    {
        if (RedirectToCDN("recent") is { } redirect)
            return redirect;

        return await ShowRecentEdits(false);
    }

    [HttpGet("~/private/wiki/recent")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> PrivateRecentEdits()
    {
        return ShowRecentEdits(true);
    }

    /// <summary>
    ///   Redirects to a randomly picked wiki article, like the MediaWiki random page feature
    /// </summary>
    [HttpGet("random")]
    public async Task<IActionResult> RandomArticle()
    {
        if (RedirectToCDN("random") is { } redirect)
            return redirect;

        return await RedirectToRandomArticle(false);
    }

    [HttpGet("~/private/wiki/random")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> PrivateRandomArticle()
    {
        return RedirectToRandomArticle(true);
    }

    [HttpGet("Category:{slug}")]
    public async Task<IActionResult> Category(string slug)
    {
        if (!WikiRoutes.IsValidSlug(slug))
            return await MissingPage(false);

        if (RedirectToCDN(WikiRoutes.Category(slug)) is { } redirect)
            return redirect;

        var category = await database.WikiCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Permalink == slug);
        return category != null ? await ShowDirectory(category, false) : await MissingPage(false);
    }

    [HttpGet("~/private/wiki/Category:{slug}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Developer)]
    public async Task<IActionResult> PrivateCategory(string slug)
    {
        var category = WikiRoutes.IsValidSlug(slug) ?
            await database.WikiCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Permalink == slug) :
            null;
        return category != null ? await ShowDirectory(category, true) : await MissingPage(true);
    }

    [HttpGet("search")]
    [HttpGet("~/private/wiki/search")]
    public async Task<IActionResult> Search(string? q, CancellationToken cancellationToken)
    {
        var isPrivate = IsPrivateRequest();
        var rejection = CheckSearchAccess(isPrivate);
        if (rejection != null)
            return rejection;

        if (!isPrivate && RedirectToCDN("search", preserveQuery: true) is { } redirect)
            return redirect;

        var model = await MakeViewModel("Search", "search", isPrivate);
        model.SearchTerm = q != null ? q[..Math.Min(q.Length, 120)] : null;
        model.SearchResults = await WikiQueries.Search(database, model.SearchTerm, Visibility(isPrivate), 50,
            cancellationToken);
        return View("Pages/_WikiSearch", model);
    }

    [HttpGet("search/suggestions")]
    [HttpGet("~/private/wiki/search/suggestions")]
    public async Task<IActionResult> Suggestions(string? q, CancellationToken cancellationToken)
    {
        var isPrivate = IsPrivateRequest();
        var rejection = CheckSearchAccess(isPrivate);
        if (rejection != null)
            return rejection;

        if (!isPrivate && RedirectToCDN("search/suggestions", preserveQuery: true) is { } redirect)
            return redirect;

        var results = await WikiQueries.Search(database, q, Visibility(isPrivate), 8, cancellationToken);
        var basePath = isPrivate ? content.PrivateBase : content.PublicBase;
        return Json(results.Select(hit => new
        {
            hit.Title,
            hit.Snippet,
            Url = basePath + WikiRoutes.Article(hit.Slug),
        }));
    }

    [HttpGet("history/{slug}")]
    public async Task<IActionResult> History(string slug, int? before)
    {
        NoStore();
        if (!WikiRoutes.IsArticleSlug(slug))
            return await MissingPage(false, false);

        if (RedirectToCDN("history/" + Uri.EscapeDataString(slug), preserveQuery: true) is { } redirect)
            return redirect;

        await using var transaction = database.Database.IsRelational() ?
            await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead) :
            null;
        var page = await WikiQueries.Articles(database).Include(p => p.LastEditor)
            .FirstOrDefaultAsync(p => p.Permalink == slug);
        if (page == null)
            return await MissingPage(false, false);

        var current = await page.GetCurrentVersion(database);
        var versions = await PublicRevisions(page.Id).Where(v => !before.HasValue || v.Version < before.Value)
            .OrderByDescending(v => v.Version).Take(HistoryPageSize + 1)
            .Select(v => new WikiRevision(v.Version, v.CreatedAt,
                v.EditedBy == null ? null : v.EditedBy.UserName, v.EditComment)).ToListAsync();
        if (transaction != null)
            await transaction.CommitAsync();

        var next = versions.Count > HistoryPageSize ? versions[HistoryPageSize - 1].Version : (int?)null;
        if (next.HasValue)
            versions.RemoveAt(HistoryPageSize);

        if (!before.HasValue)
        {
            versions.Insert(0, new WikiRevision(current, page.UpdatedAt, page.LastEditor?.UserName,
                page.LastEditComment));
        }

        var model = await MakeViewModel($"History of {page.Title}", WikiRoutes.Article(slug));
        model.Slug = slug;
        model.EditPageId = IsMainPage(page) ? null : page.Id;
        model.CurrentRevision = current;
        model.NextRevisionCursor = next;
        model.Revisions = versions;

        // Edits purge this from the CDN. Older pages of the list use a query string so they aren't cached.
        CachePublic(HistoryCacheTime);

        return View("Pages/_WikiHistory", model);
    }

    [HttpGet("history/{slug}/{version:int:min(1)}")]
    public async Task<IActionResult> Revision(string slug, int version)
    {
        NoStore();
        if (!WikiRoutes.IsArticleSlug(slug))
            return await MissingPage(false, false);

        if (RedirectToCDN(FormattableString.Invariant($"history/{Uri.EscapeDataString(slug)}/{version}")) is
            { } redirect)
        {
            return redirect;
        }

        await using var transaction = database.Database.IsRelational() ?
            await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead) :
            null;
        var page = await WikiQueries.Articles(database).Include(p => p.WikiCategory)
            .FirstOrDefaultAsync(p => p.Permalink == slug);
        if (page == null)
            return await MissingPage(false, false);

        var revision = await PublicRevisions(page.Id).SingleOrDefaultAsync(v => v.Version == version);
        if (revision == null)
        {
            // The latest version is only stored in the page itself, so it is shown at the normal article address.
            // This is not cached as the version number becomes an old revision once the page is edited.
            if (version == await page.GetCurrentVersion(database))
                return Redirect(content.PublicBase + WikiRoutes.Article(slug));

            return await MissingPage(false, false);
        }

        var dto = revision.GetDTO();
        await PageRevisionContent.Resolve(database, revisionCache, page, dto);
        if (transaction != null)
            await transaction.CommitAsync();

        // Old revisions don't change, so they are cached at least as long as the current page, with a minimum time.
        // Page removal, renaming, and title or category changes purge these from the CDN.
        var cacheTime = page.CalculatedDesiredCacheTime();

        page.LatestContent = dto.PageContentAtVersion;
        page.UpdatedAt = revision.CreatedAt;

        cacheTime = TimeSpan.FromTicks(Math.Max(Math.Max(cacheTime.Ticks, page.CalculatedDesiredCacheTime().Ticks),
            MinimumRevisionCacheTime.Ticks));

        var result = await ShowArticle(page, false, historicalVersion: version);
        CachePublic(cacheTime);
        return result;
    }

    [HttpGet("~/edit/wiki/preview/{id:long}")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.WikiEditor, AllowDevelopers = true)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Preview(long id)
    {
        var page = await database.VersionedPages.AsNoTracking().Include(p => p.WikiCategory)
            .FirstOrDefaultAsync(p => p.Id == id && p.Type == PageType.WikiPage && !p.Deleted);
        if (page == null || (page.Visibility == PageVisibility.VisibleToDevelopers &&
                !HttpContext.HasAuthenticatedUserWithGroup(GroupType.Developer, AuthenticationScopeRestriction.None)))
        {
            return NotFound();
        }

        return await ShowArticle(page, page.Visibility == PageVisibility.VisibleToDevelopers, preview: true);
    }

    [HttpGet("robots.txt")]
    public IActionResult Robots()
    {
        return RedirectToCDN("robots.txt") ?? Content("User-agent: *\nAllow: /\n", "text/plain");
    }

    private static PageVisibility Visibility(bool isPrivate)
    {
        return isPrivate ? PageVisibility.VisibleToDevelopers : PageVisibility.Public;
    }

    private static bool IsMainPage(VersionedPage page)
    {
        return page.Permalink is AppInfo.IndexPermalinkName or AppInfo.WikiMainPagePermalink;
    }

    private static WikiLink CategoryLink(WikiCategory category)
    {
        return new WikiLink(category.Name, WikiRoutes.Category(category.Permalink));
    }

    private IQueryable<PageVersion> PublicRevisions(long pageId)
    {
        return database.PageVersions.AsNoTracking().Where(v => v.PageId == pageId && !v.Deleted &&
            v.WikiVisibility == PageVisibility.Public);
    }

    private async Task<IActionResult> GetArticle(string? slug, bool isPrivate)
    {
        if (slug != null && !WikiRoutes.IsArticleSlug(slug))
            return await MissingPage(isPrivate);

        var pages = WikiQueries.Articles(database, Visibility(isPrivate)).Include(p => p.WikiCategory);
        VersionedPage? page;
        if (slug == null)
        {
            page = await pages.Where(p =>
                    p.Permalink == AppInfo.IndexPermalinkName || p.Permalink == AppInfo.WikiMainPagePermalink)
                .OrderByDescending(p => p.Permalink == AppInfo.IndexPermalinkName).FirstOrDefaultAsync();
            if (page == null)
                return await ShowDirectory(null, isPrivate);
        }
        else
        {
            page = await pages.FirstOrDefaultAsync(p => p.Permalink == slug);
            if (page == null)
            {
                // Pages take precedence over redirects, which are only used for the public wiki
                var redirect = isPrivate ?
                    null :
                    await database.WikiRedirects.AsNoTracking().FirstOrDefaultAsync(r => r.FromSlug == slug);

                if (redirect != null && WikiRoutes.IsValidRedirectTarget(redirect.Target))
                {
                    // Cached the same time as missing pages, editing redirects clears the cache
                    CachePublic(TimeSpan.FromMinutes(5));
                    return Redirect(content.PublicBase + WikiRoutes.RedirectTargetPath(redirect.Target));
                }

                return await MissingPage(isPrivate);
            }
        }

        return await ShowArticle(page, isPrivate);
    }

    private async Task<IActionResult> ShowArticle(VersionedPage page, bool isPrivate, bool preview = false,
        int? historicalVersion = null)
    {
        var path = page.Permalink != null ? WikiRoutes.Article(page.Permalink) : string.Empty;
        var model = await MakeViewModel(preview ? $"Preview of {page.Title}" : page.Title, path, isPrivate, preview);
        model.Slug = page.Permalink;
        model.Category = page.WikiCategory != null ? CategoryLink(page.WikiCategory) : null;
        model.Notice = page.ThriveopediaNotice;

        // The main page keeps linking to the general wiki editor
        if (!IsMainPage(page))
            model.EditPageId = page.Id;

        model.DisplayedRevision = historicalVersion;

        bool cacheable = !isPrivate && !preview && !historicalVersion.HasValue;
        var key = ("WikiArticle", page.Id, page.UpdatedAt);
        if (!cacheable || !memoryCache.Cache.TryGetValue(key, out RenderedPage? rendered) || rendered == null)
        {
            rendered = await pageRenderer.RenderPage(page, model.ReadingBase, [], cacheable, database,
                Stopwatch.StartNew(), renderHeadingAnchors: true);
            if (cacheable)
            {
                memoryCache.Cache.Set(key, rendered, new MemoryCacheEntryOptions().SetSize(rendered.RenderedHtml.Length)
                    .SetAbsoluteExpiration(TimeSpan.FromSeconds(9)));
            }
        }

        if (cacheable)
        {
            if (!isPrivate)
                model.CanonicalUrl = model.PublicBase + path;
            CachePublic(page.CalculatedDesiredCacheTime());
        }

        model.Article = rendered;
        return View("Pages/_WikiPage", model);
    }

    private async Task<IActionResult> ShowDirectory(WikiCategory? category, bool isPrivate)
    {
        var path = category != null ? WikiRoutes.Category(category.Permalink) : "tree";
        var title = category?.Name ?? (isPrivate ? "Developer Wiki" : "Page Tree");
        var model = await MakeViewModel(title, path, isPrivate);
        var categories = await database.WikiCategories.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, c.Permalink, c.ParentId }).ToListAsync();
        var articles = await WikiQueries.Articles(database, Visibility(isPrivate))
            .OrderBy(p => p.WikiCategoryOrder == null).ThenBy(p => p.WikiCategoryOrder).ThenBy(p => p.Title)
            .Select(p => new { p.Title, p.Permalink, p.WikiCategoryId, p.WikiCategoryOrder }).ToListAsync();
        var pagesByCategory = articles.ToLookup(p => p.WikiCategoryId,
            p => (Link: new WikiLink(p.Title, WikiRoutes.Article(p.Permalink!)), Order: p.WikiCategoryOrder));
        var categoriesByParent = categories.ToLookup(c => c.ParentId);

        List<WikiDirectoryNode> Nodes(long? parent)
        {
            return categoriesByParent[parent].Select(c => new WikiDirectoryNode(
                    new WikiLink(c.Name, WikiRoutes.Category(c.Permalink)), Nodes(c.Id),
                    pagesByCategory[c.Id].Select(p => p.Link).ToList()))
                .Where(node => !isPrivate || node.Articles.Count > 0 || node.Children.Count > 0).ToList();
        }

        model.Directory = Nodes(category?.Id);
        var directoryArticles = pagesByCategory[category?.Id].ToList();
        model.DirectoryArticles = directoryArticles.Select(p => p.Link).ToList();
        model.DirectoryArticleGroups = WikiCategoryListing.Group(directoryArticles);
        model.DirectoryColumnWidth = WikiCategoryListing.ColumnWidth(model.DirectoryArticles);
        if (category != null)
        {
            var parent = categories.FirstOrDefault(c => c.Id == category.ParentId);
            if (parent != null)
                model.Category = new WikiLink(parent.Name, WikiRoutes.Category(parent.Permalink));

            if (!string.IsNullOrWhiteSpace(category.Introduction))
            {
                var introduction = new VersionedPage(category.Name)
                {
                    Type = PageType.WikiPage,
                    LatestContent = category.Introduction,
                    UpdatedAt = category.UpdatedAt,
                };
                model.Article = await pageRenderer.RenderPage(introduction, model.PublicBase, [], true, database,
                    Stopwatch.StartNew(), renderHeadingAnchors: true);
            }

            model.CanonicalUrl = model.PublicBase + path;
        }

        if (!isPrivate)
            CachePublic(TimeSpan.FromMinutes(5));

        return View("Pages/_WikiDirectory", model);
    }

    /// <summary>
    ///   Shows the latest edits made while pages had the requested audience. The private list contains the edits
    ///   made to developer-only pages, even if the page has since been published.
    /// </summary>
    private async Task<IActionResult> ShowRecentEdits(bool isPrivate)
    {
        var visibility = Visibility(isPrivate);
        PageVisibility[] pageVisibilities = isPrivate ?
            [PageVisibility.VisibleToDevelopers, PageVisibility.Public] :
            [PageVisibility.Public];

        await using var transaction = database.Database.IsRelational() ?
            await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead) :
            null;

        var current = await WikiQueries.Articles(database, visibility).OrderByDescending(p => p.UpdatedAt)
            .Take(RecentEditsCount)
            .Select(p => new WikiRecentEdit(p.Title, p.Permalink!,
                (database.PageVersions.Where(v => v.PageId == p.Id).Max(v => (int?)v.Version) ?? 0) + 1, true,
                p.UpdatedAt, p.LastEditor == null ? null : p.LastEditor.UserName, p.LastEditComment, isPrivate))
            .ToListAsync();

        var previous = await database.PageVersions.AsNoTracking().Where(v => !v.Deleted &&
                v.WikiVisibility == visibility && v.Page.Type == PageType.WikiPage && !v.Page.Deleted &&

                // Translates to "= ANY (@pageVisibilities)" in PostgreSQL
                // ReSharper disable once EntityFramework.UnsupportedServerSideFunctionCall
                v.Page.Permalink != null && pageVisibilities.Contains(v.Page.Visibility))
            .OrderByDescending(v => v.CreatedAt).Take(RecentEditsCount)
            .Select(v => new WikiRecentEdit(v.Page.Title, v.Page.Permalink!, v.Version, false, v.CreatedAt,
                v.EditedBy == null ? null : v.EditedBy.UserName, v.EditComment,
                v.Page.Visibility == PageVisibility.VisibleToDevelopers))
            .ToListAsync();

        if (transaction != null)
            await transaction.CommitAsync();

        var model = await MakeViewModel(isPrivate ? "Recent developer edits" : "Recent Edits", "recent", isPrivate);
        model.RecentEdits = current.Concat(previous).OrderByDescending(e => e.At).ThenByDescending(e => e.Version)
            .Take(RecentEditsCount).ToList();

        if (!isPrivate)
        {
            model.CanonicalUrl = model.PublicBase + "recent";
            CachePublic(TimeSpan.FromMinutes(5));
        }

        return View("Pages/_WikiRecentEdits", model);
    }

    /// <summary>
    ///   Redirects to a random article with the given visibility. The main page is skipped as it is linked
    ///   separately. The redirect is never cached so that each click goes to a new page.
    /// </summary>
    private async Task<IActionResult> RedirectToRandomArticle(bool isPrivate)
    {
        NoStore();
        var basePath = isPrivate ? content.PrivateBase : content.PublicBase;

        var articles = WikiQueries.Articles(database, Visibility(isPrivate)).Where(p =>
            p.Permalink != AppInfo.IndexPermalinkName && p.Permalink != AppInfo.WikiMainPagePermalink);

        var count = await articles.CountAsync();
        if (count < 1)
            return Redirect(basePath);

        // Picked by an offset as that works the same with all database providers. If pages were deleted between the
        // queries, this falls back to the main page.
        var slug = await articles.OrderBy(p => p.Id).Skip(Random.Shared.Next(count)).Select(p => p.Permalink)
            .FirstOrDefaultAsync();

        return Redirect(slug != null ? basePath + WikiRoutes.Article(slug) : basePath);
    }

    /// <summary>
    ///   Shows the wiki "not found" page. Public misses are cached briefly so that the CDN absorbs repeated requests
    ///   for missing pages. Only pass <paramref name="cacheable"/> as true for URLs that the purge jobs clear when a
    ///   page appears there.
    /// </summary>
    private async Task<IActionResult> MissingPage(bool isPrivate, bool cacheable = true)
    {
        if (cacheable && !isPrivate)
        {
            CachePublic(TimeSpan.FromMinutes(5));
        }
        else
        {
            NoStore();
        }

        Response.StatusCode = StatusCodes.Status404NotFound;
        var model = await MakeViewModel("Page not found", string.Empty, isPrivate);
        return View("Pages/_WikiPage", model);
    }

    private async Task<WikiViewModel> MakeViewModel(string title, string activePath, bool isPrivate = false,
        bool preview = false)
    {
        var parts = await LiveController.GetSiteLayoutParts(database, PageType.WikiPage);
        var (sidebar, _, _) = pageRenderer.ProcessLayoutParts(parts, activePath);
        return new WikiViewModel
        {
            Title = title,
            PublicBase = content.PublicBase,
            PrivateBase = content.PrivateBase,
            ReadingBase = isPrivate ? content.PrivateBase : content.PublicBase,
            EditorBase = content.EditorBase,
            AssetBase = content.AssetBase,
            Private = isPrivate,
            Preview = preview,
            Sidebar = sidebar,
        };
    }

    private IActionResult? RedirectToCDN(string path, bool preserveQuery = false)
    {
        if (content.CDNBase == null || !string.IsNullOrWhiteSpace(Request.Headers["X-Pull"].ToString()))
            return null;

        return RedirectPermanent(content.PublicBase + path + (preserveQuery ? Request.QueryString.Value : null));
    }

    private bool IsPrivateRequest()
    {
        return Request.Path.StartsWithSegments("/private/wiki");
    }

    private IActionResult? CheckSearchAccess(bool isPrivate)
    {
        NoStore();
        if (!isPrivate)
            return null;

        return HttpContext.HasAuthenticatedUserWithAccessLevelExtended(GroupType.Developer,
                AuthenticationScopeRestriction.None) switch
            {
                HttpContextAuthorizationExtensions.AuthenticationResult.Success => null,
                HttpContextAuthorizationExtensions.AuthenticationResult.NoUser => Unauthorized(),
                _ => Forbid(),
            };
    }

    private void CachePublic(TimeSpan time)
    {
#if DEBUG
        _ = time;
        NoStore();
#else
        // Only cache URL variants that the wiki's purge jobs can address.
        if (Request.QueryString.HasValue || Request.Path.Value?.EndsWith("//", StringComparison.Ordinal) == true)
        {
            NoStore();
            return;
        }

        // Fully qualified as the using would be unused in debug builds (and so removed by code cleanup)
        Response.Headers.CacheControl = new Microsoft.Net.Http.Headers.CacheControlHeaderValue
        {
            Public = true,
            MaxAge = TimeSpan.Zero,
            SharedMaxAge = time,
            MustRevalidate = true,
        }.ToString();
#endif
    }

    private void NoStore()
    {
        Response.Headers.CacheControl = "private, no-store";
    }
}
