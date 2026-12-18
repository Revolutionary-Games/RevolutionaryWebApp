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
///   generation (the number of different list page variants is too large to delete them individually). Pages of a
///   single suggestion additionally include a per-suggestion generation so that they can be invalidated without
///   invalidating everything else. When Redis is not configured, nothing is cached.
/// </summary>
public class SuggestionPageCache
{
    public static readonly TimeSpan ListLifetime = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan SuggestionLifetime = TimeSpan.FromMinutes(5);

    private const string GenerationKey = "Suggestions:PageCache:Generation";
    private const string SuggestionGenerationKeyPrefix = "Suggestions:PageCache:SuggestionGeneration:";
    private const string KeyPrefix = "Suggestions:PageCache:";

    /// <summary>
    ///   How long a per-suggestion generation is kept after it was last incremented. This must be longer than
    ///   <see cref="SuggestionLifetime"/>: once the counter expires it restarts from 0, which is only safe when all
    ///   pages cached with the old generation 0 have expired.
    /// </summary>
    private static readonly TimeSpan SuggestionGenerationLifetime = TimeSpan.FromHours(1);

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
    /// <param name="suggestionId">
    ///   The suggestion the page is about. Required for <see cref="SuggestionPageKind.Suggestion"/> pages so that
    ///   <see cref="InvalidateSuggestion"/> works.
    /// </param>
    /// <returns>The lookup result, its HTML is null on a cache miss</returns>
    public async Task<SuggestionPageCacheEntry> Get(SuggestionPageKind kind, string variant, long? suggestionId = null)
    {
        if (kind == SuggestionPageKind.Suggestion && suggestionId == null)
            throw new ArgumentException("Suggestion pages need the suggestion ID", nameof(suggestionId));

        if (redis == null)
            return new SuggestionPageCacheEntry(kind, null, null);

        try
        {
            var database = redis.GetDatabase();
            var key = await GetKey(database, kind, variant, suggestionId);
            var value = await database.StringGetAsync(key);
            return new SuggestionPageCacheEntry(kind, key, value.IsNullOrEmpty ? null : value.ToString());
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to read suggestion page cache");
            return new SuggestionPageCacheEntry(kind, null, null);
        }
    }

    /// <summary>
    ///   Stores a page after a cache miss
    /// </summary>
    /// <param name="entry">The result of the <see cref="Get"/> call made before building the page</param>
    /// <param name="html">The rendered page</param>
    public async Task Set(SuggestionPageCacheEntry entry, string html)
    {
        if (redis == null || entry.Key is not { } key)
            return;

        try
        {
            await redis.GetDatabase().StringSetAsync(key, html, GetLifetime(entry.Kind));
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to write suggestion page cache");
        }
    }

    /// <summary>
    ///   Invalidates all cached suggestion pages. Should be called whenever content shown on list pages changes.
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

    /// <summary>
    ///   Invalidates only the cached page of a single suggestion. Used for changes that are only visible on that
    ///   page (comments), list pages then show slightly outdated comment counts until they expire.
    /// </summary>
    public async Task InvalidateSuggestion(long suggestionId)
    {
        if (redis == null)
            return;

        try
        {
            var database = redis.GetDatabase();
            var key = GetSuggestionGenerationKey(suggestionId);
            await database.StringIncrementAsync(key);
            await database.KeyExpireAsync(key, SuggestionGenerationLifetime);
        }
        catch (RedisException e)
        {
            logger.LogError(e, "Failed to invalidate cached page of suggestion {Id}, it may be stale for a while",
                suggestionId);
        }
    }

    private static RedisKey GetSuggestionGenerationKey(long suggestionId)
    {
        return new RedisKey(SuggestionGenerationKeyPrefix + suggestionId.ToString(CultureInfo.InvariantCulture));
    }

    private static string GenerationText(RedisValue generation)
    {
        return generation.IsNullOrEmpty ? "0" : generation.ToString();
    }

    private static async Task<RedisKey> GetKey(IDatabase database, SuggestionPageKind kind, string variant,
        long? suggestionId)
    {
        string generationText;

        if (suggestionId != null)
        {
            var generations = await database.StringGetAsync([
                GenerationKey, GetSuggestionGenerationKey(suggestionId.Value),
            ]);

            generationText = generations is { Length: 2 } ?
                string.Create(CultureInfo.InvariantCulture,
                    $"{GenerationText(generations[0])}:{suggestionId.Value}:{GenerationText(generations[1])}") :
                throw new RedisException("Unexpected number of values for suggestion page cache generations");
        }
        else
        {
            generationText = GenerationText(await database.StringGetAsync(GenerationKey));
        }

        // Hash the variant to keep keys short regardless of user input
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(variant)), 0, 16);

        return new RedisKey(string.Create(CultureInfo.InvariantCulture,
            $"{KeyPrefix}{generationText}:{kind}:{hash}"));
    }
}
