namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Models;
using StackExchange.Redis;

/// <summary>
///   Counts open hub connections in Redis so that the limit applies across all server instances. Each connection is
///   stored in a sorted set with its lease expiry time as the score, so connections left behind by a crashed server
///   stop counting once their lease runs out. Without Redis the counts are kept only in this process.
/// </summary>
public class HubConnectionLimiter : IHubConnectionLimiter
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(10);

    private const int DefaultUserLimit = 50;
    private const int DefaultIpLimit = 30;

    /// <summary>
    ///   Removes expired entries, checks the limit and adds the new connection as a single atomic operation.
    ///   ARGV: now, lease expiry, limit, connection id, key TTL in seconds
    /// </summary>
    private const string AcquireScript = """
                                         redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', ARGV[1])
                                         if redis.call('ZCARD', KEYS[1]) >= tonumber(ARGV[3]) then
                                             return 0
                                         end
                                         redis.call('ZADD', KEYS[1], ARGV[2], ARGV[4])
                                         redis.call('EXPIRE', KEYS[1], ARGV[5])
                                         return 1
                                         """;

    /// <summary>
    ///   The connections on this server that hold a slot, and the key each slot is counted under
    /// </summary>
    private readonly Dictionary<string, string> connectionKeys = new(StringComparer.Ordinal);

    /// <summary>
    ///   Slot counts per key, only used when Redis is not configured
    /// </summary>
    private readonly Dictionary<string, int> localCounts = new(StringComparer.Ordinal);

    private readonly Lock connectionsLock = new();
    private readonly IDatabase? database;
    private readonly ILogger<HubConnectionLimiter> logger;
    private readonly int userLimit;
    private readonly int ipLimit;

    public HubConnectionLimiter(IConfiguration configuration, ILogger<HubConnectionLimiter> logger,
        IConnectionMultiplexer? redis = null)
    {
        database = redis?.GetDatabase();
        this.logger = logger;

        userLimit = configuration.GetValue("NotificationConnectionLimits:PerUser", DefaultUserLimit);
        ipLimit = configuration.GetValue("NotificationConnectionLimits:PerIP", DefaultIpLimit);
    }

    /// <summary>
    ///   Gets the key that anonymous connections from an address are counted under. IPv6 addresses are grouped by
    ///   their /64 prefix as a single client usually has a whole /64 available.
    /// </summary>
    public static string GetAddressKey(IPAddress? address)
    {
        if (address == null)
            return "unknown";

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public async Task<bool> TryAcquire(string connectionId, User? user, IPAddress? address)
    {
        var key = user != null ?
            "hub-connections:user:" + user.Id.ToString(CultureInfo.InvariantCulture) :
            "hub-connections:ip:" + GetAddressKey(address);
        var limit = user != null ? userLimit : ipLimit;

        if (database == null)
            return TryAcquireLocally(connectionId, key, limit);

        bool allowed;

        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var leaseSeconds = (long)LeaseDuration.TotalSeconds;

            var result = await database.ScriptEvaluateAsync(AcquireScript, [key],
                [now, now + leaseSeconds, limit, connectionId, leaseSeconds]);
            allowed = (int)result == 1;
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            // Fail open so that a Redis problem does not break realtime updates for everyone
            logger.LogError(e, "Could not check hub connection limit, allowing connection");
            allowed = true;
        }

        if (allowed)
        {
            lock (connectionsLock)
            {
                connectionKeys[connectionId] = key;
            }
        }

        return allowed;
    }

    public async Task Release(string connectionId)
    {
        string? key;

        lock (connectionsLock)
        {
            if (!connectionKeys.Remove(connectionId, out key))
                return;

            if (database == null)
            {
                var remaining = localCounts.GetValueOrDefault(key) - 1;

                if (remaining > 0)
                {
                    localCounts[key] = remaining;
                }
                else
                {
                    localCounts.Remove(key);
                }

                return;
            }
        }

        try
        {
            await database.SortedSetRemoveAsync(key, connectionId);
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            // The entry expires once its lease runs out
            logger.LogError(e, "Could not release hub connection slot");
        }
    }

    public async Task RefreshLeases(CancellationToken cancellationToken)
    {
        if (database == null)
            return;

        KeyValuePair<string, string>[] connections;

        lock (connectionsLock)
        {
            connections = connectionKeys.ToArray();
        }

        if (connections.Length < 1)
            return;

        var expiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (long)LeaseDuration.TotalSeconds;

        var batch = database.CreateBatch();
        var tasks = new List<Task>(connections.Length + 1);

        // Only existing entries are updated, so a connection that is released at the same time is not added back
        foreach (var (connectionId, key) in connections)
            tasks.Add(batch.SortedSetAddAsync(key, connectionId, expiry, SortedSetWhen.Exists));

        foreach (var key in connections.Select(c => c.Value).Distinct())
            tasks.Add(batch.KeyExpireAsync(key, LeaseDuration));

        batch.Execute();
        await Task.WhenAll(tasks).WaitAsync(cancellationToken);
    }

    private bool TryAcquireLocally(string connectionId, string key, int limit)
    {
        lock (connectionsLock)
        {
            var count = localCounts.GetValueOrDefault(key);
            if (count >= limit)
                return false;

            localCounts[key] = count + 1;
            connectionKeys[connectionId] = key;
            return true;
        }
    }
}
