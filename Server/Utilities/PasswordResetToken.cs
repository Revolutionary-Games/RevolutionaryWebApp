namespace RevolutionaryWebApp.Server.Utilities;

using System;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Models;

/// <summary>
///   Token used for password reset links. Binds the link to an account and its current credentials.
/// </summary>
public class PasswordResetToken
{
    public const string ProtectionPurpose = "PasswordResetToken.v2";
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(1);

    [JsonConstructor]
    public PasswordResetToken(long userId, string email, string passwordVersion)
    {
        UserId = userId;
        Email = email;
        PasswordVersion = passwordVersion;
    }

    public long UserId { get; }
    public string Email { get; }
    public string PasswordVersion { get; }

    public static PasswordResetToken ForUser(User user)
    {
        return new PasswordResetToken(user.Id, user.Email, GetPasswordVersion(user));
    }

    public static PasswordResetToken? TryToLoadFromString(ITimeLimitedDataProtector dataProtector, string tokenStr)
    {
        try
        {
            var unprotected = dataProtector.Unprotect(tokenStr);
            return JsonSerializer.Deserialize<PasswordResetToken>(unprotected);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToEncodedString(ITimeLimitedDataProtector dataProtector, TimeSpan? lifetime = null)
    {
        var payload = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        });

        return dataProtector.Protect(payload, lifetime ?? DefaultLifetime);
    }

    public bool Matches(User user)
    {
        return user.Id == UserId && user.Email == Email && GetPasswordVersion(user) == PasswordVersion;
    }

    private static string GetPasswordVersion(User user)
    {
        // Password changes always generate a fresh salt, even when the new password is the same.
        return SelectByHashedProperty.HashForDatabaseValue(user.PasswordHash ?? string.Empty);
    }
}
