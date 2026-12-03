namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Models;
using Server.Services;
using StackExchange.Redis;
using Xunit;

public class HubConnectionLimiterTests
{
    private static readonly IPAddress Address = IPAddress.Parse("192.0.2.10");

    [Fact]
    public async Task AnonymousConnectionsAreLimitedPerAddress()
    {
        var limiter = CreateLimiter(perUser: 5, perIp: 2);

        Assert.True(await limiter.TryAcquire("a", null, Address));
        Assert.True(await limiter.TryAcquire("b", null, Address));
        Assert.False(await limiter.TryAcquire("c", null, Address));

        // A different address has its own limit
        Assert.True(await limiter.TryAcquire("d", null, IPAddress.Parse("192.0.2.11")));

        await limiter.Release("a");
        Assert.True(await limiter.TryAcquire("c", null, Address));
    }

    [Fact]
    public async Task LoggedInConnectionsAreLimitedPerUserNotPerAddress()
    {
        var limiter = CreateLimiter(perUser: 3, perIp: 1);
        var user = new User("user5@example.test", "User5") { Id = 5 };

        Assert.True(await limiter.TryAcquire("anonymous", null, Address));

        Assert.True(await limiter.TryAcquire("a", user, Address));
        Assert.True(await limiter.TryAcquire("b", user, Address));
        Assert.True(await limiter.TryAcquire("c", user, IPAddress.Parse("192.0.2.99")));
        Assert.False(await limiter.TryAcquire("d", user, Address));

        Assert.True(await limiter.TryAcquire("e", new User("user6@example.test", "User6") { Id = 6 }, Address));
    }

    [Fact]
    public async Task ReleasingUnknownOrAlreadyReleasedConnectionDoesNotFreeSlots()
    {
        var limiter = CreateLimiter(perUser: 5, perIp: 1);

        Assert.True(await limiter.TryAcquire("a", null, Address));
        Assert.False(await limiter.TryAcquire("rejected", null, Address));

        // Rejected connections did not get a slot, so releasing them must not free the slot of "a"
        await limiter.Release("rejected");
        await limiter.Release("unknown");
        Assert.False(await limiter.TryAcquire("b", null, Address));

        await limiter.Release("a");
        await limiter.Release("a");
        Assert.True(await limiter.TryAcquire("b", null, Address));
        Assert.False(await limiter.TryAcquire("c", null, Address));
    }

    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10")]
    [InlineData("::ffff:192.0.2.10", "192.0.2.10")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    public void AddressKeyGroupsIPv6ByPrefix(string address, string expected)
    {
        Assert.Equal(expected, HubConnectionLimiter.GetAddressKey(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task RedisIsUsedForCountingAndRelease()
    {
        var database = Substitute.For<IDatabase>();
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>()).Returns(RedisResult.Create(1), RedisResult.Create(0));
        var limiter = CreateLimiter(perUser: 7, perIp: 3, database);

        Assert.True(await limiter.TryAcquire("a", new User("user42@example.test", "User42") { Id = 42 }, Address));
        Assert.False(await limiter.TryAcquire("b", null, Address));

        await database.Received(1).ScriptEvaluateAsync(Arg.Any<string>(),
            Arg.Is<RedisKey[]>(k => k.Length == 1 && k[0] == "hub-connections:user:42"),
            Arg.Is<RedisValue[]>(v => v[2] == 7 && v[3] == "a"), Arg.Any<CommandFlags>());
        await database.Received(1).ScriptEvaluateAsync(Arg.Any<string>(),
            Arg.Is<RedisKey[]>(k => k.Length == 1 && k[0] == "hub-connections:ip:192.0.2.10"),
            Arg.Is<RedisValue[]>(v => v[2] == 3 && v[3] == "b"), Arg.Any<CommandFlags>());

        await limiter.Release("b");
        await limiter.Release("a");

        await database.Received(1).SortedSetRemoveAsync("hub-connections:user:42", "a", Arg.Any<CommandFlags>());
        await database.DidNotReceive().SortedSetRemoveAsync(Arg.Any<RedisKey>(), (RedisValue)"b",
            Arg.Any<CommandFlags>());
    }

    [Fact]
    public async Task RedisFailureAllowsConnection()
    {
        var database = Substitute.For<IDatabase>();
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(),
                Arg.Any<CommandFlags>())
            .Returns<Task<RedisResult>>(_ => throw new TimeoutException("down"));
        var limiter = CreateLimiter(perUser: 1, perIp: 1, database);

        Assert.True(await limiter.TryAcquire("a", null, Address));
        Assert.True(await limiter.TryAcquire("b", null, Address));
    }

    [Fact]
    public async Task RefreshOnlyExtendsExistingEntries()
    {
        var database = Substitute.For<IDatabase>();
        var batch = Substitute.For<IBatch>();
        database.CreateBatch(Arg.Any<object?>()).Returns(batch);
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>()).Returns(RedisResult.Create(1));
        var limiter = CreateLimiter(perUser: 5, perIp: 5, database);

        await limiter.TryAcquire("a", null, Address);
        await limiter.TryAcquire("b", null, Address);
        await limiter.TryAcquire("c", null, Address);
        await limiter.Release("c");

        await limiter.RefreshLeases(CancellationToken.None);

        await batch.Received(1).SortedSetAddAsync("hub-connections:ip:192.0.2.10", "a", Arg.Any<double>(),
            SortedSetWhen.Exists, Arg.Any<CommandFlags>());
        await batch.Received(1).SortedSetAddAsync("hub-connections:ip:192.0.2.10", "b", Arg.Any<double>(),
            SortedSetWhen.Exists, Arg.Any<CommandFlags>());
        await batch.DidNotReceive().SortedSetAddAsync(Arg.Any<RedisKey>(), (RedisValue)"c", Arg.Any<double>(),
            Arg.Any<SortedSetWhen>(), Arg.Any<CommandFlags>());
        await batch.Received(1).KeyExpireAsync("hub-connections:ip:192.0.2.10",
            Arg.Is<TimeSpan?>(HubConnectionLimiter.LeaseDuration), Arg.Any<ExpireWhen>(), Arg.Any<CommandFlags>());
        batch.Received(1).Execute();
    }

    private static HubConnectionLimiter CreateLimiter(int perUser, int perIp, IDatabase? database = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NotificationConnectionLimits:PerUser"] = perUser.ToString(),
            ["NotificationConnectionLimits:PerIP"] = perIp.ToString(),
        }).Build();

        IConnectionMultiplexer? redis = null;
        if (database != null)
        {
            redis = Substitute.For<IConnectionMultiplexer>();
            redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);
        }

        return new HubConnectionLimiter(configuration, NullLogger<HubConnectionLimiter>.Instance, redis);
    }
}
