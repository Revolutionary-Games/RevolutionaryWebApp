namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Services.Suggestions;
using StackExchange.Redis;
using Xunit;

public class SuggestionLoginHandoffTests
{
    [Fact]
    public async Task TokenIsSingleUseAndRequiresMatchingNonce()
    {
        RedisValue stored = RedisValue.Null;
        var database = Substitute.For<IDatabase>();

        // Same argument types as the production code to match the same overload
        database.StringSetAsync(new RedisKey("key"), new RedisValue("value"), TimeSpan.Zero)
            .ReturnsForAnyArgs(call =>
            {
                stored = call.ArgAt<RedisValue>(1);
                return true;
            });
        database.StringGetDeleteAsync(default).ReturnsForAnyArgs(_ =>
        {
            var value = stored;
            stored = RedisValue.Null;
            return value;
        });

        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);

        var handoff = new SuggestionLoginHandoff(NullLogger<SuggestionLoginHandoff>.Instance, redis);
        var nonce = SuggestionLoginHandoff.GenerateRandomValue();

        var token = await handoff.CreateToken("session:123", nonce);
        Assert.True(SuggestionLoginHandoff.IsWellFormed(token));

        Assert.Null(await handoff.ConsumeToken(token, SuggestionLoginHandoff.GenerateRandomValue()));

        token = await handoff.CreateToken("session:123", nonce);
        Assert.Equal("session:123", await handoff.ConsumeToken(token, nonce));
        Assert.Null(await handoff.ConsumeToken(token, nonce));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("short", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa+", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa_", true)]
    public void WellFormedCheck(string? value, bool expected)
    {
        Assert.Equal(expected, SuggestionLoginHandoff.IsWellFormed(value));
    }

    [Fact]
    public async Task WithoutRedisNothingIsAccepted()
    {
        var handoff = new SuggestionLoginHandoff(NullLogger<SuggestionLoginHandoff>.Instance);
        Assert.False(handoff.Available);
        Assert.Null(await handoff.ConsumeToken(SuggestionLoginHandoff.GenerateRandomValue(),
            SuggestionLoginHandoff.GenerateRandomValue()));
    }
}
