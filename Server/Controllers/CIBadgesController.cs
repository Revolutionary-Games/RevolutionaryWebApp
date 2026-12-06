namespace RevolutionaryWebApp.Server.Controllers;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Shared.Models;
using Shared.Models.Enums;
using StackExchange.Redis;
using Utilities;

/// <summary>
///   Public, embeddable CI build status badges (for example for use in GitHub READMEs). Only available for public
///   projects as the responses are cached without considering the current user.
/// </summary>
[APIKeyScope(APIKeyScope.ContinuousIntegration)]
[ApiController]
[Route("ci/{projectId:long}")]
public class CIBadgesController : Controller
{
    /// <summary>
    ///   How long the generated images are cached on the server and individual build / job badges in clients
    /// </summary>
    private const int CacheSeconds = 60;

    /// <summary>
    ///   Client cache time for the latest primary branch build status
    /// </summary>
    private const int LatestBuildClientCacheSeconds = 600;

    private const string BadgeContentType = "image/png";

    /// <summary>
    ///   Rendered badge images are stored in redis this long. There's only one image per state so this doesn't take
    ///   much space.
    /// </summary>
    private static readonly TimeSpan RenderedBadgeStoreTime = TimeSpan.FromHours(24);

    private readonly ILogger<CIBadgesController> logger;
    private readonly ApplicationDbContext database;
    private readonly IConnectionMultiplexer? redis;

    public CIBadgesController(ILogger<CIBadgesController> logger, ApplicationDbContext database,
        IConnectionMultiplexer? redis = null)
    {
        this.logger = logger;
        this.database = database;
        this.redis = redis;
    }

    /// <summary>
    ///   Status of the latest finished build of the project's primary (default) branch. Shows an unknown status if
    ///   there are no finished builds yet.
    /// </summary>
    [HttpGet("badge.png")]
    [OutputCache(Duration = CacheSeconds)]
    public async Task<IActionResult> LatestPrimaryBranchBuild(long projectId, CancellationToken cancellationToken)
    {
        var project = await FindPublicProject(projectId, cancellationToken);
        if (project == null)
            return NotFound();

        // Running builds are skipped so that the badge doesn't flicker to running each time something is pushed.
        // Builds that are going to fail are already known to fail, so those are counted.
        var status = await database.CiBuilds.AsNoTracking()
            .Where(b => b.CiProjectId == project.Id && b.Branch == project.DefaultBranch && b.IsSafe &&
                b.ForkRepository == null && b.Status != BuildStatus.Running)
            .OrderByDescending(b => b.CiBuildId).Select(b => (BuildStatus?)b.Status)
            .FirstOrDefaultAsync(cancellationToken);

        // Unknown is only cached for a short time as it will change once the first build finishes
        if (status == null)
            return await BadgeResult(CIBadgeState.Unknown, CacheSeconds);

        return await BadgeResult(BuildStatusToBadgeState(status.Value), LatestBuildClientCacheSeconds);
    }

    [HttpGet("build/{buildId:long}/badge.png")]
    [OutputCache(Duration = CacheSeconds)]
    public async Task<IActionResult> Build(long projectId, long buildId, CancellationToken cancellationToken)
    {
        var project = await FindPublicProject(projectId, cancellationToken);
        if (project == null)
            return NotFound();

        var status = await database.CiBuilds.AsNoTracking()
            .Where(b => b.CiProjectId == project.Id && b.CiBuildId == buildId).Select(b => (BuildStatus?)b.Status)
            .FirstOrDefaultAsync(cancellationToken);

        if (status == null)
            return NotFound();

        return await BadgeResult(BuildStatusToBadgeState(status.Value), CacheSeconds);
    }

    [HttpGet("build/{buildId:long}/jobs/{jobId:long}/badge.png")]
    [OutputCache(Duration = CacheSeconds)]
    public async Task<IActionResult> Job(long projectId, long buildId, long jobId,
        CancellationToken cancellationToken)
    {
        var project = await FindPublicProject(projectId, cancellationToken);
        if (project == null)
            return NotFound();

        var job = await database.CiJobs.AsNoTracking()
            .Where(j => j.CiProjectId == project.Id && j.CiBuildId == buildId && j.CiJobId == jobId)
            .Select(j => new { j.State, j.Succeeded }).FirstOrDefaultAsync(cancellationToken);

        if (job == null)
            return NotFound();

        CIBadgeState state;
        if (job.State != CIJobState.Finished)
        {
            state = CIBadgeState.Running;
        }
        else
        {
            state = job.Succeeded ? CIBadgeState.Succeeded : CIBadgeState.Failed;
        }

        return await BadgeResult(state, CacheSeconds);
    }

    [NonAction]
    private static CIBadgeState BuildStatusToBadgeState(BuildStatus status)
    {
        return status switch
        {
            BuildStatus.Running => CIBadgeState.Running,
            BuildStatus.Succeeded => CIBadgeState.Succeeded,
            BuildStatus.Failed or BuildStatus.GoingToFail => CIBadgeState.Failed,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };
    }

    [NonAction]
    private static string GetRedisKey(CIBadgeState state)
    {
        return $"ciBadge:png:{state}";
    }

    [NonAction]
    private Task<CiProject?> FindPublicProject(long projectId, CancellationToken cancellationToken)
    {
        // Private projects are not supported as the output cache doesn't consider user access
        return database.CiProjects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId && p.Public && !p.Deleted, cancellationToken);
    }

    [NonAction]
    private async Task<IActionResult> BadgeResult(CIBadgeState state, int clientCacheSeconds)
    {
        var image = await GetBadgeImage(state);

        Response.Headers.CacheControl = $"public, max-age={clientCacheSeconds}";
        return File(image, BadgeContentType);
    }

    [NonAction]
    private async Task<byte[]> GetBadgeImage(CIBadgeState state)
    {
        if (redis == null)
            return CIBuildBadgeImages.GenerateBadge(state);

        var key = GetRedisKey(state);

        try
        {
            var cached = await redis.GetDatabase().StringGetAsync(key);
            if (cached.HasValue)
                return (byte[])cached!;
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to read cached CI badge image from redis");
        }

        var image = CIBuildBadgeImages.GenerateBadge(state);

        try
        {
            await redis.GetDatabase().StringSetAsync(key, image, RenderedBadgeStoreTime);
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to store CI badge image in redis");
        }

        return image;
    }
}
