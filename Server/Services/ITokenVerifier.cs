namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Models;

public interface ITokenVerifier
{
    /// <summary>
    ///   Checks that a CSRF token is valid
    /// </summary>
    /// <param name="tokenString">The token to check</param>
    /// <param name="requiredUser">The user the token must belong to</param>
    /// <param name="verifyUser">When false the token owner is not checked against requiredUser</param>
    /// <param name="requestContext">
    ///   The request the token was sent with, used for checking anonymous token address binding. When null the
    ///   current request from IHttpContextAccessor is used. SignalR hubs need to pass this as the accessor does not
    ///   provide the hub connection's request.
    /// </param>
    public bool IsValidCSRFToken(string tokenString, User? requiredUser, bool verifyUser = true,
        HttpContext? requestContext = null);
}

public interface ITokenGenerator
{
    public string GenerateCSRFToken(User? user);
    public DateTime GetCSRFTokenExpiry();
}

public abstract class JwtBase
{
    protected const string Issuer = "RevolutionaryWebApp";
    protected readonly byte[] CSRFSecret;

    protected JwtBase(IConfiguration configuration)
    {
        string secret = configuration["CSRF:Secret"] ?? throw new ArgumentException("Missing CSRF token secret");

        if (string.IsNullOrEmpty(secret))
            throw new ArgumentException("Empty CSRF token secret defined");

        CSRFSecret = Encoding.UTF8.GetBytes(secret);
    }

    protected string UserIdFromPotentiallyNull(User? user)
    {
        if (user == null)
            return "null";

        return user.Id.ToString();
    }
}

public class TokenGenerator : JwtBase, ITokenGenerator
{
    private readonly int csrfExpiry;
    private readonly SigningCredentials signingCredentials;
    private readonly IHttpContextAccessor httpContext;

    public TokenGenerator(IConfiguration configuration, IHttpContextAccessor httpContext) : base(configuration)
    {
        this.httpContext = httpContext;
        csrfExpiry = configuration.GetValue<int>("CSRF:Expiry");

        signingCredentials = new SigningCredentials(new SymmetricSecurityKey(CSRFSecret),
            SecurityAlgorithms.HmacSha256Signature);
    }

    public string GenerateCSRFToken(User? user)
    {
        var claims = new List<Claim>
        {
            new("LoggedIn", user != null ? "true" : "false"),
            new("UserId", UserIdFromPotentiallyNull(user)),
        };

        if (user != null)
        {
            // User tokens are rendered into pages together with private profile data, so those pages must never be
            // stored in any cache
            httpContext.HttpContext?.Response.Headers.CacheControl = "private, no-store";
        }
        else
        {
            // Anonymous tokens are bound to the client address (no cookies are issued to anonymous visitors)
            var binding = AnonymousCsrfBinding.GetBinding(httpContext.HttpContext, CSRFSecret);
            if (binding != null)
            {
                claims.Add(new Claim(AnonymousCsrfBinding.BindingClaim, binding));

                // Address-bound tokens are rendered into the page, so it must not be stored in shared caches
                httpContext.HttpContext!.Response.Headers.CacheControl = "private, no-store";
            }
        }

        var token = new JwtSecurityToken(Issuer, string.Empty, claims, null, GetCSRFTokenExpiry(),
            signingCredentials);

        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);
        return tokenString;
    }

    public DateTime GetCSRFTokenExpiry()
    {
        return DateTime.UtcNow + TimeSpan.FromSeconds(csrfExpiry);
    }
}

public class TokenVerifier : JwtBase, ITokenVerifier
{
    private readonly ILogger<TokenVerifier> logger;

    private readonly TokenValidationParameters validationParameters;
    private readonly IHttpContextAccessor httpContext;

    public TokenVerifier(IConfiguration configuration, ILogger<TokenVerifier> logger, IHttpContextAccessor httpContext)
        : base(configuration)
    {
        this.logger = logger;
        this.httpContext = httpContext;

        validationParameters = CreateValidationParameters(CSRFSecret, Issuer);
    }

    public static TokenValidationParameters CreateValidationParameters(byte[] secret, string issuer)
    {
        return new()
        {
            // The default seems to allow a bit expired tokens, so a more strict check is used
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                var now = DateTime.UtcNow;

                if (notBefore > now)
                    return false;

                // Expires is required
                if (expires == null || expires < now)
                    return false;

                return true;
            },
            ValidateIssuer = true,
            ValidateAudience = false,
            ValidIssuer = issuer,
            IssuerSigningKey = new SymmetricSecurityKey(secret),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256Signature },
        };
    }

    public bool IsValidCSRFToken(string tokenString, User? requiredUser, bool verifyUser = true,
        HttpContext? requestContext = null)
    {
        var tokenHandler = new JwtSecurityTokenHandler();

        try
        {
            var principal = tokenHandler.ValidateToken(tokenString, validationParameters, out var validatedToken);

            if (validatedToken == null)
                return false;

            var claimUserId = principal.Claims.First(c => c.Type == "UserId").Value;
            if (claimUserId == "null")
            {
                var binding = AnonymousCsrfBinding.GetBinding(requestContext ?? httpContext.HttpContext, CSRFSecret);
                if (binding == null || principal.FindFirst(AnonymousCsrfBinding.BindingClaim)?.Value != binding)
                {
                    logger.LogWarning("Anonymous CSRF token is not valid for the request's client address");
                    return false;
                }
            }

            if (verifyUser)
            {
                // In some rare cases (like signup), we don't really care who is making the request
                var requiredId = UserIdFromPotentiallyNull(requiredUser);
                if (claimUserId != requiredId)
                {
                    throw new ArgumentException($"UserId contained in token ({claimUserId}) doesn't " +
                        $"match required user id ({requiredId})");
                }
            }
        }
        catch (Exception e)
        {
            // Maybe would be nice to catch only the specific exceptions that indicate specific problems...
            logger.LogWarning(e, "Invalid CSRF token was checked");
            return false;
        }

        return true;
    }
}
