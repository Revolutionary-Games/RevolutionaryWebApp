namespace RevolutionaryWebApp.Server.Controllers;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Models;
using Models.Pages;
using Services.Suggestions;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Utilities;

/// <summary>
///   JSON API for the full (Blazor) suggestion and comment editor. Most of the suggestion site works through the
///   server rendered pages (<see cref="Pages.SuggestionsController"/>). This shares all logic with those through
///   <see cref="SuggestionService"/>.
/// </summary>
[APIKeyScope(APIKeyScope.Suggestions)]
[ApiController]
[Route("api/v1/Suggestions")]
public class SuggestionsApiController : Controller
{
    private const int MaxSimilar = 8;

    private readonly NotificationsEnabledDb database;
    private readonly SuggestionService suggestionService;
    private readonly IConfiguration configuration;

    public SuggestionsApiController(NotificationsEnabledDb database, SuggestionService suggestionService,
        IConfiguration configuration)
    {
        this.database = database;
        this.suggestionService = suggestionService;
        this.configuration = configuration;
    }

    private string SuggestionsBase => configuration.GetSuggestionsBaseUrl().ToString();

    [HttpGet("editorInfo")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<SuggestionEditorInfo> GetEditorInfo(CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();
        var settings = await suggestionService.GetSettings(cancellationToken);

        var tags = await SuggestionQueries.GetTags(database, user, cancellationToken);
        var manager = SuggestionService.CanManage(user);

        return new SuggestionEditorInfo
        {
            SuggestionsBaseUrl = SuggestionsBase,
            Tags = tags.Where(t => manager || t.UserSelectable).Select(t => t.GetDTO()).ToList(),
            DescriptionHint = string.IsNullOrWhiteSpace(settings.NewSuggestionHint) ?
                null :
                settings.NewSuggestionHint,
            ImageFolderId = MediaFolder.UserUploadsId,
            CanParticipate = SuggestionService.CanParticipate(user),
        };
    }

    [HttpGet("{id:long}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<ActionResult<SuggestionTextDTO>> GetForEditing(long id, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();

        var suggestion = await SuggestionQueries.Visible(database, user).Include(s => s.Tags)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion == null)
            return NotFound("Suggestion not found");

        var manager = SuggestionService.CanManage(user);
        if (suggestion.AuthorId != user.Id && !manager)
            return Forbid();

        return new SuggestionTextDTO
        {
            Id = suggestion.Id,
            Title = suggestion.Title,
            RawMarkdown = suggestion.RawMarkdown,

            // Private tags are only visible to developers
            TagIds = suggestion.Tags.Where(t => manager || !t.IsPrivate).Select(t => t.Id).ToList(),
        };
    }

    [HttpGet("{id:long}/title")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<ActionResult<SimilarSuggestionDTO>> GetBasicInfo(long id, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();

        var suggestion = await SuggestionQueries.Visible(database, user)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion == null)
            return NotFound("Suggestion not found");

        return ToSimilar(suggestion);
    }

    [HttpPost]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    [EnableRateLimiting(RateLimitCategories.SuggestionPost)]
    public async Task<ActionResult<SuggestionSaveResult>> Create([Required] [FromBody] SuggestionTextDTO request,
        CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();

        var result = await suggestionService.CreateSuggestion(user, request.Title, request.RawMarkdown,
            request.TagIds, cancellationToken);

        return await ToSuggestionResult(result, cancellationToken);
    }

    [HttpPut("{id:long}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<ActionResult<SuggestionSaveResult>> Edit(long id, [Required] [FromBody] SuggestionTextDTO request,
        CancellationToken cancellationToken)
    {
        if (request.Id != id)
            return BadRequest("ID in the request does not match the URL");

        var user = HttpContext.AuthenticatedUserOrThrow();

        var result = await suggestionService.EditSuggestion(user, id, request.Title, request.RawMarkdown,
            cancellationToken);

        return await ToSuggestionResult(result, cancellationToken);
    }

    [HttpGet("similar")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<List<SimilarSuggestionDTO>> FindSimilar([FromQuery] [MaxLength(200)] string? title,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
            return [];

        var user = HttpContext.AuthenticatedUserOrThrow();

        var similar = await SuggestionQueries.FindSimilar(database, title, user, MaxSimilar, cancellationToken);
        return similar.Select(ToSimilar).ToList();
    }

    [HttpGet("comments/{commentId:long}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<ActionResult<SuggestionCommentTextDTO>> GetCommentForEditing(long commentId,
        CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();

        var comment = await database.SuggestionComments.AsNoTracking().Include(c => c.Suggestion)
            .FirstOrDefaultAsync(c => c.Id == commentId && !c.Deleted, cancellationToken);

        if (comment == null || !SuggestionService.CanView(comment.Suggestion, user))
            return NotFound("Comment not found");

        if (comment.AuthorId != user.Id && !SuggestionService.CanManage(user))
            return Forbid();

        return new SuggestionCommentTextDTO
        {
            Id = comment.Id,
            SuggestionId = comment.SuggestionId,
            RawMarkdown = comment.RawMarkdown,
        };
    }

    [HttpPost("{id:long}/comments")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    [EnableRateLimiting(RateLimitCategories.SuggestionPost)]
    public async Task<ActionResult<SuggestionSaveResult>> CreateComment(long id,
        [Required] [FromBody] SuggestionCommentTextDTO request, CancellationToken cancellationToken)
    {
        var user = HttpContext.AuthenticatedUserOrThrow();

        var result = await suggestionService.AddComment(user, id, request.RawMarkdown, cancellationToken);
        return await ToCommentResult(result, id, cancellationToken);
    }

    [HttpPut("comments/{commentId:long}")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.RestrictedUser)]
    public async Task<ActionResult<SuggestionSaveResult>> EditComment(long commentId,
        [Required] [FromBody] SuggestionCommentTextDTO request, CancellationToken cancellationToken)
    {
        if (request.Id != commentId)
            return BadRequest("ID in the request does not match the URL");

        var user = HttpContext.AuthenticatedUserOrThrow();

        var suggestionId = await database.SuggestionComments.AsNoTracking().Where(c => c.Id == commentId)
            .Select(c => (long?)c.SuggestionId).FirstOrDefaultAsync(cancellationToken);
        if (suggestionId == null)
            return NotFound("Comment not found");

        var result = await suggestionService.EditComment(user, commentId, request.RawMarkdown, cancellationToken);
        return await ToCommentResult(result, suggestionId.Value, cancellationToken);
    }

    private SimilarSuggestionDTO ToSimilar(Models.Suggestions.Suggestion suggestion)
    {
        return new SimilarSuggestionDTO
        {
            Id = suggestion.Id,
            Title = suggestion.Title,
            Url = SuggestionsBase + SuggestionRoutes.Suggestion(suggestion.Id, suggestion.Slug),
            Votes = suggestion.TotalVotes,
            Status = suggestion.Status,
        };
    }

    private ActionResult ErrorResult(SuggestionOperationResult result)
    {
        var message = result.Message ?? "Error";

        return result.Status switch
        {
            SuggestionOperationStatus.NotFound => NotFound(message),
            SuggestionOperationStatus.Forbidden => StatusCode(StatusCodes.Status403Forbidden, message),
            SuggestionOperationStatus.LimitReached => StatusCode(StatusCodes.Status429TooManyRequests, message),
            _ => BadRequest(message),
        };
    }

    private async Task<ActionResult<SuggestionSaveResult>> ToSuggestionResult(SuggestionOperationResult result,
        CancellationToken cancellationToken)
    {
        if (!result.Succeeded)
            return ErrorResult(result);

        var id = result.ResourceId!.Value;
        var slug = await database.Suggestions.AsNoTracking().Where(s => s.Id == id).Select(s => s.Slug)
            .SingleAsync(cancellationToken);

        return new SuggestionSaveResult
        {
            Id = id,
            Url = SuggestionsBase + SuggestionRoutes.Suggestion(id, slug),
        };
    }

    private async Task<ActionResult<SuggestionSaveResult>> ToCommentResult(SuggestionOperationResult result,
        long suggestionId, CancellationToken cancellationToken)
    {
        if (!result.Succeeded)
            return ErrorResult(result);

        var slug = await database.Suggestions.AsNoTracking().Where(s => s.Id == suggestionId).Select(s => s.Slug)
            .SingleAsync(cancellationToken);

        return new SuggestionSaveResult
        {
            Id = result.ResourceId!.Value,
            Url = SuggestionsBase + SuggestionRoutes.Comment(suggestionId, slug, result.ResourceId.Value),
        };
    }
}
