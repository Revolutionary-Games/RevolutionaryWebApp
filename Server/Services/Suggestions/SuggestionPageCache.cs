namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

/// <summary>
///   Shared (Redis) cache of fully rendered suggestion pages for visitors that are not logged in. All entries
///   include a generation number in their key, so all cached pages can be invalidated at once by incrementing the
///   generation (the number of different list page variants is unbounded, so deleting them individually isn't
///   possible). When Redis is not configured, nothing is cached.
/// </summary>
public class SuggestionPageCache
{
    public static readonly TimeSpan ListLifetime = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan SuggestionLifetime = TimeSpan.FromMinutes(5);

    private const string GenerationKey = "Suggestions:PageCache:Generation";
    private const string KeyPrefix = "Suggestions:PageCache:";

    private readonly ILogger<SuggestionPageCache> logger;
    private readonly IConnectionMultiplexer? redis;

    public SuggestionPageCache(ILogger<SuggestionPageCache> logger, IConnectionMultiplexer? redis = null)
    {
        this.logger = logger;
        this.redis = redis;
    }

    public bool Enabled => redis != null;

    public static TimeSpan GetLifetime(SuggestionPageKind kind)
    {
        return kind == SuggestionPageKind.Suggestion ? SuggestionLifetime : ListLifetime;
    }

    /// <summary>
    ///   Gets a cached page
    /// </summary>
    /// <param name="kind">Type of page</param>
    /// <param name="variant">Identifies the specific page (for example normalized query parameters)</param>
    /// <returns>The cached HTML or null</returns>
    public async Task<string?> Get(SuggestionPageKind kind, string variant)
    {
        if (redis == null)
            return null;

        try
        {
            var database = redis.GetDatabase();
            var value = await database.StringGetAsync(await GetKey(database, kind, variant));
            return value.IsNullOrEmpty ? null : value.ToString();
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to read suggestion page cache");
            return null;
        }
    }

    public async Task Set(SuggestionPageKind kind, string variant, string html)
    {
        if (redis == null)
            return;

        try
        {
            var database = redis.GetDatabase();
            await database.StringSetAsync(await GetKey(database, kind, variant), html, GetLifetime(kind));
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to write suggestion page cache");
        }
    }

    /// <summary>
    ///   Invalidates all cached suggestion pages. Should be called whenever suggestion content changes.
    /// </summary>
    public async Task InvalidateAll()
    {
        if (redis == null)
            return;

        try
        {
            await redis.GetDatabase().StringIncrementAsync(GenerationKey);
        }
        catch (RedisException e)
        {
            logger.LogError(e, "Failed to invalidate suggestion page cache, stale pages may be shown for a while");
        }
    }

    private static async Task<RedisKey> GetKey(IDatabase database, SuggestionPageKind kind, string variant)
    {
        var generation = await database.StringGetAsync(GenerationKey);
        var generationText = generation.IsNullOrEmpty ? "0" : generation.ToString();

        // Hash the variant to keep keys short regardless of user input
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(variant)), 0, 16);

        return new RedisKey(string.Create(CultureInfo.InvariantCulture,
            $"{KeyPrefix}{generationText}:{kind}:{hash}"));
    }
}
