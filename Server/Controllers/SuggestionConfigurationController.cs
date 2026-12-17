namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using DevCenterCommunication.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Suggestions;
using Services.Suggestions;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Utilities;

/// <summary>
///   Admin configuration of the suggestions site (sidebar and roadmap texts, and tags)
/// </summary>
[APIKeyScope(APIKeyScope.SiteConfiguration)]
[ApiController]
[Route("api/v1/[controller]")]
[AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
public class SuggestionConfigurationController : Controller
{
    private static readonly string[] TagSortColumns =
    [
        nameof(SuggestionTag.Name), nameof(SuggestionTag.Slug), nameof(SuggestionTag.SortOrder),
    ];

    private readonly ILogger<SuggestionConfigurationController> logger;
    private readonly NotificationsEnabledDb database;
    private readonly SuggestionService suggestionService;
    private readonly SuggestionPageCache pageCache;

    public SuggestionConfigurationController(ILogger<SuggestionConfigurationController> logger,
        NotificationsEnabledDb database, SuggestionService suggestionService, SuggestionPageCache pageCache)
    {
        this.logger = logger;
        this.database = database;
        this.suggestionService = suggestionService;
        this.pageCache = pageCache;
    }

    [HttpGet("settings")]
    public async Task<SuggestionSettingsDTO> GetSettings(CancellationToken cancellationToken)
    {
        return (await suggestionService.GetSettings(cancellationToken)).GetDTO();
    }

    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([Required] [FromBody] SuggestionSettingsDTO request,
        CancellationToken cancellationToken)
    {
        await suggestionService.GetSettings(cancellationToken);

        // Load through this controller's database to be able to save the changes
        var settings = await database.SuggestionSettings.FindAsync([SuggestionSettings.SingletonId],
            cancellationToken) ?? throw new InvalidOperationException("Settings should exist");

        request.SidebarMarkdown = request.SidebarMarkdown.Trim();
        request.RoadmapIntroMarkdown = request.RoadmapIntroMarkdown.Trim();
        request.NewSuggestionHint = request.NewSuggestionHint.Trim();

        var (changes, description, _) = ModelUpdateApplyHelper.ApplyUpdateRequestToModel(settings, request);
        if (!changes)
            return Ok();

        var user = HttpContext.AuthenticatedUserOrThrow();
        settings.BumpUpdatedAt();

        await database.AdminActions.AddAsync(new AdminAction("Suggestion settings edited", description)
        {
            PerformedById = user.Id,
        }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await pageCache.InvalidateAll();

        logger.LogInformation("Suggestion settings edited by {Email}: {Description}", user.Email, description);
        return Ok();
    }

    [HttpGet("tags")]
    public async Task<ActionResult<List<SuggestionTagDTO>>> GetTags([Required] string sortColumn,
        [Required] SortDirection sortDirection, CancellationToken cancellationToken)
    {
        if (!TagSortColumns.Contains(sortColumn))
            return BadRequest("Invalid sort column");

        var ordered = (IOrderedQueryable<SuggestionTag>)database.SuggestionTags.AsNoTracking()
            .OrderBy(sortColumn, sortDirection);

        var tags = await ordered.ThenBy(t => t.Id)
            .Select(t => new { Tag = t, Count = t.Suggestions.Count(s => !s.Deleted) })
            .ToListAsync(cancellationToken);

        return tags.Select(t =>
        {
            var dto = t.Tag.GetDTO();
            dto.UsageCount = t.Count;
            return dto;
        }).ToList();
    }

    [HttpPost("tags")]
    public async Task<ActionResult<SuggestionTagDTO>> CreateTag([Required] [FromBody] SuggestionTagDTO request,
        CancellationToken cancellationToken)
    {
        var error = await NormalizeAndValidateTag(request, null, cancellationToken);
        if (error != null)
            return BadRequest(error);

        var user = HttpContext.AuthenticatedUserOrThrow();

        var tag = new SuggestionTag
        {
            Name = request.Name,
            Slug = request.Slug,
            Color = request.Color,
            SortOrder = request.SortOrder,
            UserSelectable = request.UserSelectable,
            IsPrivate = request.IsPrivate,
        };

        await database.SuggestionTags.AddAsync(tag, cancellationToken);
        await database.AdminActions.AddAsync(new AdminAction($"Suggestion tag \"{tag.Name}\" created")
        {
            PerformedById = user.Id,
        }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await pageCache.InvalidateAll();

        logger.LogInformation("Suggestion tag {Id} ({Name}) created by {Email}", tag.Id, tag.Name, user.Email);
        return tag.GetDTO();
    }

    [HttpPut("tags/{id:long}")]
    public async Task<IActionResult> UpdateTag(long id, [Required] [FromBody] SuggestionTagDTO request,
        CancellationToken cancellationToken)
    {
        if (request.Id != id)
            return BadRequest("ID in the request does not match the URL");

        var tag = await database.SuggestionTags.FindAsync([id], cancellationToken);
        if (tag == null)
            return NotFound();

        var error = await NormalizeAndValidateTag(request, id, cancellationToken);
        if (error != null)
            return BadRequest(error);

        var changes = new List<string>();

        if (tag.Name != request.Name)
            changes.Add($"name {tag.Name} -> {request.Name}");
        if (tag.Slug != request.Slug)
            changes.Add($"slug {tag.Slug} -> {request.Slug}");
        if (tag.Color != request.Color)
            changes.Add($"color {tag.Color} -> {request.Color}");
        if (tag.SortOrder != request.SortOrder)
            changes.Add($"sort order {tag.SortOrder} -> {request.SortOrder}");
        if (tag.UserSelectable != request.UserSelectable)
            changes.Add($"user selectable {tag.UserSelectable} -> {request.UserSelectable}");
        if (tag.IsPrivate != request.IsPrivate)
            changes.Add($"private {tag.IsPrivate} -> {request.IsPrivate}");

        if (changes.Count < 1)
            return Ok();

        tag.Name = request.Name;
        tag.Slug = request.Slug;
        tag.Color = request.Color;
        tag.SortOrder = request.SortOrder;
        tag.UserSelectable = request.UserSelectable;
        tag.IsPrivate = request.IsPrivate;
        tag.BumpUpdatedAt();

        var user = HttpContext.AuthenticatedUserOrThrow();
        var description = string.Join(", ", changes);

        await database.AdminActions.AddAsync(new AdminAction($"Suggestion tag {id} edited", description)
        {
            PerformedById = user.Id,
        }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await pageCache.InvalidateAll();

        logger.LogInformation("Suggestion tag {Id} edited by {Email}: {Description}", id, user.Email, description);
        return Ok();
    }

    [HttpDelete("tags/{id:long}")]
    public async Task<IActionResult> DeleteTag(long id, CancellationToken cancellationToken)
    {
        var tag = await database.SuggestionTags.FindAsync([id], cancellationToken);
        if (tag == null)
            return NotFound();

        var user = HttpContext.AuthenticatedUserOrThrow();

        // Removing the tag also removes it from all suggestions (the join rows are deleted by cascade)
        database.SuggestionTags.Remove(tag);
        await database.AdminActions.AddAsync(new AdminAction($"Suggestion tag \"{tag.Name}\" ({id}) deleted")
        {
            PerformedById = user.Id,
        }, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await pageCache.InvalidateAll();

        logger.LogInformation("Suggestion tag {Id} ({Name}) deleted by {Email}", id, tag.Name, user.Email);
        return Ok();
    }

    private async Task<string?> NormalizeAndValidateTag(SuggestionTagDTO request, long? existingId,
        CancellationToken cancellationToken)
    {
        request.Name = request.Name.Trim();
        request.Color = request.Color.Trim().TrimStart('#').ToUpperInvariant();
        request.Slug = SuggestionRoutes.GenerateSlug(string.IsNullOrWhiteSpace(request.Slug) ?
            request.Name :
            request.Slug.Trim());

        if (request.Name.Length is < 1 or > AppInfo.MaxSuggestionTagNameLength)
            return "Invalid tag name length";

        if (request.Slug.Length > AppInfo.MaxSuggestionTagNameLength)
            return "Tag slug is too long";

        if (request.Color.Length != 6 || !request.Color.All(Uri.IsHexDigit))
            return "Colour must be a 6 digit hex colour";

        if (await database.SuggestionTags.AnyAsync(t => t.Id != existingId &&
                (t.Name == request.Name || t.Slug == request.Slug), cancellationToken))
        {
            return "A tag with the same name or slug already exists";
        }

        return null;
    }
}
