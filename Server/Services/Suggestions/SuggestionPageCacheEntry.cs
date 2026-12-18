namespace RevolutionaryWebApp.Server.Services.Suggestions;

using StackExchange.Redis;

/// <summary>
///   Result of a <see cref="SuggestionPageCache"/> lookup. On a miss, pass this to
///   <see cref="SuggestionPageCache.Set"/> so that the page is stored under the cache generation that was current
///   before it was built. That way a page built while the cache was invalidated is never stored under the new
///   generation.
/// </summary>
/// <param name="Kind">Type of the page</param>
/// <param name="Key">Cache key or null if caching is not available</param>
/// <param name="Html">The cached page or null on a cache miss</param>
public readonly record struct SuggestionPageCacheEntry(SuggestionPageKind Kind, RedisKey? Key, string? Html);
