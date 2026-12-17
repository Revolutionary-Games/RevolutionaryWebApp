namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Filters;
using Markdig;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Models;
using Models.Suggestions;
using Services;
using Services.FiderImport;
using Services.Suggestions;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Shared.Services;
using SharedBase.Utilities;
using Suggestions;
using Utilities;

/// <summary>
///   Server rendered suggestions site. Works without JavaScript: all actions are plain HTML forms. Pages for
///   visitors that are not logged in are cached in Redis.
/// </summary>
[Route("suggestions")]
public partial class SuggestionsController : Controller
{
    private const string ViewPrefix = "Suggestions/";
    private const int ExcerptLength = 300;
    private const int MaxVotersShown = 12;
    private const int RoadmapColumnLimit = 50;
    private const int SimilarSuggestionsShown = 6;
    private const int MaxPageNumber = 1000;

    private readonly NotificationsEnabledDb database;
    private readonly SuggestionService suggestionService;
    private readonly SuggestionPageCache pageCache;
    private readonly MarkdownService markdownService;
    private readonly IConfiguration configuration;
    private readonly ITokenGenerator tokenGenerator;
    private readonly ITokenVerifier csrfVerifier;
    private readonly SuggestionLoginHandoff loginHandoff;
    private readonly UserReportCreator reportCreator;

    public SuggestionsController(NotificationsEnabledDb database, SuggestionService suggestionService,
        SuggestionPageCache pageCache, MarkdownService markdownService, IConfiguration configuration,
        ITokenGenerator tokenGenerator, ITokenVerifier csrfVerifier, SuggestionLoginHandoff loginHandoff,
        UserReportCreator reportCreator)
    {
        this.database = database;
        this.suggestionService = suggestionService;
        this.pageCache = pageCache;
        this.markdownService = markdownService;
        this.configuration = configuration;
        this.tokenGenerator = tokenGenerator;
        this.csrfVerifier = csrfVerifier;
        this.loginHandoff = loginHandoff;
        this.reportCreator = reportCreator;
    }

    private string SuggestionsBase => configuration.GetSuggestionsBaseUrl().ToString();

    [HttpGet("")]
    public async Task<IActionResult> List([FromQuery] string? view, [FromQuery] string? status,
        [FromQuery] string? tags, [FromQuery] string? q, [FromQuery] int page = 1,
        CancellationToken cancellationToken = default)
    {
        var parsedView = SuggestionListViewExtensions.FromSlug(view) ?? SuggestionListView.Trending;
        var statuses = SplitList(status).Select(SuggestionStatusExtensions.FromSlug).Where(s => s != null)
            .Select(s => s!.Value).Distinct().Order().ToList();
        var tagSlugs = SplitList(tags).Where(t => t.Length <= AppInfo.MaxSuggestionTagNameLength).Distinct()
            .Order(StringComparer.Ordinal).Take(10).ToList();
        var search = NormalizeSearch(q);
        var pageIndex = Math.Clamp(page, 1, MaxPageNumber) - 1;

        var user = HttpContext.AuthenticatedUser();

        // My votes require login, so it's never cached
        var variant = string.Join('|', parsedView.GetSlug(), string.Join(',', statuses), string.Join(',', tagSlugs),
            search ?? string.Empty, pageIndex.ToString(CultureInfo.InvariantCulture));

        return await ServePage(SuggestionPageKind.List, variant, user, async () =>
        {
            var result = await SuggestionQueries.List(database, new SuggestionListQuery
            {
                View = parsedView,
                Statuses = statuses,
                TagSlugs = tagSlugs,
                Search = search,
                Page = pageIndex,
            }, user, cancellationToken);

            var voted = await GetViewerVotes(user, result.Items.Select(s => s.Id), cancellationToken);
            var allTags = await GetAllTags(cancellationToken);

            var model = new SuggestionListModel
            {
                Items = result.Items.Select(s => ToListItem(s, voted)).ToList(),
                View = parsedView,
                Statuses = statuses,
                TagSlugs = tagSlugs,
                AllTags = allTags,
                StatusCounts = await SuggestionQueries.CountPerStatus(database, user, cancellationToken),
                Page = result.Page,
                PageCount = result.PageCount,
                TotalCount = result.TotalCount,
                SearchTerm = search,
                Section = SuggestionsSection.All,
                NoIndex = search != null || pageIndex > 0 || statuses.Count > 0 || tagSlugs.Count > 0,
            };

            await PrepareLayout(model, user, "Suggestions", cancellationToken);
            model.CanonicalUrl = model.NoIndex ? null : SuggestionsBase;
            return model;
        }, "_SuggestionList");
    }

    [HttpGet("{id:long}/{slug?}")]
    public async Task<IActionResult> Suggestion(long id, string? slug, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUser();

        // The slug is part of the variant so a cached page is only returned for the canonical URL
        return await ServePage(SuggestionPageKind.Suggestion,
            id.ToString(CultureInfo.InvariantCulture) + "/" + slug, user,
            async () => await BuildSuggestionPage(id, user, cancellationToken), "_SuggestionPage", model =>
            {
                // Redirect to the canonical URL when the slug doesn't match
                var page = (SuggestionPageModel)model;
                if (page.Slug != slug)
                    return RedirectPermanent(page.PageUrl);

                return null;
            });
    }

    [HttpGet("roadmap")]
    public async Task<IActionResult> Roadmap(CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUser();

        return await ServePage(SuggestionPageKind.Roadmap, "roadmap", user, async () =>
        {
            var settings = await suggestionService.GetSettings(cancellationToken);
            var columns = new List<(SuggestionStatus Status, IReadOnlyList<SuggestionListItemView> Items,
                int TotalCount)>();

            foreach (var status in new[]
                     {
                         SuggestionStatus.Planned, SuggestionStatus.Started, SuggestionStatus.Completed,
                     })
            {
                var result = await SuggestionQueries.List(database, new SuggestionListQuery
                {
                    View = status == SuggestionStatus.Completed ?
                        SuggestionListView.Recent :
                        SuggestionListView.MostWanted,
                    Statuses = [status],
                    PageSize = RoadmapColumnLimit,
                }, user, cancellationToken);

                var voted = await GetViewerVotes(user, result.Items.Select(s => s.Id), cancellationToken);
                columns.Add((status, result.Items.Select(s => ToListItem(s, voted)).ToList(), result.TotalCount));
            }

            var model = new RoadmapModel
            {
                IntroHtml = RenderMarkdown(settings.RoadmapIntroMarkdown),
                Columns = columns,
                Section = SuggestionsSection.Roadmap,
            };

            await PrepareLayout(model, user, "Roadmap", cancellationToken);
            model.CanonicalUrl = SuggestionsBase + "roadmap";
            return model;
        }, "_Roadmap");
    }

    [HttpGet("new")]
    public async Task<IActionResult> New([FromQuery] string? title, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUser();
        if (user == null)
            return Redirect(CreateSignInUrl(SuggestionsBase + "new"));

        var model = await BuildNewSuggestionPage(user, cancellationToken);
        model.SuggestionTitleValue = title?.Trim().Truncate(AppInfo.MaxSuggestionTitleLength) ?? string.Empty;

        if (model.SuggestionTitleValue.Length > 0)
            model.Similar = await FindSimilar(model.SuggestionTitleValue, user, cancellationToken);

        return await RenderPage(model, "_SuggestionNew");
    }

    [HttpPost("new")]
    [EnableRateLimiting(RateLimitCategories.SuggestionPost)]
    public async Task<IActionResult> CreateSuggestion([FromForm] string? csrf, [FromForm] string? title,
        [FromForm] string? description, [FromForm] List<long>? tags, [FromForm] string? action,
        CancellationToken cancellationToken)
    {
        var (user, error) = await CheckFormUser(csrf);
        if (user == null)
            return error!;

        var model = await BuildNewSuggestionPage(user, cancellationToken);
        model.SuggestionTitleValue = title?.Trim() ?? string.Empty;
        model.DescriptionValue = description ?? string.Empty;
        model.SelectedTagIds = tags ?? [];

        // The first submit shows similar suggestions (to avoid duplicates), unless there are none
        if (action != "submit")
        {
            model.Similar = await FindSimilar(model.SuggestionTitleValue, user, cancellationToken);
            model.Previewed = true;

            if (model.Similar.Count > 0)
                return await RenderPage(model, "_SuggestionNew");
        }

        var result = await suggestionService.CreateSuggestion(user, model.SuggestionTitleValue,
            model.DescriptionValue, model.SelectedTagIds, cancellationToken);

        if (!result.Succeeded)
        {
            model.StatusMessage = result.Message;
            model.StatusIsError = true;
            model.Previewed = true;
            return await RenderPage(model, "_SuggestionNew", StatusCodeFor(result));
        }

        var created = await database.Suggestions.AsNoTracking().Where(s => s.Id == result.ResourceId)
            .Select(s => s.Slug).SingleAsync(cancellationToken);

        return SeeOther(SuggestionsBase + SuggestionRoutes.Suggestion(result.ResourceId!.Value, created));
    }

    [HttpPost("{id:long}/vote")]
    public Task<IActionResult> Vote(long id, [FromForm] string? csrf, [FromForm] string? returnTo,
        CancellationToken cancellationToken)
    {
        return HandleSuggestionAction(id, csrf, null,
            user => suggestionService.ToggleVote(user, id, cancellationToken), cancellationToken,
            returnTo: returnTo);
    }

    [HttpPost("{id:long}/subscribe")]
    public Task<IActionResult> Subscribe(long id, [FromForm] string? csrf, CancellationToken cancellationToken)
    {
        return HandleSuggestionAction(id, csrf, null,
            user => suggestionService.ToggleSubscription(user, id, cancellationToken), cancellationToken);
    }

    [HttpPost("{id:long}/comments")]
    [EnableRateLimiting(RateLimitCategories.SuggestionPost)]
    public Task<IActionResult> AddComment(long id, [FromForm] string? csrf, [FromForm] string? text,
        CancellationToken cancellationToken)
    {
        return HandleSuggestionAction(id, csrf, text,
            user => suggestionService.AddComment(user, id, text ?? string.Empty, cancellationToken),
            cancellationToken);
    }

    [HttpPost("{id:long}/edit")]
    public Task<IActionResult> EditSuggestion(long id, [FromForm] string? csrf, [FromForm] string? title,
        [FromForm] string? description, CancellationToken cancellationToken)
    {
        return HandleSuggestionAction(id, csrf, null,
            user => suggestionService.EditSuggestion(user, id, title ?? string.Empty, description ?? string.Empty,
                cancellationToken), cancellationToken);
    }

    [HttpPost("{id:long}/delete")]
    public async Task<IActionResult> DeleteSuggestion(long id, [FromForm] string? csrf,
        CancellationToken cancellationToken)
    {
        var (user, error) = await CheckFormUser(csrf);
        if (user == null)
            return error!;

        var result = await suggestionService.DeleteSuggestion(user, id, cancellationToken);

        if (!result.Succeeded)
            return await RenderSuggestionWithMessage(id, user, result, null, cancellationToken);

        return SeeOther(SuggestionsBase);
    }

    [HttpPost("{id:long}/manage")]
    public Task<IActionResult> Manage(long id, [FromForm] string? csrf, [FromForm] string? status,
        [FromForm] string? response, [FromForm] long? duplicateOf, [FromForm] List<long>? tags,
        CancellationToken cancellationToken)
    {
        return HandleSuggestionAction(id, csrf, null, user =>
        {
            var parsedStatus = SuggestionStatusExtensions.FromSlug(status);
            if (parsedStatus == null)
                return Task.FromResult(SuggestionOperationResult.Invalid("Unknown status"));

            return suggestionService.Manage(user, id, new SuggestionManageRequest
            {
                Status = parsedStatus.Value,
                ResponseMarkdown = response,
                DuplicateOfId = duplicateOf,
                TagIds = tags ?? [],
            }, cancellationToken);
        }, cancellationToken);
    }

    [HttpPost("comments/{commentId:long}/edit")]
    public async Task<IActionResult> EditComment(long commentId, [FromForm] string? csrf, [FromForm] string? text,
        CancellationToken cancellationToken)
    {
        var suggestionId = await GetCommentSuggestion(commentId, cancellationToken);
        if (suggestionId == null)
            return await RenderMessage(null, "Not found", "That comment doesn't exist", 404, cancellationToken);

        return await HandleSuggestionAction(suggestionId.Value, csrf, null,
            user => suggestionService.EditComment(user, commentId, text ?? string.Empty, cancellationToken),
            cancellationToken);
    }

    [HttpPost("comments/{commentId:long}/delete")]
    public async Task<IActionResult> DeleteComment(long commentId, [FromForm] string? csrf,
        CancellationToken cancellationToken)
    {
        var suggestionId = await GetCommentSuggestion(commentId, cancellationToken);
        if (suggestionId == null)
            return await RenderMessage(null, "Not found", "That comment doesn't exist", 404, cancellationToken);

        return await HandleSuggestionAction(suggestionId.Value, csrf, null,
            user => suggestionService.DeleteComment(user, commentId, cancellationToken), cancellationToken,
            "comments");
    }

    [HttpPost("comments/{commentId:long}/react")]
    public async Task<IActionResult> React(long commentId, [FromForm] string? csrf, [FromForm] string? reaction,
        CancellationToken cancellationToken)
    {
        var suggestionId = await GetCommentSuggestion(commentId, cancellationToken);
        if (suggestionId == null)
            return await RenderMessage(null, "Not found", "That comment doesn't exist", 404, cancellationToken);

        return await HandleSuggestionAction(suggestionId.Value, csrf, null, user =>
        {
            if (!Enum.TryParse<CommentReaction>(reaction, true, out var parsed) || !Enum.IsDefined(parsed))
                return Task.FromResult(SuggestionOperationResult.Invalid("Unknown reaction"));

            return suggestionService.ToggleReaction(user, commentId, parsed, cancellationToken);
        }, cancellationToken, "comment-" + commentId.ToString(CultureInfo.InvariantCulture));
    }

    [HttpPost("report")]
    public async Task<IActionResult> Report([FromForm] string? csrf, [FromForm] string? target,
        [FromForm] long targetId, [FromForm] long suggestionId, [FromForm] string? reason,
        [FromForm] string? details, CancellationToken cancellationToken)
    {
        var (user, error) = await CheckFormUser(csrf);
        if (user == null)
            return error!;

        var parsedTarget = target == "comment" ? UserReportTarget.SuggestionComment : UserReportTarget.Suggestion;
        if (!Enum.TryParse<UserReportReason>(reason, true, out var parsedReason) || !Enum.IsDefined(parsedReason))
            parsedReason = UserReportReason.Other;

        var result = await reportCreator.Create(user, new CreateUserReportRequest
        {
            Target = parsedTarget,
            TargetId = targetId,
            Reason = parsedReason,
            Details = (details ?? string.Empty).Truncate(4000),
        });

        var model = await BuildSuggestionPage(suggestionId, user, cancellationToken);
        if (model == null)
        {
            return await RenderMessage(user, "Suggestion not found",
                "This suggestion doesn't exist or it has been removed.", StatusCodes.Status404NotFound,
                cancellationToken);
        }

        model.StatusMessage = result.Report != null ?
            "Thank you, your report has been sent to the moderators." :
            result.Error ?? "Reporting failed";
        model.StatusIsError = result.Report == null;
        return await RenderPage(model, "_SuggestionPage", result.Report != null ? StatusCodes.Status200OK :
            result.StatusCode);
    }

    /// <summary>
    ///   Starts login on the separate suggestions domain (see <see cref="SuggestionLoginHandoff"/>)
    /// </summary>
    [HttpGet("auth/login")]
    public async Task<IActionResult> StartLogin([FromQuery(Name = "return")] string? returnTo)
    {
        returnTo = SanitizeReturnUrl(returnTo);
        var mainBase = configuration.GetBaseUrl();

        if (configuration.GetSuggestionsDomain() == null)
            return Redirect(new Uri(mainBase, "login") + "?ReturnUrl=" + Uri.EscapeDataString(returnTo));

        if (!loginHandoff.Available)
        {
            return await RenderMessage(null, "Login not available",
                "Logging in is not currently possible on this site (server configuration problem).",
                StatusCodes.Status503ServiceUnavailable, HttpContext.RequestAborted);
        }

        var nonce = SuggestionLoginHandoff.GenerateRandomValue();
        Response.Cookies.Append(SuggestionLoginHandoff.NonceCookieName, nonce, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = UseSecureCookies(),
            MaxAge = SuggestionLoginHandoff.NonceLifetime,
            IsEssential = true,
        });

        return Redirect(new Uri(mainBase, "suggestions-auth/handoff") + "?nonce=" + nonce + "&return=" +
            Uri.EscapeDataString(returnTo));
    }

    /// <summary>
    ///   Receives the login handoff from the main site and sets the login cookie for the suggestions domain
    /// </summary>
    [HttpGet("auth/callback")]
    public async Task<IActionResult> LoginCallback([FromQuery] string? token,
        [FromQuery(Name = "return")] string? returnTo)
    {
        returnTo = SanitizeReturnUrl(returnTo);
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.CacheControl = "private, no-store";

        var nonce = Request.Cookies[SuggestionLoginHandoff.NonceCookieName];
        Response.Cookies.Delete(SuggestionLoginHandoff.NonceCookieName);

        var cookieValue = await loginHandoff.ConsumeToken(token, nonce);
        var parts = cookieValue?.Split(':', 2);

        Session? session = null;
        if (parts is { Length: 2 } && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var userId))
        {
            session = await UserFromCookiesHelper.GetSession(parts[0], userId, database);
        }

        if (session?.User == null)
        {
            return await RenderMessage(null, "Login failed",
                "The login link has expired or is not valid. Please try to sign in again.",
                StatusCodes.Status400BadRequest, HttpContext.RequestAborted);
        }

        LoginController.SetSessionCookie(session, Response, UseSecureCookies());
        return Redirect(returnTo);
    }

    [HttpPost("auth/logout")]
    public async Task<IActionResult> Logout([FromForm] string? csrf)
    {
        var (user, error) = await CheckFormUser(csrf);
        if (user == null)
            return error!;

        var session = await Request.Cookies.GetSession(database);
        if (session != null)
        {
            database.Sessions.Remove(session);
            await database.SaveChangesAsync();
        }

        Response.Cookies.Delete(AppInfo.SessionCookieName);
        return SeeOther(SuggestionsBase);
    }

    [HttpGet("robots.txt")]
    public IActionResult Robots()
    {
        return Content("User-agent: *\nDisallow: /*?q=\nDisallow: /new\n", "text/plain");
    }

    private static IEnumerable<string> SplitList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(20);
    }

    private static string? NormalizeSearch(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return null;

        var trimmed = WhiteSpace().Replace(search.Trim(), " ");
        return trimmed.Length > SuggestionQueries.MaxSearchLength ?
            trimmed[..SuggestionQueries.MaxSearchLength] :
            trimmed;
    }

    private static int StatusCodeFor(SuggestionOperationResult result)
    {
        return result.Status switch
        {
            SuggestionOperationStatus.Success => StatusCodes.Status200OK,
            SuggestionOperationStatus.NotFound => StatusCodes.Status404NotFound,
            SuggestionOperationStatus.Forbidden => StatusCodes.Status403Forbidden,
            SuggestionOperationStatus.Invalid => StatusCodes.Status400BadRequest,
            SuggestionOperationStatus.LimitReached => StatusCodes.Status429TooManyRequests,
            _ => StatusCodes.Status500InternalServerError,
        };
    }

    /// <summary>
    ///   Creates a short plain text excerpt of a suggestion for the list views
    /// </summary>
    private static string CreateExcerpt(Suggestion suggestion)
    {
        var text = suggestion.RawMarkdown;

        // Imported suggestions start with a notice, which is not useful in the excerpt
        if (suggestion.ImportedAuthorName != null)
        {
            var notice = FiderImportText.ImportedAuthorNotice(suggestion.ImportedAuthorName);
            if (text.StartsWith(notice, StringComparison.Ordinal))
                text = text[notice.Length..];
        }

        // Media links would show up as weird text
        text = MediaImage().Replace(text, string.Empty);

        var plain = WhiteSpace().Replace(Markdown.ToPlainText(text), " ").Trim();
        return plain.Length > ExcerptLength ? plain[..ExcerptLength].TrimEnd() + "…" : plain;
    }

    private static SuggestionListItemView ToListItem(Suggestion suggestion, HashSet<long> voted)
    {
        return new SuggestionListItemView(suggestion.Id, suggestion.Slug, suggestion.Title, CreateExcerpt(suggestion),
            suggestion.TotalVotes, suggestion.CommentCount, suggestion.Status,
            suggestion.Tags.OrderBy(t => t.SortOrder).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Select(SuggestionTagView.From).ToList(),
            voted.Contains(suggestion.Id), SuggestionService.CanVoteOn(suggestion.Status));
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"!\[[^\]]*\]\(media:[^)]*\)")]
    private static partial Regex MediaImage();

    private string RenderMarkdown(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return string.Empty;

        var html = markdownService.MarkdownToHtmlLimited(markdown);

        // User mentions are rendered as site relative profile links, which don't exist on the suggestions domain
        if (configuration.GetSuggestionsDomain() != null)
        {
            html = html.Replace("href=\"/profiles/", "href=\"" + configuration.GetBaseUrl() + "profiles/",
                StringComparison.Ordinal);
        }

        return html;
    }

    private string CreateSignInUrl(string returnTo)
    {
        // On a separate domain the login needs to go through the handoff to get a cookie for this domain
        if (configuration.GetSuggestionsDomain() != null)
            return SuggestionsBase + "auth/login?return=" + Uri.EscapeDataString(returnTo);

        var mainBase = configuration.GetBaseUrl();
        return new Uri(mainBase, "login") + "?ReturnUrl=" + Uri.EscapeDataString(returnTo);
    }

    /// <summary>
    ///   Only allows returning to suggestion pages after login
    /// </summary>
    private string SanitizeReturnUrl(string? returnTo)
    {
        if (string.IsNullOrEmpty(returnTo) || !returnTo.StartsWith(SuggestionsBase, StringComparison.Ordinal) ||
            returnTo.Contains('\\'))
        {
            return SuggestionsBase;
        }

        return returnTo;
    }

    private bool UseSecureCookies()
    {
        return Convert.ToBoolean(configuration["Login:SecureCookies"], CultureInfo.InvariantCulture);
    }

    private string CurrentUrl()
    {
        var path = Request.Path.Value ?? string.Empty;
        var relative = path.StartsWith("/suggestions", StringComparison.OrdinalIgnoreCase) ?
            path["/suggestions".Length..].TrimStart('/') :
            path.TrimStart('/');

        return SuggestionsBase + relative + Request.QueryString;
    }

    private async Task PrepareLayout(SuggestionsLayoutModel model, User? user, string title,
        CancellationToken cancellationToken)
    {
        var settings = await suggestionService.GetSettings(cancellationToken);

        model.Title = title;
        model.SuggestionsBase = SuggestionsBase;
        model.MainSiteBase = configuration.GetBaseUrl().ToString();

        // Without a CDN the assets are on the main site, which is a different host when using a separate domain
        var assetBase = configuration.GetCDNPrefixWWW();
        if (string.IsNullOrEmpty(assetBase) && configuration.GetSuggestionsDomain() != null)
            assetBase = configuration.GetBaseUrl().ToString().TrimEnd('/');

        model.AssetBase = assetBase;
        model.SidebarHtml = RenderMarkdown(settings.SidebarMarkdown);
        model.SignInUrl = CreateSignInUrl(CurrentUrl());
        model.RenderedAt = DateTime.UtcNow;

        if (user != null)
        {
            model.Viewer = new SuggestionViewer
            {
                Avatar = UserAvatars.For(user),
                CanParticipate = SuggestionService.CanParticipate(user),
                CanManage = SuggestionService.CanManage(user),
                Csrf = tokenGenerator.GenerateCSRFToken(user),
            };
        }
    }

    /// <summary>
    ///   Serves a page from the cache for visitors that are not logged in, otherwise renders it (and caches it if
    ///   the visitor is not logged in)
    /// </summary>
    private async Task<IActionResult> ServePage(SuggestionPageKind kind, string variant, User? user,
        Func<Task<SuggestionsLayoutModel?>> build, string viewName,
        Func<SuggestionsLayoutModel, IActionResult?>? check = null)
    {
        if (user == null)
        {
            var cached = await pageCache.Get(kind, variant);
            if (cached != null)
                return HtmlResult(cached, StatusCodes.Status200OK, false);
        }

        var model = await build();
        if (model == null)
        {
            return await RenderMessage(user, "Suggestion not found",
                "This suggestion doesn't exist or it has been removed.", StatusCodes.Status404NotFound,
                HttpContext.RequestAborted);
        }

        var alternative = check?.Invoke(model);
        if (alternative != null)
            return alternative;

        var html = await this.RenderViewToString(ViewPrefix + viewName, model);

        if (user == null)
            await pageCache.Set(kind, variant, html);

        return HtmlResult(html, StatusCodes.Status200OK, user != null);
    }

    private async Task<IActionResult> RenderPage(SuggestionsLayoutModel model, string viewName,
        int statusCode = StatusCodes.Status200OK)
    {
        var html = await this.RenderViewToString(ViewPrefix + viewName, model);
        return HtmlResult(html, statusCode, model.Viewer != null);
    }

    private ContentResult HtmlResult(string html, int statusCode, bool personalized)
    {
        // Pages for logged-in users contain CSRF tokens, so they must never be cached by anything
        Response.Headers.CacheControl = personalized ? "private, no-store" : "no-cache";
        Response.Headers.Vary = "Cookie";

        return new ContentResult
        {
            Content = html,
            ContentType = "text/html; charset=utf-8",
            StatusCode = statusCode,
        };
    }

    private async Task<IActionResult> RenderMessage(User? user, string heading, string message, int statusCode,
        CancellationToken cancellationToken)
    {
        var model = new SuggestionMessageModel
        {
            Heading = heading,
            Message = message,
            NoIndex = true,
        };

        await PrepareLayout(model, user ?? HttpContext.AuthenticatedUser(), heading, cancellationToken);
        return await RenderPage(model, "_SuggestionMessage", statusCode);
    }

    private IActionResult SeeOther(string url)
    {
        Response.Headers.Location = url;
        return StatusCode(StatusCodes.Status303SeeOther);
    }

    private bool WantsJson()
    {
        return Request.Headers.Accept.Any(a => a != null && a.Contains("application/json",
            StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///   Checks the user and CSRF token of a form post
    /// </summary>
    private async Task<(User? User, IActionResult? Error)> CheckFormUser(string? csrf)
    {
        var user = HttpContext.AuthenticatedUser();

        if (user == null)
        {
            if (WantsJson())
                return (null, Unauthorized(new { message = "You need to sign in first" }));

            return (null, Redirect(CreateSignInUrl(SuggestionsBase)));
        }

        if (string.IsNullOrEmpty(csrf) || !csrfVerifier.IsValidCSRFToken(csrf, user))
        {
            const string message = "Your session token has expired, please reload the page and try again.";

            if (WantsJson())
                return (null, BadRequest(new { message }));

            return (null, await RenderMessage(user, "Please try again", message, StatusCodes.Status400BadRequest,
                HttpContext.RequestAborted));
        }

        return (user, null);
    }

    /// <summary>
    ///   Common handling for form posts that act on a suggestion. On success redirects back to the suggestion
    ///   (or returns JSON for JavaScript enhanced forms). On failure shows the suggestion page with an error.
    /// </summary>
    private async Task<IActionResult> HandleSuggestionAction(long suggestionId, string? csrf, string? commentDraft,
        Func<User, Task<SuggestionOperationResult>> action, CancellationToken cancellationToken,
        string? anchor = null, string? returnTo = null)
    {
        var (user, error) = await CheckFormUser(csrf);
        if (user == null)
            return error!;

        var result = await action(user);

        if (WantsJson())
        {
            return StatusCode(StatusCodeFor(result), new
            {
                ok = result.Succeeded,
                message = result.Message,
                toggledOn = result.ToggledOn,
                count = result.Count,
                id = result.ResourceId,
            });
        }

        if (!result.Succeeded)
            return await RenderSuggestionWithMessage(suggestionId, user, result, commentDraft, cancellationToken);

        // Only allow returning to pages of the suggestions site
        if (returnTo != null && returnTo.StartsWith(SuggestionsBase, StringComparison.Ordinal))
            return SeeOther(returnTo);

        var slug = await database.Suggestions.AsNoTracking().Where(s => s.Id == suggestionId).Select(s => s.Slug)
            .FirstOrDefaultAsync(cancellationToken) ?? SuggestionRoutes.FallbackSlug;

        // New comments are jumped to
        if (commentDraft != null && result.ResourceId != null)
            anchor = "comment-" + result.ResourceId.Value.ToString(CultureInfo.InvariantCulture);

        var url = SuggestionsBase + SuggestionRoutes.Suggestion(suggestionId, slug);
        return SeeOther(anchor != null ? url + "#" + anchor : url);
    }

    private async Task<IActionResult> RenderSuggestionWithMessage(long suggestionId, User user,
        SuggestionOperationResult result, string? commentDraft, CancellationToken cancellationToken)
    {
        var model = await BuildSuggestionPage(suggestionId, user, cancellationToken);
        if (model == null)
        {
            return await RenderMessage(user, "Suggestion not found",
                result.Message ?? "This suggestion doesn't exist or it has been removed.",
                StatusCodes.Status404NotFound, cancellationToken);
        }

        model.StatusMessage = result.Message;
        model.StatusIsError = true;
        model.CommentDraft = commentDraft;
        return await RenderPage(model, "_SuggestionPage", StatusCodeFor(result));
    }

    private async Task<long?> GetCommentSuggestion(long commentId, CancellationToken cancellationToken)
    {
        return await database.SuggestionComments.AsNoTracking().Where(c => c.Id == commentId)
            .Select(c => (long?)c.SuggestionId).FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<HashSet<long>> GetViewerVotes(User? user, IEnumerable<long> suggestionIds,
        CancellationToken cancellationToken)
    {
        if (user == null)
            return [];

        var ids = suggestionIds.ToList();
        var voted = await database.SuggestionVotes.AsNoTracking()
            .Where(v => v.UserId == user.Id && ids.Contains(v.SuggestionId)).Select(v => v.SuggestionId)
            .ToListAsync(cancellationToken);

        return voted.ToHashSet();
    }

    private async Task<List<SuggestionTagView>> GetAllTags(CancellationToken cancellationToken)
    {
        var tags = await database.SuggestionTags.AsNoTracking().OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .ToListAsync(cancellationToken);

        return tags.Select(SuggestionTagView.From).ToList();
    }

    private async Task<List<SuggestionListItemView>> FindSimilar(string title, User user,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
            return [];

        var similar = await SuggestionQueries.FindSimilar(database, title, user, SimilarSuggestionsShown,
            cancellationToken);

        // Tags are not shown for similar suggestions, so they aren't loaded
        return similar.Select(s => ToListItem(s, [])).ToList();
    }

    private async Task<NewSuggestionModel> BuildNewSuggestionPage(User user, CancellationToken cancellationToken)
    {
        var settings = await suggestionService.GetSettings(cancellationToken);
        var allTags = await GetAllTags(cancellationToken);

        var model = new NewSuggestionModel
        {
            SelectableTags = SuggestionService.CanManage(user) ? allTags : allTags.Where(t => t.UserSelectable)
                .ToList(),
            DescriptionHint = string.IsNullOrWhiteSpace(settings.NewSuggestionHint) ?
                null :
                settings.NewSuggestionHint,
            NoIndex = true,
            Section = SuggestionsSection.All,
        };

        await PrepareLayout(model, user, "New suggestion", cancellationToken);
        return model;
    }

    private SuggestionAuthorView? AuthorView(User? user, string? importedName)
    {
        if (user != null)
        {
            return new SuggestionAuthorView(UserAvatars.For(user),
                new Uri(configuration.GetBaseUrl(), "profiles/" + Uri.EscapeDataString(user.UserName)).ToString(),
                false);
        }

        if (importedName != null)
            return new SuggestionAuthorView(UserAvatars.ForImported(importedName), null, true);

        return null;
    }

    private async Task<SuggestionPageModel?> BuildSuggestionPage(long id, User? user,
        CancellationToken cancellationToken)
    {
        var suggestion = await SuggestionQueries.Visible(database, user).Include(s => s.Tags)
            .Include(s => s.Author).Include(s => s.RespondedBy).Include(s => s.DuplicateOf)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion == null)
            return null;

        var manager = SuggestionService.CanManage(user);
        var participant = SuggestionService.CanParticipate(user);

        var commentQuery = database.SuggestionComments.AsNoTracking()
            .Where(c => c.SuggestionId == id && !c.Deleted);
        if (!manager)
            commentQuery = commentQuery.Where(c => !c.Hidden);

        var comments = await commentQuery.Include(c => c.Author).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var commentIds = comments.Select(c => c.Id).ToList();
        var reactionCounts = await database.SuggestionCommentReactions.AsNoTracking()
            .Where(r => commentIds.Contains(r.CommentId))
            .GroupBy(r => new { r.CommentId, r.Reaction })
            .Select(g => new { g.Key.CommentId, g.Key.Reaction, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var viewerReactions = new HashSet<(long, CommentReaction)>();
        bool voted = false;
        bool subscribed = false;

        if (user != null)
        {
            var reactions = await database.SuggestionCommentReactions.AsNoTracking()
                .Where(r => r.UserId == user.Id && commentIds.Contains(r.CommentId))
                .Select(r => new { r.CommentId, r.Reaction }).ToListAsync(cancellationToken);
            foreach (var reaction in reactions)
                viewerReactions.Add((reaction.CommentId, reaction.Reaction));

            voted = await database.SuggestionVotes.AnyAsync(v => v.SuggestionId == id && v.UserId == user.Id,
                cancellationToken);
            subscribed = await database.SuggestionSubscriptions.AnyAsync(s =>
                s.SuggestionId == id && s.UserId == user.Id, cancellationToken);
        }

        var voters = await database.SuggestionVotes.AsNoTracking().Where(v => v.SuggestionId == id)
            .OrderByDescending(v => v.CreatedAt).Take(MaxVotersShown).Include(v => v.User)
            .ToListAsync(cancellationToken);

        var isAuthor = user != null && suggestion.AuthorId == user.Id;

        var model = new SuggestionPageModel
        {
            Id = suggestion.Id,
            Slug = suggestion.Slug,
            SuggestionTitle = suggestion.Title,
            DescriptionHtml = RenderMarkdown(suggestion.RawMarkdown),
            Status = suggestion.Status,
            Tags = suggestion.Tags.OrderBy(t => t.SortOrder).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Select(SuggestionTagView.From).ToList(),
            TotalVotes = suggestion.TotalVotes,
            Author = AuthorView(suggestion.Author, suggestion.ImportedAuthorName),
            CreatedAt = suggestion.CreatedAt,
            EditedAt = suggestion.EditedAt,
            Voted = voted,
            CanVote = SuggestionService.CanVoteOn(suggestion.Status),
            Subscribed = subscribed,
            CanEdit = manager || (isAuthor && participant),
            CanDelete = manager || (isAuthor && participant),
            Hidden = suggestion.Hidden,
            RawMarkdown = manager || (isAuthor && participant) ? suggestion.RawMarkdown : null,
            ResponseHtml = string.IsNullOrWhiteSpace(suggestion.ResponseMarkdown) ?
                null :
                RenderMarkdown(suggestion.ResponseMarkdown),
            ResponseMarkdown = manager ? suggestion.ResponseMarkdown : null,
            Responder = AuthorView(suggestion.RespondedBy, suggestion.ImportedResponderName),
            RespondedAt = suggestion.RespondedAt,
            DuplicateOfId = suggestion.DuplicateOfId,
            DuplicateOfTitle = suggestion.DuplicateOf?.Title,
            DuplicateOfUrl = suggestion.DuplicateOf != null ?
                SuggestionsBase + SuggestionRoutes.Suggestion(suggestion.DuplicateOf.Id, suggestion.DuplicateOf.Slug) :
                null,
            Voters = voters.Select(v => AuthorView(v.User, null)!).ToList(),
            Comments = comments.Select(c =>
            {
                var canEdit = manager || (user != null && c.AuthorId == user.Id && participant);
                return new SuggestionCommentView
                {
                    Id = c.Id,
                    Author = AuthorView(c.Author, c.ImportedAuthorName),
                    CreatedAt = c.CreatedAt,
                    EditedAt = c.EditedAt,
                    Html = RenderMarkdown(c.RawMarkdown),
                    RawMarkdown = canEdit ? c.RawMarkdown : null,
                    CanEdit = canEdit,
                    CanDelete = canEdit,
                    Hidden = c.Hidden,
                    Reactions = reactionCounts.Where(r => r.CommentId == c.Id).OrderBy(r => r.Reaction)
                        .Select(r => new SuggestionReactionView(r.Reaction, r.Count,
                            viewerReactions.Contains((c.Id, r.Reaction)))).ToList(),
                };
            }).ToList(),
            AllTags = manager ? await GetAllTags(cancellationToken) : [],
        };

        await PrepareLayout(model, user, suggestion.Title, cancellationToken);
        model.Description = CreateExcerpt(suggestion);
        model.CanonicalUrl = model.PageUrl;
        model.NoIndex = suggestion.Hidden;
        return model;
    }
}
