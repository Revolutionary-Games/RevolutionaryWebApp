namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Authorization;
using BlazorPagination;
using DevCenterCommunication.Models;
using Filters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Pages;
using SharedBase.Utilities;
using Utilities;

/// <summary>
///   Allows managing media folders
/// </summary>
[APIKeyScope(APIKeyScope.Media)]
[ApiController]
[Route("api/v1/[controller]")]
public class MediaFolderController : Controller
{
    private const string FolderNotFoundMessage = "Not found or you don't have access to the folder";

    private readonly ILogger<MediaFolderController> logger;
    private readonly NotificationsEnabledDb database;

    public MediaFolderController(ILogger<MediaFolderController> logger, NotificationsEnabledDb database)
    {
        this.logger = logger;
        this.database = database;
    }

    /// <summary>
    ///   List subfolders. Always returns all results as that makes things a lot simpler in terms of permission
    ///   checks.
    /// </summary>
    /// <returns>Full list of subfolders, or an error result</returns>
    [HttpGet("folders")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<ActionResult<List<MediaFolderInfo>>> ListFolderSubFolders([Required] string sortColumn,
        [Required] SortDirection sortDirection, long? parentFolder = null)
    {
        if (!(await LoadFolderWithPermissions(parentFolder)).Permissions.HasFlag(MediaFolderPermissions.Read))
            return NotFound(FolderNotFoundMessage);

        IQueryable<MediaFolder> query;

        try
        {
            query = database.MediaFolders.AsNoTracking().Include(f => f.AccessRules)
                .Where(f => f.ParentFolderId == parentFolder).OrderBy(sortColumn, sortDirection);
        }
        catch (ArgumentException e)
        {
            logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        var user = HttpContext.AuthenticatedUser();

        // TODO: see if there is some more optimal way to do this
        // Filter out non-readable items
        return query.AsEnumerable().Where(f => f.IsReadableBy(user)).Select(i => i.GetInfo()).ToList();
    }

    [HttpGet("items")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<ActionResult<PagedResult<MediaFileInfo>>> ListFolderContents([Required] long? parentFolder,
        [Required] string sortColumn, [Required] SortDirection sortDirection,
        [Required] [Range(1, int.MaxValue)] int page, [Required] [Range(1, 100)] int pageSize)
    {
        if (parentFolder == null)
            return BadRequest("Root folder cannot have media items in it");

        if (await LoadReadableFolder(parentFolder.Value) is not var (_, folder))
            return NotFound(FolderNotFoundMessage);

        IQueryable<MediaFile> query;

        try
        {
            query = database.MediaFiles.AsNoTracking().Where(f => f.FolderId == parentFolder)
                .OrderBy(sortColumn, sortDirection);
        }
        catch (ArgumentException e)
        {
            logger.LogWarning(e, "Invalid requested order");
            throw new HttpResponseException { Value = "Invalid data selection or sort" };
        }

        var user = HttpContext.AuthenticatedUser();

        // Apply filtering, due to it being complex, it sadly needs to be performed on the client side instead of the DB
        query = query.AsEnumerable().Where(f => f.IsVisibleTo(user, folder)).AsQueryable();

        // Use non-async variant as this is client-side calculated already
        var objects = query.ToPagedResult(page, pageSize);

        return objects.ConvertResult(i => i.GetInfo());
    }

    [HttpGet("parsePath")]
    public async Task<ActionResult<MediaPathParseResult>> ParseMediaPath([MaxLength(500)] string? path)
    {
        var user = HttpContext.AuthenticatedUser();

        if (user != null && HttpContext.AuthenticatedUserRestriction() != AuthenticationScopeRestriction.None)
        {
            return this.WorkingForbid("You authentication method has incorrect access restriction for this endpoint");
        }

        // Root folder
        if (string.IsNullOrWhiteSpace(path))
        {
            return new MediaPathParseResult
            {
                ParentFolder = null,
                CurrentUserPermissions = GetRootFolderPermissions(user),
            };
        }

        var pathParts = path.Split('/');

        MediaFolder? currentItem = null;

        // This variant of path parse doesn't return the final item as compared to the main storage path parse
        // MediaFolder? parentItem = null;

        foreach (var part in pathParts)
        {
            // Skip empty parts to support starting with a slash or having multiple in a row
            if (string.IsNullOrEmpty(part))
                continue;

            var currentId = currentItem?.Id;
            var nextItem =
                await database.MediaFolders.AsNoTracking().Include(f => f.AccessRules)
                    .FirstOrDefaultAsync(i => i.ParentFolderId == currentId && i.Name == part);

            if (nextItem == null || !nextItem.IsReadableBy(user))
            {
                return NotFound($"Path part \"{part}\" doesn't exist or you don't have permission to view it. " +
                    "Logging in may help.");
            }

            // parentItem = currentItem;
            currentItem = nextItem;
        }

        var result = new MediaPathParseResult
        {
            ParentFolder = currentItem?.GetDTO(),
            CurrentUserPermissions = currentItem?.ComputePermissions(user) ?? GetRootFolderPermissions(user),
        };

        if (user != null && currentItem != null)
        {
            (result.CurrentUserRuleAllowedPermissions, result.CurrentUserRuleDeniedPermissions) =
                currentItem.ComputeRulePermissions(user);
        }

        return result;
    }

    [HttpPost("folders")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<IActionResult> CreateSubFolder([Required] [FromBody] MediaFolderDTO request,
        [FromQuery] bool ignoreInheritedAccessRules = false)
    {
        var parentFolder = request.ParentFolderId;

        var (permissions, folder) = await LoadFolderWithPermissions(parentFolder);
        if (!permissions.HasFlag(MediaFolderPermissions.Read))
            return NotFound("Not found or you don't have access to parent folder");

        if (request.Name.StartsWith('@'))
            return BadRequest("Name may not start with @");

        var user = HttpContext.AuthenticatedUserOrThrow();
        var userGroups = user.AccessCachedGroupsOrThrow();

        if (request.ContentReadAccess == GroupType.NotLoggedIn || request.ContentWriteAccess == GroupType.NotLoggedIn ||
            request.FolderModifyAccess == GroupType.NotLoggedIn ||
            request.SubFolderModifyAccess == GroupType.NotLoggedIn)
        {
            return BadRequest("Can't give access to not logged in group");
        }

        if (request.FolderModifyAccess == GroupType.SystemOnly)
            return BadRequest("Cannot create a folder only modifiable by system");

        // Other than this being system only are kind of fine as an admin can fix the mistake, so only this is checked
        if (request.ContentReadAccess == GroupType.SystemOnly)
            return BadRequest("Cannot create a folder only readable by system");

        var newFolder = new MediaFolder(request.Name)
        {
            ParentFolder = folder,
            ContentReadAccess = request.ContentReadAccess,
            ContentWriteAccess = request.ContentWriteAccess,
            FolderModifyAccess = request.FolderModifyAccess,
            SubFolderModifyAccess = request.SubFolderModifyAccess,
            OwnedById = user.Id,
        };

        // Access rules are inherited by default like the other access properties. As only admins can edit the
        // rules, only they can skip inheriting them (otherwise this could be used to get rid of deny rules).
        if (ignoreInheritedAccessRules && !userGroups.HasAccessLevel(GroupType.Admin))
            return this.WorkingForbid("Only admins can create folders without the parent folder's access rules");

        if (folder != null && !ignoreInheritedAccessRules)
        {
            foreach (var rule in folder.AccessRules)
            {
                newFolder.AccessRules.Add(rule.CloneWithoutFolder());
            }
        }

        if (folder == null)
        {
            // Creating root level folder
            if (!userGroups.HasGroup(GroupType.Admin))
                return this.WorkingForbid("Only admins can create top level folders");

            await database.ActionLogEntries.AddAsync(
                new ActionLogEntry($"Folder \"{newFolder.Name.Truncate()}\" in root folder created")
                {
                    PerformedById = user.Id,
                });
        }
        else
        {
            if (!permissions.HasFlag(MediaFolderPermissions.ModifySubFolders))
                return this.WorkingForbid("You lack the permission to create subfolders in this folder");

            await database.ActionLogEntries.AddAsync(new ActionLogEntry(
                $"Folder \"{newFolder.Name.Truncate()}\" created in folder " +
                $"\"{folder.Name.Truncate()}\" ({folder.Id})")
            {
                PerformedById = user.Id,
            });
        }

        if (await database.MediaFolders.AnyAsync(f => f.ParentFolderId == parentFolder && f.Name == request.Name))
        {
            return BadRequest("That folder name is already in use");
        }

        await database.MediaFolders.AddAsync(newFolder);

        await database.SaveChangesAsync();
        logger.LogInformation("New folder {Name} ({Id1}) created as a subfolder in {Id2} by {Email} with " +
            "{RuleCount} access rules", newFolder.Name, newFolder.Id, parentFolder, user.Email,
            newFolder.AccessRules.Count);

        return Ok("Folder created");
    }

    [HttpPut("folders/{folderId:long}")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<IActionResult> UpdateFolderData([Required] long folderId,
        [Required] [FromBody] MediaFolderDTO request)
    {
        if (await LoadReadableFolder(folderId) is not var (permissions, folder))
            return NotFound(FolderNotFoundMessage);

        request.OwnedById ??= folder.OwnedById;

        var user = HttpContext.AuthenticatedUserOrThrow();
        var userGroups = user.AccessCachedGroupsOrThrow();

        if (!permissions.HasFlag(MediaFolderPermissions.ModifyFolder))
            return this.WorkingForbid("You lack permission to edit this folder");

        // System folder handling
        if (folder.FolderModifyAccess == GroupType.SystemOnly)
            return BadRequest("Cannot edit system folders");

        if (request.FolderModifyAccess == GroupType.SystemOnly)
            return BadRequest("Cannot turn folders into system folders");

        if (request.OwnedById != folder.OwnedById)
        {
            // Changing ownership
            // For now only allow admins to do this
            if (!userGroups.HasAccessLevel(GroupType.Admin))
                return this.WorkingForbid("Only admins can change ownership of media folders");
        }

        if (request.Name != folder.Name)
        {
            if (await database.MediaFolders.AnyAsync(f =>
                    f.ParentFolderId == folder.ParentFolderId && f.Name == request.Name))
            {
                return BadRequest("New folder name is already in use");
            }

            if (request.Name.StartsWith('@'))
                return BadRequest("Name may not start with @");
        }

        var (changes, description, _) = ModelUpdateApplyHelper.ApplyUpdateRequestToModel(folder, request);

        if (!changes)
            return Ok("No changes done");

        await database.ActionLogEntries.AddAsync(
            new ActionLogEntry($"Folder \"{folder.Name.Truncate()}\" ({folder.Id}) edited", description)
            {
                PerformedById = user.Id,
            });
        folder.BumpUpdatedAt();

        // Should reset the delay-delete flag
        await ResetDelayDeleteStatus(folder, user);

        await database.SaveChangesAsync();

        logger.LogInformation("Folder {Name} ({Id}) edited by {Email}, changes: {Description}", folder.Name, folder.Id,
            user.Email, description);

        return Ok();
    }

    [HttpDelete("folders")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<IActionResult> DeleteFolder([Required] long folderId, bool delayedDelete)
    {
        if (await LoadReadableFolder(folderId) is not var (permissions, folder))
            return NotFound(FolderNotFoundMessage);

        var user = HttpContext.AuthenticatedUserOrThrow();

        if (!permissions.HasFlag(MediaFolderPermissions.ModifyFolder))
            return this.WorkingForbid("You lack permission to delete this folder");

        if (folder.FolderModifyAccess == GroupType.SystemOnly)
            return BadRequest("Cannot request deletion of system folder");

        if (delayedDelete)
        {
            // TODO: implement this (needs a periodic job to delete empty folders with the flag set)
            return Problem("Delay deleted mode is not implemented yet");
        }

        // Should reset the delay-delete status (when that is not wanted)
        await ResetDelayDeleteStatus(folder, user);

        // Cannot delete a folder with any items in it
        if (await database.MediaFolders.AnyAsync(f => f.ParentFolderId == folderId))
            return BadRequest("Cannot delete a folder that has any subfolders");

        if (await database.MediaFiles.AnyAsync(f => f.FolderId == folderId))
            return BadRequest("Cannot delete a folder that has any media items in it (including purge-pending ones)");

        database.MediaFolders.Remove(folder);

        await database.ActionLogEntries.AddAsync(
            new ActionLogEntry($"Media Folder {folder.Id} ({folder.Name.Truncate()}) deleted")
            {
                PerformedById = user.Id,
            });

        await database.SaveChangesAsync();

        logger.LogInformation("Media Folder {Id} ({Name}) deleted by {Email}", folder.Id, folder.Name, user.Email);
        return Ok("Folder deleted");
    }

    [HttpGet("folders/{folderId:long}/accessRules")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<ActionResult<List<MediaFolderAccessRuleDTO>>> GetAccessRules([Required] long folderId)
    {
        if (await LoadReadableFolder(folderId) is not var (permissions, folder))
            return NotFound(FolderNotFoundMessage);

        // The rules can reveal which users have been given (or denied) access, so only people who can manage the
        // folder can see them
        if (!permissions.HasFlag(MediaFolderPermissions.ModifyFolder))
            return this.WorkingForbid("You lack permission to view the access rules of this folder");

        return folder.AccessRules.OrderBy(r => r.Id).Select(r => r.GetDTO()).ToList();
    }

    /// <summary>
    ///   Replaces all extra access rules of a folder
    /// </summary>
    [HttpPut("folders/{folderId:long}/accessRules")]
    [AuthorizeGroupMemberFilter(RequiredGroup = GroupType.User)]
    public async Task<IActionResult> UpdateAccessRules([Required] long folderId,
        [Required] [FromBody] MediaFolderAccessRulesRequest request)
    {
        if (await LoadReadableFolder(folderId) is not var (_, folder))
            return NotFound(FolderNotFoundMessage);

        var user = HttpContext.AuthenticatedUserOrThrow();

        // Rules can grant permissions beyond what the basic folder access allows (and remove deny rules), so editing
        // them is limited to admins (this also allows admins to edit the rules of system folders)
        if (!user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin))
            return this.WorkingForbid("Only admins can edit folder access rules");

        // Done here as well as by the model validation to make sure this is always checked
        var error = request.GetValidationError();
        if (error != null)
            return BadRequest(error);

        var referencedUsers = request.Rules.Where(r => r.UserId != null).Select(r => r.UserId!.Value).Distinct()
            .ToList();

        if (referencedUsers.Count > 0)
        {
            var existingUsers = await database.Users.Where(u => referencedUsers.Contains(u.Id)).CountAsync();

            if (existingUsers != referencedUsers.Count)
                return BadRequest("Access rule references a user that doesn't exist");
        }

        var oldDescription = DescribeAccessRules(folder.AccessRules);
        var newRules = request.Rules.Select(r => new MediaFolderAccessRule
        {
            Group = r.Group,
            UserId = r.UserId,
            Permissions = r.Permissions,
            Type = r.Type,
        }).ToList();
        var newDescription = DescribeAccessRules(newRules);

        if (oldDescription == newDescription)
            return Ok("No changes done");

        database.MediaFolderAccessRules.RemoveRange(folder.AccessRules);

        foreach (var rule in newRules)
        {
            folder.AccessRules.Add(rule);
        }

        folder.BumpUpdatedAt();

        await database.ActionLogEntries.AddAsync(
            new ActionLogEntry($"Folder \"{folder.Name.Truncate()}\" ({folder.Id}) access rules edited",
                $"Old rules: {oldDescription}\nNew rules: {newDescription}")
            {
                PerformedById = user.Id,
            });

        await database.SaveChangesAsync();

        logger.LogInformation("Folder {Name} ({Id}) access rules changed by {Email} to: {Rules}", folder.Name,
            folder.Id, user.Email, newDescription);

        return Ok();
    }

    private static MediaFolderPermissions GetRootFolderPermissions(User? user)
    {
        // Listing contents of root folder is allowed by all, visibility is checked when returning the items. Only
        // admins can create top level folders.
        if (user != null && user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin))
            return MediaFolderPermissions.Read | MediaFolderPermissions.ModifySubFolders;

        return MediaFolderPermissions.Read;
    }

    private static string DescribeAccessRules(IEnumerable<MediaFolderAccessRule> rules)
    {
        var descriptions = rules.Select(r =>
                $"{r.Type} {r.Permissions} for {(r.UserId != null ? $"user {r.UserId}" : $"group {r.Group}")}")
            .ToList();

        return descriptions.Count > 0 ? string.Join("; ", descriptions) : "none";
    }

    [NonAction]
    private async Task ResetDelayDeleteStatus(MediaFolder folder, User user)
    {
        if (folder.DeleteIfEmpty)
        {
            folder.DeleteIfEmpty = false;

            await database.ActionLogEntries.AddAsync(
                new ActionLogEntry(
                    $"Media Folder {folder.Id} ({folder.Name.Truncate()}) will no longer be auto-deleted")
                {
                    PerformedById = user.Id,
                });

            logger.LogInformation("Cleared folder auto delete flag for {Name} by {Email}", folder.Name, user.Email);
            await database.SaveChangesAsync();
        }
    }

    /// <summary>
    ///   Loads an existing folder (with its access rules) that the current user can read
    /// </summary>
    /// <param name="folderId">The folder to load</param>
    /// <returns>The folder and the user's permissions on it, or null if not found or not readable</returns>
    private async Task<(MediaFolderPermissions Permissions, MediaFolder Folder)?> LoadReadableFolder(long folderId)
    {
        var (permissions, folder) = await LoadFolderWithPermissions(folderId);

        if (folder == null || !permissions.HasFlag(MediaFolderPermissions.Read))
            return null;

        return (permissions, folder);
    }

    /// <summary>
    ///   Loads a folder (with its access rules) and computes the current user's permissions on it
    /// </summary>
    /// <param name="folderId">The folder to load, null for the root folder</param>
    /// <returns>
    ///   The effective permissions and the folder. The folder is null for the root and for folders that don't
    ///   exist (which get no permissions)
    /// </returns>
    private async Task<(MediaFolderPermissions Permissions, MediaFolder? Folder)> LoadFolderWithPermissions(
        long? folderId)
    {
        var user = HttpContext.AuthenticatedUser();

        if (folderId == null)
            return (GetRootFolderPermissions(user), null);

        // No anon access to any folder
        if (user == null)
            return (MediaFolderPermissions.None, null);

        var folder = await database.MediaFolders.Include(f => f.AccessRules).FirstOrDefaultAsync(f => f.Id == folderId);

        // Non-existent folder
        if (folder == null)
            return (MediaFolderPermissions.None, null);

        return (folder.ComputePermissions(user), folder);
    }
}
