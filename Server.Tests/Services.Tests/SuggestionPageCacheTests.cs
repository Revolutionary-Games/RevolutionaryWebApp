namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Services.Suggestions;
using StackExchange.Redis;
using Xunit;

public class SuggestionPageCacheTests
{
    private readonly Dictionary<string, RedisValue> store = new();
    private readonly SuggestionPageCache cache;

    public SuggestionPageCacheTests()
    {
        var database = Substitute.For<IDatabase>();

        database.StringGetAsync(default(RedisKey)).ReturnsForAnyArgs(call =>
            Get(call.ArgAt<RedisKey>(0)));
        database.StringGetAsync(default(RedisKey[])!).ReturnsForAnyArgs(call =>
            call.ArgAt<RedisKey[]>(0).Select(Get).ToArray());
        database.StringSetAsync(new RedisKey("key"), new RedisValue("value"), TimeSpan.Zero).ReturnsForAnyArgs(
            call =>
            {
                store[call.ArgAt<RedisKey>(0).ToString()] = call.ArgAt<RedisValue>(1);
                return true;
            });
        database.StringIncrementAsync(default(RedisKey)).ReturnsForAnyArgs(call =>
        {
            var key = call.ArgAt<RedisKey>(0).ToString();
            var value = (store.TryGetValue(key, out var existing) ? (long)existing : 0) + 1;
            store[key] = value;
            return value;
        });

        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);

        cache = new SuggestionPageCache(NullLogger<SuggestionPageCache>.Instance, redis);
    }

    [Fact]
    public async Task SuggestionInvalidationOnlyAffectsThatSuggestion()
    {
        await Store(SuggestionPageKind.List, "list", null, "list page");
        await Store(SuggestionPageKind.Suggestion, "1/a", 1, "page 1");
        await Store(SuggestionPageKind.Suggestion, "2/b", 2, "page 2");

        await cache.InvalidateSuggestion(1);

        Assert.Null((await cache.Get(SuggestionPageKind.Suggestion, "1/a", 1)).Html);
        Assert.Equal("page 2", (await cache.Get(SuggestionPageKind.Suggestion, "2/b", 2)).Html);
        Assert.Equal("list page", (await cache.Get(SuggestionPageKind.List, "list")).Html);

        await cache.InvalidateAll();

        Assert.Null((await cache.Get(SuggestionPageKind.Suggestion, "2/b", 2)).Html);
        Assert.Null((await cache.Get(SuggestionPageKind.List, "list")).Html);
    }

    [Fact]
    public async Task PageBuiltDuringInvalidationIsNotStoredForNewGeneration()
    {
        var entry = await cache.Get(SuggestionPageKind.Suggestion, "1/a", 1);
        Assert.Null(entry.Html);

        // The suggestion changes while the page is being built
        await cache.InvalidateSuggestion(1);
        await cache.Set(entry, "outdated page");

        Assert.Null((await cache.Get(SuggestionPageKind.Suggestion, "1/a", 1)).Html);
    }

    private RedisValue Get(RedisKey key)
    {
        return store.TryGetValue(key.ToString(), out var value) ? value : RedisValue.Null;
    }

    private async Task Store(SuggestionPageKind kind, string variant, long? suggestionId, string html)
    {
        var entry = await cache.Get(kind, variant, suggestionId);
        Assert.Null(entry.Html);
        await cache.Set(entry, html);
        Assert.Equal(html, (await cache.Get(kind, variant, suggestionId)).Html);
    }
}
