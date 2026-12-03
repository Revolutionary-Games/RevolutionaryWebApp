namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using DevCenterCommunication;
using DevCenterCommunication.Models;
using DevCenterCommunication.Models.Enums;
using Filters;
using Hangfire;
using Jobs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Services;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using SharedBase.Utilities;
using Utilities;
using FileAccess = DevCenterCommunication.Models.Enums.FileAccess;

[APIKeyScope(APIKeyScope.Builds)]
[ApiController]
[Route("api/v1/devbuild")]
public class DevBuildUploadController : Controller
{
    private const string DevBuildUploadProtectionPurposeString = "DevBuild.Upload.v2";
    private const long MaxAnonymousCompressedBytes = 100L * GlobalConstants.MEBIBYTE;
    private const long MaxAnonymousExpandedBytes = 1024L * GlobalConstants.MEBIBYTE;
    private const string CompressedSizeError = "Anonymous uploads cannot exceed 100 MiB of compressed data.";

    /// <summary>
    ///   Platforms which we accept devbuilds for
    /// </summary>
    private static readonly List<string> AllowedDevBuildPlatforms =
    [
        "Linux/X11",
        "Windows Desktop",
    ];

    private readonly ILogger<DevBuildUploadController> logger;
    private readonly NotificationsEnabledDb database;
    private readonly IBackgroundJobClient jobClient;
    private readonly IGeneralRemoteStorage remoteStorage;
    private readonly IDataProtector dataProtector;

    public DevBuildUploadController(ILogger<DevBuildUploadController> logger, NotificationsEnabledDb database,
        IBackgroundJobClient jobClient, IGeneralRemoteStorage remoteStorage,
        IDataProtectionProvider dataProtectionProvider)
    {
        this.logger = logger;
        this.database = database;
        this.jobClient = jobClient;
        this.remoteStorage = remoteStorage;
        dataProtector = dataProtectionProvider.CreateProtector(DevBuildUploadProtectionPurposeString);
    }

    /// <summary>
    ///   Checks if the server wants the specified devbuild
    /// </summary>
    [HttpPost("offer_devbuild")]
    public async Task<ActionResult<DevBuildOfferResult>> OfferBuild([Required] [FromBody] DevBuildOfferRequest request)
    {
        if (!AllowedDevBuildPlatforms.Contains(request.BuildPlatform))
            return BadRequest("Invalid DevBuild platform");

        var failResult = GetAccessStatus(out var anonymous);
        if (failResult != null)
            return failResult;

        IQueryable<DevBuild> query;
        if (anonymous)
        {
            query =
                database.DevBuilds.Where(b =>
                    b.BuildHash == request.BuildHash && b.Platform == request.BuildPlatform);
        }
        else
        {
            query =
                database.DevBuilds.Where(b => b.BuildHash == request.BuildHash &&
                    b.Platform == request.BuildPlatform && b.Anonymous == false);
        }

        var existing = await query.Include(b => b.StorageItem).FirstOrDefaultAsync();

        bool upload = true;

        if (existing != null)
        {
            // Separate lookup is used here to avoid a collection scan from:
            // StorageItemVersions = e.StorageItem.StorageItemVersions.OrderByDescending(v => v.Version).Take(1)

            upload = !anonymous && (existing.ConvertingToSecure || !await existing.IsUploaded(database));
        }

        return new DevBuildOfferResult { Upload = upload };
    }

    /// <summary>
    ///   Checks if the server wants any of the specified dehydrated objects
    /// </summary>
    [HttpPost("offer_objects")]
    public async Task<ActionResult<DevObjectOfferResult>> OfferObjects([Required] [FromBody] ObjectOfferRequest request)
    {
        var failResult = GetAccessStatus(out _);
        if (failResult != null)
            return failResult;

        var result = new DevObjectOfferResult();

        var sha3Values = request.Objects.Select(o => o.Sha3).ToList();

        if (sha3Values.Count < 1)
            return BadRequest("At least one object must be offered");

        // For efficiency with a separate DB server, do just a single query
        var allExisting = await database.DehydratedObjects.Include(d => d.StorageItem)
            .Where(d => sha3Values.Contains(d.Sha3)).ToListAsync();

        foreach (var obj in request.Objects)
        {
            // Linear scan is probably fast enough here
            var existing = allExisting.FirstOrDefault(d => d.Sha3 == obj.Sha3);

            if (existing != null)
            {
                if (existing.StorageItem == null)
                    throw new NotLoadedModelNavigationException();

                // TODO: this would be *really* nice to do in a combined query above
                var version = await existing.StorageItem.GetHighestUploadedVersion(database);
                if (version != null)
                    continue;
            }

            result.Upload.Add(obj.Sha3);
        }

        return result;
    }

    /// <summary>
    ///   Starts upload of a devbuild. The required objects need to be already uploaded
    /// </summary>
    [HttpPost("upload_devbuild")]
    public async Task<ActionResult<DevBuildUploadResult>> StartDevBuildUpload(
        [Required] [FromBody] DevBuildUploadRequest request)
    {
        if (!AllowedDevBuildPlatforms.Contains(request.BuildPlatform))
            return BadRequest("Invalid DevBuild platform");

        var failResult = GetAccessStatus(out var anonymous);
        if (failResult != null)
            return failResult;

        if (!remoteStorage.Configured)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                Value = "Remote storage is not configured",
            };
        }

        if (request.BuildHash.Contains('/'))
            return BadRequest("The hash contains an invalid character");

        if (anonymous && request.BuildSize > MaxAnonymousCompressedBytes)
            return BadRequest(CompressedSizeError);

        var cancellationToken = HttpContext.RequestAborted;
        await using var transaction = database.Database.IsNpgsql() ?
            await database.Database.BeginTransactionAsync(cancellationToken) : null;

        var builds = database.Database.IsNpgsql() ?
            database.DevBuilds.FromSqlInterpolated($"""
                SELECT * FROM dev_builds
                WHERE build_hash = {request.BuildHash} AND platform = {request.BuildPlatform}
                FOR UPDATE
                """) :
            database.DevBuilds.Where(d => d.BuildHash == request.BuildHash && d.Platform == request.BuildPlatform);

        var existing = await builds.Include(d => d.StorageItem).Include(d => d.DehydratedObjects)
            .SingleOrDefaultAsync(cancellationToken);

        if (anonymous)
        {
            if (existing != null)
            {
                return Unauthorized(CommunicationStrings.ERROR_UPLOADING_DEVBUILD_ANONYMOUSLY_OVER_EXISTING);
            }
        }
        else if (existing != null)
        {
            // Non-anonymous upload can overwrite an anonymous upload
            if (existing.Anonymous)
            {
                logger.LogInformation("Anonymous devbuild ({BuildHash}) upload is being overwritten",
                    existing.BuildHash);

                existing.Anonymous = false;
                existing.ConvertingToSecure = true;

                // Clear verified status as the files are being replaced
                existing.Verified = false;
                existing.VerifiedById = null;
            }
            else if (!existing.ConvertingToSecure && await existing.IsUploaded(database))
            {
                // This is an OK result so that the CI doesn't fail in case it ends up with a duplicate build
                // If this is hit, this will actually fail in CI, but the offer mechanism should prevent this case
                return Ok("Can't upload a new version of an existing build");
            }
        }

        var folder = await StorageItem.GetDevBuildBuildsFolder(database);

        if (folder == null)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                Value = "Storage folder is missing",
            };
        }

        var newBuild = existing == null;
        if (existing == null)
        {
            var sanitizedPlatform = request.BuildPlatform.Replace("/", string.Empty);

            var fileName = $"{request.BuildHash}_{sanitizedPlatform}.7z";

            var storageItem =
                await database.StorageItems.FirstOrDefaultAsync(i => i.Name == fileName && i.Parent == folder);

            if (storageItem == null)
            {
                storageItem = new StorageItem
                {
                    Name = fileName,
                    Parent = folder,
                    Ftype = FileType.File,
                    Special = true,
                    ReadAccess = FileAccess.Patron,
                    WriteAccess = FileAccess.Nobody,
                };

                await database.StorageItems.AddAsync(storageItem);
            }

            existing = new DevBuild
            {
                BuildHash = request.BuildHash,
                Platform = request.BuildPlatform,
                Branch = request.BuildBranch,
                StorageItem = storageItem,
                Anonymous = anonymous,

                // This will get overwritten when the actual file upload finishes
                // (if it was for the latest version)
                BuildZipHash = "notUploaded",

                // TODO: put this logic in somewhere more obvious
                Important = !anonymous && request.BuildBranch is "master" or "main",
            };

            await database.DevBuilds.AddAsync(existing, cancellationToken);
        }

        // Apply objects

        var sha3Values = request.RequiredDehydratedObjects.Distinct().ToArray();
        var dehydrated = await database.DehydratedObjects
            .Where(d => sha3Values.Contains(d.Sha3) && (anonymous ||
                database.StorageItemVersions.Any(v => v.StorageItemId == d.StorageItemId &&
                    !v.Uploading && !v.Deleted && v.StorageFile != null && !v.StorageFile.Uploading)))
            .ToListAsync(cancellationToken);

        if (sha3Values.Length != dehydrated.Count)
            return BadRequest("One or more required dehydrated objects do not exist or have not finished uploading");

        foreach (var dehydratedObject in dehydrated)
            existing.DehydratedObjects.Add(dehydratedObject);

        if (existing.StorageItem == null)
            throw new NotLoadedModelNavigationException();

        // Upload a version of the build
        var version = await existing.StorageItem.CreateNextVersion(database, null);
        var file = await version.CreateStorageFile(database,
            DateTime.UtcNow + AppInfo.RemoteStorageUploadExpireTime,
            request.BuildSize);

        await database.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        if (newBuild)
            jobClient.Enqueue<CountFolderItemsJob>(x => x.Execute(folder.Id, CancellationToken.None));

        logger.LogInformation("Upload of ({BuildHash} on {Platform}) starting from {RemoteIpAddress}",
            existing.BuildHash, existing.Platform, HttpContext.Connection.RemoteIpAddress);

        return new DevBuildUploadResult(CreateUploadUrl(file, anonymous),
            CreateVerificationToken(file, anonymous, existing.Id, null, request.BuildZipHash));
    }

    /// <summary>
    ///   Starts upload of the specified objects
    /// </summary>
    [HttpPost("upload_objects")]
    public async Task<ActionResult<DehydratedUploadResult>> StartObjectUpload(
        [Required] [FromBody] DehydratedUploadRequest request)
    {
        var failResult = GetAccessStatus(out var anonymous);
        if (failResult != null)
            return failResult;

        if (request.Objects.Count < 1)
            return BadRequest("Must provide at least one object to upload");

        if (anonymous && request.Objects.Any(obj => obj.Size > MaxAnonymousCompressedBytes))
            return BadRequest(CompressedSizeError);

        if (!remoteStorage.Configured)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                Value = "Remote storage is not configured",
            };
        }

        var result = new DehydratedUploadResult();

        var folder = await StorageItem.GetDehydratedFolder(database);

        if (folder == null)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                Value = "Storage folder is missing",
            };
        }

        bool addedItems = false;

        if (request.Objects.Any(o => o.Sha3.Contains('/')))
            return BadRequest("A hash contains an invalid character");

        var expiresAt = DateTime.UtcNow + AppInfo.RemoteStorageUploadExpireTime;

        // Save on some DB queries
        var sha3Values = request.Objects.Select(o => o.Sha3).ToList();
        var dehydratedAll = await database.DehydratedObjects.Include(d => d.StorageItem)
            .Where(d => sha3Values.Contains(d.Sha3)).ToListAsync();

        foreach (var obj in request.Objects)
        {
            var dehydrated = dehydratedAll.FirstOrDefault(d => d.Sha3 == obj.Sha3);

            // TODO: see if this IsUploaded check could load DB data from a single call to make fewer DB queries
            if (dehydrated?.StorageItem != null &&
                await dehydrated.StorageItem.GetHighestUploadedVersion(database) != null)
            {
                continue;
            }

            // Needs to be uploaded (wasn't uploaded already)

            if (anonymous)
                logger.LogInformation("Anonymous upload of dehydrated object: {Sha3}", obj.Sha3);

            if (dehydrated == null)
            {
                var storageItem = new StorageItem
                {
                    Name = $"{obj.Sha3}.gz",
                    Parent = folder,
                    Ftype = FileType.File,
                    Special = true,
                    ReadAccess = FileAccess.Patron,
                    WriteAccess = FileAccess.Nobody,
                };

                dehydrated = new DehydratedObject
                {
                    Sha3 = obj.Sha3,
                    StorageItem = storageItem,
                };

                await database.StorageItems.AddAsync(storageItem);
                await database.DehydratedObjects.AddAsync(dehydrated);

                addedItems = true;
            }

            if (dehydrated.StorageItem == null)
                throw new NotLoadedModelNavigationException();

            var version = await dehydrated.StorageItem.CreateNextVersion(database, null);
            var file = await version.CreateStorageFile(database, expiresAt, obj.Size);

            if (file.Size == null)
            {
                // Should not happen, can be removed once Size is no longer nullable
                throw new Exception("this shouldn't happen");
            }

            logger.LogInformation("Upload of a dehydrated object ({Sha3}) starting from {RemoteIpAddress}",
                obj.Sha3, HttpContext.Connection.RemoteIpAddress);

            result.Upload.Add(new DehydratedUploadResult.ObjectToUpload(obj.Sha3,
                CreateUploadUrl(file, anonymous), CreateVerificationToken(file, anonymous, null, obj.Sha3, null)));
        }

        await database.SaveChangesAsync();

        if (addedItems)
            jobClient.Enqueue<CountFolderItemsJob>(x => x.Execute(folder.Id, CancellationToken.None));

        return result;
    }

    /// <summary>
    ///   Report finished devbuild / object upload
    /// </summary>
    [HttpPost("finish")]
    public async Task<IActionResult> FinishUpload([Required] [FromBody] TokenForm request)
    {
        var failResult = GetAccessStatus(out var anonymous);
        if (failResult != null)
            return failResult;

        if (!remoteStorage.Configured)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                Value = "Remote storage is not configured",
            };
        }

        var token = StorageUploadVerifyToken.TryToLoadFromString(dataProtector, request.Token);
        if (token?.AnonymousDevBuildUpload != anonymous)
            return BadRequest("Invalid finished upload token for this authentication method");

        if (anonymous && token.FileSize > MaxAnonymousCompressedBytes)
            return BadRequest(CompressedSizeError);

        var cancellationToken = HttpContext.RequestAborted;
        await using var transaction = database.Database.IsNpgsql() ?
            await database.Database.BeginTransactionAsync(cancellationToken) : null;

        DevBuild? build = null;
        long storageItemId;
        if (token.ParentId is { } buildId)
        {
            var builds = database.Database.IsNpgsql() ?
                database.DevBuilds.FromSqlInterpolated($"SELECT * FROM dev_builds WHERE id = {buildId} FOR UPDATE") :
                database.DevBuilds.Where(b => b.Id == buildId);
            build = await builds.SingleOrDefaultAsync(cancellationToken);

            if (build == null || (anonymous && !build.Anonymous))
                return BadRequest("The build is missing or does not allow anonymous uploads");

            storageItemId = build.StorageItemId;
        }
        else
        {
            var item = await database.DehydratedObjects.Where(o => o.Sha3 == token.UnGzippedHash)
                .Select(o => (long?)o.StorageItemId).SingleOrDefaultAsync(cancellationToken);
            if (item == null)
                return BadRequest("The dehydrated object was not found");

            storageItemId = item.Value;
            if (database.Database.IsNpgsql())
            {
                // Serialize publication of this content-addressed object across concurrent upload grants.
                await database.StorageItems.FromSqlInterpolated(
                        $"SELECT * FROM storage_items WHERE id = {storageItemId} FOR UPDATE")
                    .SingleAsync(cancellationToken);
            }
        }

        var versions = database.StorageItemVersions.Where(v => v.StorageItemId == storageItemId);
        var target = await versions.Include(v => v.StorageFile)
            .SingleOrDefaultAsync(v => v.StorageFileId == token.FileId, cancellationToken);
        if (target?.StorageFile == null || target.Deleted || !remoteStorage.TokenMatchesFile(token, target.StorageFile))
            return BadRequest("Invalid storage file for this upload");

        if (!target.Uploading)
            return Ok();

        if (build == null && await versions.AnyAsync(v => !v.Uploading && !v.Deleted, cancellationToken))
            return Ok();

        if (build != null && await versions.AnyAsync(v => v.Version > target.Version, cancellationToken))
        {
            return Conflict("A newer build upload has started. Finish the most recent upload.");
        }

        StorageFile file;
        try
        {
            file = await remoteStorage.HandleFinishedUploadToken(database, token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Failed to verify the result of the upload");
            return BadRequest("Failed to verify that the uploaded file is valid");
        }

        try
        {
            // Validate the immutable copy as well as the staging object checked by HandleFinishedUploadToken.
            if (anonymous && await remoteStorage.GetObjectSize(file.StoragePath) != token.FileSize)
                throw new InvalidDataException("The copied upload differs from the declared size.");

            var actualHash = token.UnGzippedHash == null ?
                await remoteStorage.ComputeSha3OfObject(file.StoragePath) :
                await remoteStorage.ComputeSha3UnZippedObject(file.StoragePath,
                    anonymous ? MaxAnonymousExpandedBytes : null, cancellationToken);

            if (actualHash != (token.UnGzippedHash ?? token.PlainFileHash))
                throw new InvalidDataException("The uploaded file hash does not match.");
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to validate uploaded file {StorageFileId}", file.Id);
            await DeleteRejectedUpload(file.StoragePath);

            if (cancellationToken.IsCancellationRequested)
                cancellationToken.ThrowIfCancellationRequested();

            return BadRequest(e is InvalidDataException && anonymous && token.UnGzippedHash != null ?
                "The uploaded object is invalid or exceeds 1 GiB when decompressed." :
                "Failed to verify that the uploaded file is valid");
        }

        if (build != null)
        {
            build.BuildZipHash = token.PlainFileHash!;
            build.ConvertingToSecure = false;
        }

        await remoteStorage.PerformFileUploadSuccessActions(file, database);
        await database.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("DevBuild item ({StoragePath}) is now uploaded", file.StoragePath);
        return Ok();
    }

    private string CreateUploadUrl(StorageFile file, bool anonymous)
    {
        return anonymous ?
            remoteStorage.CreateSizeBoundPresignedUploadURL(file.UploadPath, AppInfo.RemoteStorageUploadExpireTime,
                file.Size!.Value) :
            remoteStorage.CreatePresignedUploadURL(file.UploadPath, AppInfo.RemoteStorageUploadExpireTime);
    }

    private string CreateVerificationToken(StorageFile file, bool anonymous, long? buildId, string? objectHash,
        string? buildHash)
    {
        return new StorageUploadVerifyToken(dataProtector, file.UploadPath, file.StoragePath, file.Size!.Value,
            file.Id, buildId, objectHash, buildHash)
        {
            AnonymousDevBuildUpload = anonymous,
        }.ToString();
    }

    private async Task DeleteRejectedUpload(string path)
    {
        try
        {
            await remoteStorage.DeleteObject(path);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to clean up rejected dev build upload at {StoragePath}", path);
        }
    }

    /// <summary>
    ///   Checks the access to the devbuild endpoint
    /// </summary>
    /// <param name="anonymous">Whether this is an anonymous (unsafe) upload or not</param>
    /// <returns>A failure result. If not null, the main action should return this</returns>
    [NonAction]
    private ActionResult? GetAccessStatus(out bool anonymous)
    {
        switch (HttpContext.HasAuthenticatedAccessKeyExtended(AccessKeyType.DevBuilds))
        {
            case HttpContextAuthorizationExtensions.AuthenticationResult.NoUser:
                anonymous = true;
                return null;
            case HttpContextAuthorizationExtensions.AuthenticationResult.NoAccess:
                anonymous = true;
                return Forbid();
            case HttpContextAuthorizationExtensions.AuthenticationResult.Success:
                anonymous = false;
                return null;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }
}
