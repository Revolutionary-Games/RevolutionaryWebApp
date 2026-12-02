namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Filters;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Models;
using Npgsql;
using Pages;
using Services;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using SharedBase.Converters;
using SharedBase.Utilities;
using Utilities;

[ApiController]
[Route("api/v1/lfs")]
public class LFSController : Controller
{
    private const string LfsUploadProtectionPurposeString = "LFSController.Upload.v2";

    private static readonly TimeSpan UploadValidTime = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan S3UploadValidTime = UploadValidTime + TimeSpan.FromSeconds(15);
    private static readonly TimeSpan UploadTokenValidTime = UploadValidTime + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadExpireTime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan DownloadUrlExpireTime = DownloadExpireTime + TimeSpan.FromSeconds(10);

    private readonly ILogger<LFSController> logger;
    private readonly ApplicationDbContext database;
    private readonly LfsDownloadUrls downloadUrls;
    private readonly LfsRemoteStorage remoteStorage;
    private readonly IConfiguration configuration;
    private readonly ITimeLimitedDataProtector dataProtector;

    private bool bucketChecked;

    public LFSController(ILogger<LFSController> logger,
        ApplicationDbContext database, LfsDownloadUrls downloadUrls, IDataProtectionProvider dataProtectionProvider,
        LfsRemoteStorage remoteStorage, IConfiguration configuration)
    {
        this.logger = logger;
        this.database = database;
        this.downloadUrls = downloadUrls;
        this.remoteStorage = remoteStorage;
        this.configuration = configuration;

        dataProtector = dataProtectionProvider.CreateProtector(LfsUploadProtectionPurposeString)
            .ToTimeLimitedDataProtector();
    }

    [HttpGet("{slug}")]
    public async Task<ActionResult<LFSProjectInfo>> GetBasicInfo([Required] string slug)
    {
        var project = await database.LfsProjects.Where(p => p.Slug == slug && p.Deleted != true)
            .FirstOrDefaultAsync();

        if (project == null)
            return NotFound("Not found or project is private");

        if (!project.Public)
        {
            if (!HttpContext.HasAuthenticatedUserWithGroup(GroupType.Developer, null))
            {
                return NotFound("Not found or project is private");
            }
        }

        return project.GetInfo();
    }

    /// <summary>
    ///   Handles both upload and download operations. As batches can be big, the rate limit shouldn't ever really
    ///   hit (which is good as the downloads separately would blow up the upload rate limit)
    /// </summary>
    [HttpPost("{slug}/objects/batch")]
    [EnableRateLimiting(RateLimitCategories.UploadLimit)]
    public async Task<ActionResult<LFSResponse>> BatchOperation([Required] string slug,
        [Required] LFSRequest request, [FromServices] IDownloadQuota quota)
    {
        SetContentType();

        if (!request.SupportsBasicTransfer)
            return CreateErrorResult("Only basic transfer adapter is supported");

        var project = await database.LfsProjects.Where(p => p.Slug == slug && p.Deleted != true)
            .FirstOrDefaultAsync();

        if (project?.Public != true)
        {
            if (!RequireWriteAccess(out var result))
                return result!;

            return NotFound("Not found");
        }

        if (!remoteStorage.Configured || !downloadUrls.Configured)
        {
            throw new HttpResponseException
            {
                Status = StatusCodes.Status500InternalServerError,
                ContentType = AppInfo.GitLfsContentType,
                Value = new GitLFSErrorResponse
                    { Message = "LFS storage on the server side is not configured properly" }.ToString(),
            };
        }

        if (request.Objects.Count < 1)
        {
            return new ObjectResult(new GitLFSErrorResponse { Message = "No objects found in the request to process" }
                .ToString())
            {
                StatusCode = StatusCodes.Status422UnprocessableEntity,
                ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
            };
        }

        if (request.Objects.Any(obj => !IsValidOid(obj.Oid)))
            return CreateErrorResult("Object IDs must be 64 hexadecimal characters");

        List<LFSResponse.LFSObject> objects;

        try
        {
            objects = await HandleLFSObjectRequests(project, request.Operation, request.Objects);
        }
        catch (InvalidAccessException e)
        {
            logger.LogWarning("LFS operation was attempted without authentication / authorization");
            return e.Result;
        }

        if (objects.Count < 1)
        {
            return new ObjectResult(new GitLFSErrorResponse
                    { Message = "No valid objects found in request to process" }
                .ToString())
            {
                StatusCode = StatusCodes.Status422UnprocessableEntity,
                ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
            };
        }

        if (request.Operation == LFSRequest.OperationType.Download)
        {
            var user = HttpContext.AuthenticatedUser();
            var bytes = objects.Where(o => o.Error == null).Sum(o => o.Size);

            if (!await quota.TryReserveAsync(user, HttpContext.Connection.RemoteIpAddress, bytes))
            {
                if (user == null)
                    return RequestAuthResult(IDownloadQuota.PublicLfsLimitReachedMessage);

                return LfsErrorResult(StatusCodes.Status429TooManyRequests, IDownloadQuota.LimitReachedMessage);
            }
        }

        var status = StatusCodes.Status200OK;

        // If all objects are in an error state, also use that for the primary return value
        if (objects.All(o => o.Error != null))
        {
            status = objects.Where(o => o.Error != null).Select(o => o.Error!.Code).First();
        }

        return new ObjectResult(new LFSResponse { Objects = objects })
        {
            StatusCode = status,
            ContentTypes = [AppInfo.GitLfsContentType],
        };
    }

    [HttpPost("{slug}/verify")]
    public async Task<IActionResult> VerifyUpload([Required] string slug, [Required] string token)
    {
        SetContentType();

        // Verify token first as there is no other protection on this endpoint
        UploadVerifyToken verifiedToken;

        try
        {
            verifiedToken = JsonSerializer.Deserialize<UploadVerifyToken>(dataProtector.Unprotect(token)) ??
                throw new NullDecodedJsonException();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to verify LFS upload token");
            return new ObjectResult(new GitLFSErrorResponse { Message = "Invalid upload verify token provided" }
                .ToString())
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
            };
        }

        if (!IsValidOid(verifiedToken.Oid) || verifiedToken.UploadId == Guid.Empty ||
            verifiedToken.Size < 0 || verifiedToken.Size > AppInfo.MaxLfsUploadSize)
        {
            return CreateErrorResult("Invalid upload verification data");
        }

        var oid = verifiedToken.Oid.ToLowerInvariant();
        var cancellationToken = HttpContext.RequestAborted;
        var project = await database.LfsProjects.FirstOrDefaultAsync(p =>
            p.Slug == slug && p.Id == verifiedToken.ProjectId && !p.Deleted, cancellationToken);

        if (project == null)
            return NotFound();

        var objectPath = LfsDownloadUrls.OidStoragePath(project, oid);
        var uploadStoragePath = $"uploads/{objectPath}/{verifiedToken.UploadId:N}";
        var existingObject = await database.LfsObjects.FirstOrDefaultAsync(o =>
            o.LfsProjectId == project.Id && o.LfsOid == oid, cancellationToken);

        if (existingObject != null)
        {
            await DeleteUnpublishedUpload(uploadStoragePath);
            return existingObject.Size == verifiedToken.Size ? Ok() :
                CreateErrorResult("The verified object has a different size");
        }

        try
        {
            var actualSize = await remoteStorage.GetObjectSize(uploadStoragePath);

            if (actualSize != verifiedToken.Size)
            {
                logger.LogWarning("Detected partial upload to remote storage");

                // TODO: delete from remote?

                return new ObjectResult(new GitLFSErrorResponse
                    {
                        Message =
                            "Verification failed: the object size in remote storage is different than it should be",
                    }
                    .ToString())
                {
                    StatusCode = StatusCodes.Status400BadRequest,
                    ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
                };
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to check object size in storage");
            return new ObjectResult(new GitLFSErrorResponse
                    { Message = "Verification failed: failed to retrieve the object size" }
                .ToString())
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
            };
        }

        try
        {
            await RevolutionaryWebApp.Server.Models.User.UpdateQuotaUsage(verifiedToken.UserId, verifiedToken.Size,
                database, false);
        }
        catch (Exception e)
        {
            logger.LogError(e,
                "Failed to find user / update quota for upload verify to LFS. Will delete the uploaded file");
            await DeleteUnpublishedUpload(uploadStoragePath);
            return new ObjectResult(new GitLFSErrorResponse
                    { Message = "Verification failed: failed to retrieve the user / resolve quota" }
                .ToString())
            {
                StatusCode = StatusCodes.Status400BadRequest,
            };
        }

        // Each attempt verifies a separate, server-only object. Only the path committed in LfsObjects is
        // downloadable. Concurrent attempts can neither overwrite a published path nor clean it up on failure.
        var candidatePath = $"{objectPath}/{Guid.NewGuid():N}";
        try
        {
            await remoteStorage.MoveObject(uploadStoragePath, candidatePath);
            if (await remoteStorage.GetObjectSize(candidatePath) != verifiedToken.Size ||
                await remoteStorage.ComputeSha256OfObject(candidatePath) != oid)
            {
                logger.LogWarning("Uploaded LFS object failed verification for OID {Oid}", oid);
                await DeleteUnpublishedUpload(candidatePath);
                return CreateErrorResult("The uploaded file does not match the OID and size in the upload grant");
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Upload verify storage operation failed");
            await DeleteUnpublishedUpload(candidatePath);
            return LfsErrorResult(StatusCodes.Status500InternalServerError, "Internal storage operation failed");
        }

        await database.LfsObjects.AddAsync(new LfsObject
        {
            LfsOid = oid,
            Size = verifiedToken.Size,
            LfsProjectId = project.Id,
            StoragePath = candidatePath,
        });

        try
        {
            // Finish publication even if the request has been cancelled after moving the upload.
            await database.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException e) when (IsDuplicateOid(e))
        {
            // The unique project/OID index picked another verified attempt. This path was never published.
            await DeleteUnpublishedUpload(candidatePath);
            return Ok();
        }

        logger.LogInformation("New LFS object uploaded: {Oid} for project: {Name}", oid, project.Name);

        return Ok();
    }

    [HttpPost("{slug}/locks/verify")]
    public IActionResult Locks([Required] string slug)
    {
        return new ObjectResult(new GitLFSErrorResponse { Message = "LFS locks API is unimplemented" }
            .ToString())
        {
            StatusCode = StatusCodes.Status501NotImplemented,
            ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
        };
    }

    private static bool IsValidOid(string? oid)
    {
        return oid is { Length: 64 } && oid.All(Uri.IsHexDigit);
    }

    private static bool IsDuplicateOid(DbUpdateException exception)
    {
        return exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ix_lfs_objects_lfs_project_id_lfs_oid",
        };
    }

    [NonAction]
    private static JsonResult LfsErrorResult(int status, string message)
    {
        return new JsonResult(new GitLFSErrorResponse { Message = message })
        {
            StatusCode = status,
            ContentType = AppInfo.GitLfsContentType,
        };
    }

    // TODO: would there be a way to call this automatically?
    [NonAction]
    private void SetContentType()
    {
        HttpContext.Response.ContentType = AppInfo.GitLfsContentType;
    }

    [NonAction]
    private bool RequireWriteAccess(out ActionResult? resultIfFailed)
    {
        switch (HttpContext.HasAuthenticatedUserWithGroupExtended(GroupType.Developer,
                    AuthenticationScopeRestriction.LFSOnly))
        {
            case HttpContextAuthorizationExtensions.AuthenticationResult.NoUser:
                resultIfFailed = RequestAuthResult();
                return false;
            case HttpContextAuthorizationExtensions.AuthenticationResult.NoAccess:
                resultIfFailed = InvalidAccountResult();
                return false;
            case HttpContextAuthorizationExtensions.AuthenticationResult.Success:
                resultIfFailed = null;
                return true;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    [NonAction]
    private void SetAuthenticateHeader()
    {
        HttpContext.Response.Headers["LFS-Authenticate"] = "Basic realm=\"ThriveDevCenter Git LFS\"";
    }

    [NonAction]
    private ActionResult RequestAuthResult(string message = "Authentication required")
    {
        SetAuthenticateHeader();
        return LfsErrorResult(StatusCodes.Status401Unauthorized, message);
    }

    [NonAction]
    private ActionResult InvalidAccountResult()
    {
        SetAuthenticateHeader();

        var result = new ObjectResult(new GitLFSErrorResponse
                { Message = "Invalid credentials or you don't have write access or your account is suspended." }
            .ToString())
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
        };

        return result;
    }

    [NonAction]
    private ActionResult CreateErrorResult(string message)
    {
        var result = new ObjectResult(new GitLFSErrorResponse { Message = $"Bad request: {message}" }
            .ToString())
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = new MediaTypeCollection { AppInfo.GitLfsContentType },
        };

        return result;
    }

    [NonAction]
    private async ValueTask<LFSResponse.LFSObject> HandleDownload(LfsProject project, LFSRequest.LFSObject obj,
        CancellationToken cancellationToken)
    {
        var oid = obj.Oid.ToLowerInvariant();
        var existingObject = await database.LfsObjects
            .Where(o => o.LfsOid == oid && o.LfsProjectId == project.Id).Include(o => o.LfsProject)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingObject == null)
        {
            logger.LogWarning("Non-existing OID requested: {Oid}", obj.Oid);

            return new LFSResponse.LFSObject(obj.Oid, obj.Size,
                new LFSResponse.LFSObject.ErrorInfo(StatusCodes.Status404NotFound, "OID not found"));
        }

        var createdUrl = downloadUrls.CreateDownloadFor(existingObject, DownloadUrlExpireTime);

        return new LFSResponse.LFSObject(obj.Oid, existingObject.Size)
        {
            Actions = new Dictionary<string, LFSResponse.LFSObject.Action>
            {
                {
                    "download", new LFSResponse.LFSObject.DownloadAction
                    {
                        Href = createdUrl,
                        ExpiresIn = (int)DownloadExpireTime.TotalSeconds,
                    }
                },
            },
        };
    }

    [NonAction]
    private async Task DeleteUnpublishedUpload(string path)
    {
        try
        {
            await remoteStorage.DeleteObject(path);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to clean up unpublished LFS upload at {StoragePath}", path);
        }
    }

    [NonAction]
    private async ValueTask<LFSResponse.LFSObject> HandleUpload(LfsProject project, LFSRequest.LFSObject obj,
        CancellationToken cancellationToken)
    {
        var oid = obj.Oid.ToLowerInvariant();
        var existingObject = await database.LfsObjects
            .Where(o => o.LfsOid == oid && o.LfsProjectId == project.Id).Include(o => o.LfsProject)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingObject != null)
        {
            // We already have this object
            return new LFSResponse.LFSObject(obj.Oid, obj.Size)
            {
                Actions = null,
                Authenticated = null,
            };
        }

        if (obj.Size > AppInfo.MaxLfsUploadSize)
        {
            return new LFSResponse.LFSObject(obj.Oid, obj.Size,
                new LFSResponse.LFSObject.ErrorInfo(StatusCodes.Status422UnprocessableEntity, "File is too large"));
        }

        logger.LogTrace("Requesting auth because new object is to be uploaded {Oid} for project {Name}", obj.Oid,
            project.Name);

        // New object. User must have write access
        if (!RequireWriteAccess(out var result))
            throw new InvalidAccessException(result!);

        // Disallow uploads if the user is above quota
        var user = HttpContext.AuthenticatedUserOrThrow();
        var quota = MediaFileController.GetUploadQuotaForUser(user);

        if (user.UploadQuotaUsed >= quota)
        {
            return new LFSResponse.LFSObject(obj.Oid, obj.Size,
                new LFSResponse.LFSObject.ErrorInfo(StatusCodes.Status403Forbidden,
                    "You have exceeded your upload quota for today"));
        }

        // We increase the quota here, but this isn't saved, so we can see the total usage of all new uploads
        // immediately, but it is only committed to the database once upload verify is called
        user.UploadQuotaUsed += obj.Size;

        // We don't yet create the LfsObject here to guard against upload failures
        // instead the verify callback does that

        var grant = new UploadVerifyToken
        {
            Oid = oid,
            Size = obj.Size,
            UserId = user.Id,
            ProjectId = project.Id,
            UploadId = Guid.NewGuid(),
        };
        var storagePath = $"uploads/{LfsDownloadUrls.OidStoragePath(project, oid)}/{grant.UploadId:N}";

        if (!bucketChecked)
        {
            try
            {
                if (!await remoteStorage.BucketExists())
                {
                    throw new Exception("bucket doesn't exist");
                }
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Bucket check failed");
                var error = "remote storage is inaccessible";
                throw new HttpResponseException
                {
                    Status = StatusCodes.Status500InternalServerError,
                    ContentType = AppInfo.GitLfsContentType,
                    Value = new GitLFSErrorResponse { Message = error }.ToString(),
                };
            }

            bucketChecked = true;
        }

        var verifyUrl = QueryHelpers.AddQueryString(
            new Uri(configuration.GetBaseUrl(), $"api/v1/lfs/{project.Slug}/verify").ToString(),
            "token", dataProtector.Protect(JsonSerializer.Serialize(grant), UploadTokenValidTime));

        return new LFSResponse.LFSObject(obj.Oid, obj.Size)
        {
            Actions = new Dictionary<string, LFSResponse.LFSObject.Action>
            {
                {
                    "upload", new LFSResponse.LFSObject.UploadAction
                    {
                        Href = remoteStorage.CreatePresignedUploadURL(storagePath, S3UploadValidTime),
                        ExpiresIn = (int)UploadValidTime.TotalSeconds,
                    }
                },
                {
                    "verify", new LFSResponse.LFSObject.UploadAction
                    {
                        Href = verifyUrl,
                        ExpiresIn = (int)UploadValidTime.TotalSeconds,
                    }
                },
            },
        };
    }

    private async Task<List<LFSResponse.LFSObject>> HandleLFSObjectRequests(LfsProject project,
        LFSRequest.OperationType operation,
        IEnumerable<LFSRequest.LFSObject> objects)
    {
        switch (operation)
        {
            case LFSRequest.OperationType.Download:
                return await objects.ToAsyncEnumerable().Select(async (o, c) => await HandleDownload(project, o, c))
                    .ToListAsync();
            case LFSRequest.OperationType.Upload:
                return await objects.ToAsyncEnumerable().Select(async (o, c) => await HandleUpload(project, o, c))
                    .ToListAsync();
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private class UploadVerifyToken
    {
        [Required]
        public string Oid { get; set; } = string.Empty;

        [Required]
        public long Size { get; set; }

        /// <summary>
        ///   User to use the quota of
        /// </summary>
        [Required]
        public long UserId { get; set; }

        public long ProjectId { get; set; }
        public Guid UploadId { get; set; }
    }

    private class InvalidAccessException : Exception
    {
        public InvalidAccessException(ActionResult result)
        {
            Result = result;
        }

        public ActionResult Result { get; }
    }
}

public class LFSRequest
{
    [JsonConverter(typeof(ActualEnumStringConverter))]
    public enum OperationType
    {
        [EnumMember(Value = "download")]
        Download,

        [EnumMember(Value = "upload")]
        Upload,
    }

    [Required]
    public OperationType Operation { get; set; }

    public List<string>? Transfers { get; set; }

    public LFSRef? Ref { get; set; }

    [Required]
    [MaxLength(200)]
    public List<LFSObject> Objects { get; set; } = new();

    [JsonIgnore]
    public bool SupportsBasicTransfer
    {
        get
        {
            // Assume basic is supported if nothing is provided
            if (Transfers == null)
                return true;

            // otherwise basic needs to be defined
            return Transfers.Any(t => t == "basic");
        }
    }

    public class LFSObject
    {
        [Required]
        [StringLength(64, MinimumLength = 64)]
        public string Oid { get; set; } = string.Empty;

        [Required]
        [Range(0, long.MaxValue)]
        public long Size { get; set; }
    }

    public class LFSRef
    {
        [Required]
        public string Name { get; set; } = string.Empty;
    }
}

public class LFSResponse
{
    [JsonPropertyName("transfer")]
    public string Transfer { get; set; } = "basic";

    [JsonPropertyName("objects")]
    public List<LFSObject>? Objects { get; set; }

    public class LFSObject
    {
        public LFSObject(string oid, long size)
        {
            Oid = oid;
            Size = size;
        }

        public LFSObject(string oid, long size, ErrorInfo error)
        {
            Oid = oid;
            Size = size;
            Error = error;
            Authenticated = null;
        }

        [Required]
        [JsonPropertyName("oid")]
        [StringLength(128, MinimumLength = 5)]
        public string Oid { get; set; }

        [Required]
        [Range(0, long.MaxValue)]
        [JsonPropertyName("size")]
        public long Size { get; set; }

        [Required]
        [JsonPropertyName("authenticated")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Authenticated { get; set; } = true;

        [JsonPropertyName("actions")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, Action>? Actions { get; set; }

        [JsonPropertyName("error")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ErrorInfo? Error { get; set; }

        public abstract class Action
        {
            [Required]
            [JsonPropertyName("href")]
            public string Href { get; set; } = string.Empty;

            [JsonPropertyName("expires_in")]
            public int ExpiresIn { get; set; }

            [JsonPropertyName("header")]
            public Dictionary<string, string>? Header { get; set; }
        }

        public class DownloadAction : Action
        {
        }

        public class UploadAction : Action
        {
        }

        public class VerifyAction : Action
        {
        }

        public class ErrorInfo
        {
            public ErrorInfo(int code, string message)
            {
                Code = code;
                Message = message;
            }

            [Required]
            [JsonPropertyName("code")]
            public int Code { get; set; }

            [Required]
            [JsonPropertyName("message")]
            public string Message { get; set; }
        }
    }
}
