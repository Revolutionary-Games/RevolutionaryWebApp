namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

/// <summary>
///   Single-use tokens for transferring a login session from the main site to the separate suggestions domain
///   (cookies can't be shared between the domains). The flow is:
///   <list type="number">
///     <item>
///       <description>
///         The suggestions domain sets a nonce cookie and redirects to the main site with the nonce
///       </description>
///     </item>
///     <item>
///       <description>
///         The main site (after login if needed) creates a token for the session and nonce and redirects back
///       </description>
///     </item>
///     <item>
///       <description>
///         The suggestions domain consumes the token, checks the nonce cookie matches (so that someone can't
///         log in another person with a token they received), and sets the session cookie
///       </description>
///     </item>
///   </list>
/// </summary>
public class SuggestionLoginHandoff
{
    public const string NonceCookieName = "SuggestionsLoginNonce";

    public static readonly TimeSpan TokenLifetime = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan NonceLifetime = TimeSpan.FromMinutes(15);

    private const string KeyPrefix = "Suggestions:LoginHandoff:";

    private readonly ILogger<SuggestionLoginHandoff> logger;
    private readonly IConnectionMultiplexer? redis;

    public SuggestionLoginHandoff(ILogger<SuggestionLoginHandoff> logger, IConnectionMultiplexer? redis = null)
    {
        this.logger = logger;
        this.redis = redis;
    }

    /// <summary>
    ///   True when the handoff can work (requires Redis to share the tokens between server instances)
    /// </summary>
    public bool Available => redis != null;

    public static string GenerateRandomValue()
    {
        return WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>
    ///   Checks that a nonce or token looks like a value from <see cref="GenerateRandomValue"/>
    /// </summary>
    public static bool IsWellFormed(string? value)
    {
        return value is { Length: 43 } && value.AsSpan().IndexOfAnyExcept(
            "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_") < 0;
    }

    /// <summary>
    ///   Creates a handoff token for a session cookie value
    /// </summary>
    /// <param name="sessionCookieValue">Value of the session cookie to transfer</param>
    /// <param name="nonce">Nonce that the receiving browser has in its nonce cookie</param>
    /// <returns>The token</returns>
    public async Task<string> CreateToken(string sessionCookieValue, string nonce)
    {
        if (redis == null)
            throw new InvalidOperationException("Redis is required for the suggestions login handoff");

        if (!IsWellFormed(nonce))
            throw new ArgumentException("Invalid nonce", nameof(nonce));

        var token = GenerateRandomValue();
        await redis.GetDatabase().StringSetAsync(KeyPrefix + token, nonce + "|" + sessionCookieValue,
            TokenLifetime);
        return token;
    }

    /// <summary>
    ///   Consumes a token (it can't be used again)
    /// </summary>
    /// <returns>The session cookie value or null if the token or nonce is not valid</returns>
    public async Task<string?> ConsumeToken(string? token, string? nonce)
    {
        if (redis == null || !IsWellFormed(token) || !IsWellFormed(nonce))
            return null;

        RedisValue value;
        try
        {
            value = await redis.GetDatabase().StringGetDeleteAsync(KeyPrefix + token);
        }
        catch (RedisException e)
        {
            logger.LogError(e, "Failed to read suggestions login handoff token");
            return null;
        }

        if (value.IsNullOrEmpty)
            return null;

        var parts = value.ToString().Split('|', 2);
        if (parts.Length != 2 || !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(parts[0]), System.Text.Encoding.ASCII.GetBytes(nonce!)))
        {
            logger.LogWarning("Suggestions login handoff token used with wrong nonce");
            return null;
        }

        return parts[1];
    }
}
