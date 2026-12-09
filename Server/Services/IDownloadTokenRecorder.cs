namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Authorization;
using CdnStatistics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Shared.Models.Enums;
using StackExchange.Redis;

/// <summary>
///   Records who download tokens have been given to, so that download abuse alerts can show who shared a link.
///   Tokens are short-lived so this info is only stored in Redis.
/// </summary>
public interface IDownloadTokenRecorder
{
    public void RecordIssuedToken(string token, string path, long? fileSize, DateTime expiresAt);

    /// <summary>
    ///   Gets info on issued tokens
    /// </summary>
    /// <param name="tokenHashes">Hashes of the tokens to look up</param>
    /// <returns>Found token info by token hash</returns>
    public Task<Dictionary<string, IssuedDownloadTokenInfo>> GetIssuedTokens(IReadOnlyCollection<string> tokenHashes);
}

public class IssuedDownloadTokenInfo
{
    public long? UserId { get; set; }

    /// <summary>
    ///   Anonymized address the token was issued to
    /// </summary>
    public string? Address { get; set; }

    public string Path { get; set; } = string.Empty;

    public long? FileSize { get; set; }

    public DateTime IssuedAt { get; set; }

    public DateTime ExpiresAt { get; set; }
}

public class DownloadTokenRecorder : IDownloadTokenRecorder
{
    private const string KeyPrefix = "cdn-download-token:";

    private readonly ILogger<DownloadTokenRecorder> logger;
    private readonly IHttpContextAccessor httpContextAccessor;
    private readonly IDatabase? database;
    private readonly TimeSpan keepAfterExpiry;
    private readonly bool enabled;

    public DownloadTokenRecorder(ILogger<DownloadTokenRecorder> logger, IHttpContextAccessor httpContextAccessor,
        CdnLogSettings settings, IConnectionMultiplexer? redis = null)
    {
        this.logger = logger;
        this.httpContextAccessor = httpContextAccessor;
        database = redis?.GetDatabase();
        keepAfterExpiry = TimeSpan.FromHours(Math.Max(1, settings.DownloadAbuse.IssuedTokenKeepHours));

        // Only record when download zones are being monitored as otherwise this data would be unused
        enabled = settings.Enabled && settings.Zones.Any(z => z.Type == CdnZoneType.Download);
    }

    public void RecordIssuedToken(string token, string path, long? fileSize, DateTime expiresAt)
    {
        if (database == null || !enabled)
            return;

        try
        {
            var context = httpContextAccessor.HttpContext;

            var info = new IssuedDownloadTokenInfo
            {
                UserId = context?.AuthenticatedUser()?.Id,
                Address = CdnLogClassifier.GetIpPrefix(context?.Connection.RemoteIpAddress),
                Path = path,
                FileSize = fileSize,
                IssuedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt,
            };

            var expiry = expiresAt - DateTime.UtcNow + keepAfterExpiry;

            // This doesn't need to be waited for, losing some of this info is not critical
            database.StringSet(KeyPrefix + CdnLogClassifier.HashToken(token), JsonSerializer.Serialize(info),
                expiry, flags: CommandFlags.FireAndForget);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to record issued download token");
        }
    }

    public async Task<Dictionary<string, IssuedDownloadTokenInfo>> GetIssuedTokens(
        IReadOnlyCollection<string> tokenHashes)
    {
        var result = new Dictionary<string, IssuedDownloadTokenInfo>();

        if (database == null || tokenHashes.Count < 1)
            return result;

        var hashes = tokenHashes.ToList();

        try
        {
            var values = await database.StringGetAsync(hashes.Select(h => (RedisKey)(KeyPrefix + h)).ToArray());

            for (int i = 0; i < hashes.Count; ++i)
            {
                if (values[i].IsNullOrEmpty)
                    continue;

                var info = JsonSerializer.Deserialize<IssuedDownloadTokenInfo>(values[i].ToString());
                if (info != null)
                    result[hashes[i]] = info;
            }
        }
        catch (Exception e) when (e is RedisException or TimeoutException or JsonException)
        {
            logger.LogError(e, "Failed to read issued download token info");
        }

        return result;
    }
}
