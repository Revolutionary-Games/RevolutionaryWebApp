namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Authorization;
using DevCenterCommunication.Models;
using Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Services;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Utilities;

[ApiController]
[Route("api/v1/download")]
public class DownloadController : Controller
{
    private readonly ILogger<DownloadController> logger;
    private readonly ApplicationDbContext database;
    private readonly IGeneralRemoteDownloadUrls remoteDownload;
    private readonly IDownloadQuota quota;

    public DownloadController(ILogger<DownloadController> logger, ApplicationDbContext database,
        IGeneralRemoteDownloadUrls remoteDownload, IDownloadQuota quota)
    {
        this.logger = logger;
        this.database = database;
        this.remoteDownload = remoteDownload;
        this.quota = quota;
    }

    [HttpGet("{id:long}")]
    [APIKeyScope(APIKeyScope.Storage)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult> DownloadStorageItem([Required] long id, int? version)
    {
        if (!remoteDownload.Configured)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                Value = "Remote storage on the server is not configured",
            };
        }

        var (user, restriction) = HttpContext.AuthenticatedUserWithRestriction();

        if (user != null && restriction != AuthenticationScopeRestriction.None)
            return this.WorkingForbid("Your login authentication method restricts access to this endpoint");

        var item = await database.StorageItems.FindAsync(id);

        // Deleted files are modified to only allow the owning user to have read access to it (so everyone else will
        // get a not found
        if (item == null || !item.IsReadableBy(user))
            return NotFound("File not found or you don't have access to it. Logging in may help.");

        if (item.Deleted)
        {
            // Disallow downloading deleted items when not logged in
            if (user != null)
            {
                if (version == null)
                {
                    return NotFound("The specified file is currently in Trash (deleted) and can only have specific " +
                        "versions downloaded.");
                }

                // User with write access accessing a specific version of a deleted file can access it (just so to look
                // at it without having to undelete it).
            }
            else
            {
                return NotFound("File not found or you don't have access to it. Logging in may help.");
            }
        }

        var latestUploaded = await item.GetHighestUploadedVersion(database);

        StorageItemVersion? toDownload;

        if (version != null)
        {
            // Access to specific version
            var wantedVersion = await database.StorageItemVersions.Include(v => v.StorageFile)
                .Where(v => v.StorageItem == item && v.Version == version).FirstOrDefaultAsync();

            if (wantedVersion == null || latestUploaded == null || wantedVersion.Id != latestUploaded.Id)
            {
                // Non-latest uploaded file, need access
                if (user == null || !user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.RestrictedUser))
                    return this.WorkingForbid("You need to login to access non-latest versions of files.");

                // For deleted files, write access is needed to the item to download them
                if (wantedVersion?.Deleted == true)
                {
                    if (!item.IsWritableBy(user))
                        return this.WorkingForbid("Accessing a deleted version requires write access to the file.");
                }
            }

            toDownload = wantedVersion;
        }
        else
        {
            toDownload = latestUploaded;
        }

        // TODO: is this too expensive to check for each download API call?
        if (await DevBuild.IsStorageItemBeingSecured(database, id, HttpContext.RequestAborted))
            return Conflict(DevBuild.SecureUpdateMessage);

        if (toDownload == null || toDownload.Uploading)
            return NotFound("File version not found");

        if (toDownload.StorageFile == null)
        {
            logger.LogWarning("StorageItem {Id} has a version {Version} that has no associated storage file",
                item.Id, toDownload.Version);
            return NotFound("File version has no associated storage item");
        }

        var file = toDownload.StorageFile;
        if (file.Uploading)
            return NotFound("File version not found");

        var downloadUrl = remoteDownload.CreateDownloadFor(file, AppInfo.RemoteStorageDownloadExpireTime);

        // Technically we could fall back to counting the remote item size, but we should always have the size for
        // valid downloads. If we do fallback we might want to actually refresh the DB file size to only look it up
        // once.
        var size = file.Size ?? throw new InvalidOperationException("Storage file has no size for download");

        if (!await quota.TryReserveAsync(user, HttpContext.Connection.RemoteIpAddress, size))
            return StatusCode(StatusCodes.Status429TooManyRequests, IDownloadQuota.LimitReachedMessage);

        return Redirect(downloadUrl);
    }

    [HttpGet("patreonCredits")]
    [AuthorizeBasicAccessLevelFilter(RequiredAccess = GroupType.Admin)]
    public async Task<ActionResult<PatreonCredits>> DownloadPatronCredits()
    {
        var patrons = await database.Patrons.Where(p => p.Suspended != true).ToListAsync();

        var patreonSettings = await database.PatreonSettings.OrderBy(s => s.Id).FirstOrDefaultAsync();

        if (patreonSettings == null)
            return Problem("Patreon settings not found");

        logger.LogInformation("Patron list for credits has been accessed by {Email}",
            HttpContext.AuthenticatedUser()!.Email);

        var vips = patrons.Where(patreonSettings.IsEntitledToVIP).ToList();
        var devbuilds = patrons.Where(p => !patreonSettings.IsEntitledToVIP(p) &&
            patreonSettings.IsEntitledToDevBuilds(p)).ToList();
        var other = patrons.Where(p => !patreonSettings.IsEntitledToDevBuilds(p)).ToList();

        var patronEmails = patrons.Select(p => p.Email).ToList();
        var displayNames = await database.Users.AsNoTracking()
            .Where(u => patronEmails.Contains(u.Email) && u.DisplayName != null)
            .ToDictionaryAsync(u => u.Email, u => u.DisplayName);

        var result = new PatreonCredits
        {
            VIPPatrons = PreparePatronGroup(vips, displayNames),
            DevBuildPatrons = PreparePatronGroup(devbuilds, displayNames),
            SupporterPatrons = PreparePatronGroup(other, displayNames),
        };

        Response.Headers["Content-Disposition"] = "attachment; filename=\"patrons.json\"";
        return result;
    }

    [NonAction]
    private List<string> PreparePatronGroup(IEnumerable<Patron> group,
        IReadOnlyDictionary<string, string?> displayNames)
    {
        return group.Select(p => displayNames.TryGetValue(p.Email, out var displayName) &&
                !string.IsNullOrWhiteSpace(displayName) ?
                    displayName :
                    p.Username)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
