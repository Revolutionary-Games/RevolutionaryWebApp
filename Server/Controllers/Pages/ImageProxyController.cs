namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Shared.Models.Enums;
using StackExchange.Redis;

/// <summary>
///   Handles requesting images on behalf of clients and returning them. This helps with hiding client IPs and
///   potentially tracking cookies.
/// </summary>
[APIKeyScope(APIKeyScope.Pages)]
[ApiController]
[Route("api/v1/[controller]")]
[Route("live/imageProxy")]
public class ImageProxyController : Controller
{
    private const int InvalidIdsPerHour = 10;
    private const int MaxResponseBytes = 5 * 1024 * 1024;

    private const string RecordInvalidId = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then
            redis.call('EXPIRE', KEYS[1], 3600)
        end
        return count
        """;

    private static readonly string[] YoutubeImageSizes = ["maxresdefault", "hqdefault", "mqdefault", "default"];
    private static readonly TimeSpan YoutubeCacheTime = TimeSpan.FromHours(12);
    private static readonly TimeSpan YoutubeFailureCacheTime = TimeSpan.FromMinutes(10);
    private static readonly SemaphoreSlim Downloads = new(2, 2);

    private readonly IConnectionMultiplexer cache;
    private readonly IHttpClientFactory httpClientFactory;

    public ImageProxyController(IConnectionMultiplexer cache, IHttpClientFactory httpClientFactory)
    {
        this.cache = cache;
        this.httpClientFactory = httpClientFactory;
    }

    [HttpGet("youtubeThumbnail/{id}")]
    public async Task<IActionResult> YoutubeThumbnail(string id)
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        if (address == null)
            return BadRequest("Client address is unavailable");

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        var database = cache.GetDatabase();
        var clientKey = new RedisKey($"ImageProxy:InvalidYoutubeIds:{address}");
        var invalidCount = await database.StringGetAsync(clientKey);
        if (invalidCount.HasValue && (long)invalidCount > InvalidIdsPerHour)
            return ThumbnailLimitReached();

        if (!IsValidYoutubeId(id))
            return await InvalidThumbnail(database, clientKey, StatusCodes.Status400BadRequest);

        var key = new RedisKey("ImageProxy:YoutubeThumbnail:" + id);
        var existing = await database.StringGetAsync(key);
        if (existing.HasValue)
        {
            if (existing == "FAIL")
                return await InvalidThumbnail(database, clientKey, StatusCodes.Status404NotFound);

            Response.Headers.CacheControl = "public, max-age=3600";
            return File(Convert.FromBase64String(existing.ToString()), "image/jpeg");
        }

        if (!await Downloads.WaitAsync(0, HttpContext.RequestAborted))
            return StatusCode(StatusCodes.Status429TooManyRequests, "Thumbnail downloads are busy. Try again shortly.");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var client = httpClientFactory.CreateClient();

            // Some videos are missing random thumbnail sizes, so every size is tried before giving up
            var otherFailure = false;
            foreach (var size in YoutubeImageSizes)
            {
                var url = $"https://img.youtube.com/vi/{id}/{size}.jpg";

                try
                {
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead,
                        timeout.Token);

                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                        continue;

                    if (!response.IsSuccessStatusCode ||
                        response.Content.Headers.ContentType?.MediaType != "image/jpeg")
                    {
                        otherFailure = true;
                        continue;
                    }

                    await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token);
                    var data = await response.Content.ReadAsByteArrayAsync(timeout.Token);
                    await database.StringSetAsync(key, Convert.ToBase64String(data), YoutubeCacheTime);

                    Response.Headers.CacheControl = "public, max-age=3600";
                    return File(data, "image/jpeg");
                }
                catch (HttpRequestException)
                {
                    // Request failed or the image was too large, a different size may still work
                    otherFailure = true;
                }
            }

            // Only consider the thumbnail missing if YouTube said so for every size, otherwise this may have been
            // a temporary problem
            if (otherFailure)
                return StatusCode(StatusCodes.Status502BadGateway, "Could not retrieve the YouTube thumbnail");
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, "YouTube thumbnail download timed out");
        }
        finally
        {
            Downloads.Release();
        }

        // Cache the failure so repeated requests for an ID without thumbnails don't hit YouTube every time
        await database.StringSetAsync(key, "FAIL", YoutubeFailureCacheTime);
        return await InvalidThumbnail(database, clientKey, StatusCodes.Status404NotFound);
    }

    private static bool IsValidYoutubeId(string id)
    {
        if (id.Length != 11)
            return false;

        foreach (var character in id)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '-' && character != '_')
                return false;
        }

        return true;
    }

    private async Task<IActionResult> InvalidThumbnail(IDatabase database, RedisKey clientKey, int statusCode)
    {
        var count = await database.ScriptEvaluateAsync(RecordInvalidId, [clientKey]);
        if ((long)count > InvalidIdsPerHour)
            return ThumbnailLimitReached();

        // The result is the same for everyone, so it can be cached publicly. Malformed IDs can never become valid,
        // but missing thumbnails might appear later, so those are only cached as long as the server-side failure.
        Response.Headers.CacheControl = statusCode == StatusCodes.Status400BadRequest ?
            "public, max-age=86400" :
            $"public, max-age={(int)YoutubeFailureCacheTime.TotalSeconds}";

        return StatusCode(statusCode, "Invalid YouTube video ID or thumbnail unavailable.");
    }

    private IActionResult ThumbnailLimitReached()
    {
        Response.Headers.CacheControl = "private, no-store";
        return StatusCode(StatusCodes.Status429TooManyRequests, "Too many invalid YouTube video IDs. Try again later.");
    }
}
