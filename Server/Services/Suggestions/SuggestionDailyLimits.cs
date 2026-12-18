namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Shared;
using StackExchange.Redis;

/// <summary>
///   Hard per-user daily caps on suggestion creation, voting and commenting. The counters are kept in Redis (per
///   UTC day) when available, otherwise today's database rows are counted.
/// </summary>
public class SuggestionDailyLimits
{
    private static readonly TimeSpan CounterLifetime = TimeSpan.FromHours(48);

    private readonly ApplicationDbContext database;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<SuggestionDailyLimits> logger;
    private readonly IConnectionMultiplexer? redis;

    public SuggestionDailyLimits(ApplicationDbContext database, TimeProvider timeProvider,
        ILogger<SuggestionDailyLimits> logger, IConnectionMultiplexer? redis = null)
    {
        this.database = database;
        this.timeProvider = timeProvider;
        this.logger = logger;
        this.redis = redis;
    }

    public static int GetLimit(SuggestionLimitKind kind)
    {
        return kind switch
        {
            SuggestionLimitKind.Suggestion => AppInfo.MaxSuggestionsPerDay,
            SuggestionLimitKind.Vote => AppInfo.MaxSuggestionVotesPerDay,
            SuggestionLimitKind.Comment => AppInfo.MaxSuggestionCommentsPerDay,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    public static string GetLimitReachedMessage(SuggestionLimitKind kind)
    {
        return kind switch
        {
            SuggestionLimitKind.Suggestion =>
                $"You have reached the daily limit of {AppInfo.MaxSuggestionsPerDay} new suggestions. " +
                "Please come back tomorrow to post more.",
            SuggestionLimitKind.Vote =>
                $"You have reached the daily limit of {AppInfo.MaxSuggestionVotesPerDay} votes. " +
                "Please come back tomorrow to vote again.",
            SuggestionLimitKind.Comment =>
                $"You have reached the daily limit of {AppInfo.MaxSuggestionCommentsPerDay} comments. " +
                "Please come back tomorrow to comment more.",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    /// <summary>
    ///   Reserves one action of the given kind for the user. If the action then doesn't happen,
    ///   <see cref="Release"/> must be called.
    /// </summary>
    /// <returns>True if reserved, false if the daily limit is reached</returns>
    public async Task<bool> TryReserve(SuggestionLimitKind kind, long userId, CancellationToken cancellationToken)
    {
        var limit = GetLimit(kind);

        if (redis != null)
        {
            try
            {
                var key = GetKey(kind, userId);
                var redisDatabase = redis.GetDatabase();
                var count = await redisDatabase.StringIncrementAsync(key);

                if (count == 1)
                    await redisDatabase.KeyExpireAsync(key, CounterLifetime);

                if (count <= limit)
                    return true;

                await redisDatabase.StringDecrementAsync(key);
                return false;
            }
            catch (RedisException e)
            {
                logger.LogWarning(e, "Failed to use Redis for suggestion daily limits, falling back to database");
            }
        }

        return await CountFromDatabase(kind, userId, cancellationToken) < limit;
    }

    /// <summary>
    ///   Undoes a <see cref="TryReserve"/> when the action failed
    /// </summary>
    public async Task Release(SuggestionLimitKind kind, long userId)
    {
        if (redis == null)
            return;

        try
        {
            await redis.GetDatabase().StringDecrementAsync(GetKey(kind, userId));
        }
        catch (RedisException e)
        {
            logger.LogWarning(e, "Failed to release suggestion daily limit reservation");
        }
    }

    private RedisKey GetKey(SuggestionLimitKind kind, long userId)
    {
        var day = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return new RedisKey($"Suggestions:Daily:{kind}:{userId}:{day}");
    }

    private async Task<int> CountFromDatabase(SuggestionLimitKind kind, long userId,
        CancellationToken cancellationToken)
    {
        var startOfDay = timeProvider.GetUtcNow().UtcDateTime.Date;

        // Note that unlike the Redis counters, this fallback refunds removed votes as their rows are deleted
        return kind switch
        {
            SuggestionLimitKind.Suggestion => await database.Suggestions
                .CountAsync(s => s.AuthorId == userId && s.CreatedAt >= startOfDay, cancellationToken),
            SuggestionLimitKind.Vote => await database.SuggestionVotes
                .CountAsync(v => v.UserId == userId && v.CreatedAt >= startOfDay, cancellationToken),
            SuggestionLimitKind.Comment => await database.SuggestionComments
                .CountAsync(c => c.AuthorId == userId && c.CreatedAt >= startOfDay, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }
}
