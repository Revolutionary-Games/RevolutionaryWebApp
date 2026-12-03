namespace RevolutionaryWebApp.Server.Authorization;

using System;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;

/// <summary>
///   Versioned password hashing. Current format: "v2:iterations:salt:hash" (salt and hash in base64). The legacy
///   format "salt:hash" (10,000 iterations, 384-bit output) is still accepted, but such hashes should be upgraded
///   with <see cref="NeedsRehash"/> on a successful login.
/// </summary>
public class Passwords
{
    /// <summary>
    ///   OWASP recommended iteration count for PBKDF2-HMAC-SHA256
    /// </summary>
    public const int CurrentHashingIterations = 600000;

    // 16 bytes of salt
    private const int SaltLength = 16;

    private const string CurrentVersionPrefix = "v2";

    /// <summary>
    ///   Output length matches the SHA-256 block size. A longer output would double the work for the server without
    ///   making brute-forcing harder (an attacker can check just the first block).
    /// </summary>
    private const int CurrentHashBytes = 32;

    private const int LegacyHashingIterations = 10000;
    private const int LegacyHashBytes = 384 / 8;

    /// <summary>
    ///   Don't let a corrupted (or malicious) stored hash cause an extremely long running hash computation
    /// </summary>
    private const int MaxAllowedIterations = 10000000;

    /// <summary>
    ///   If you develop your own app based on RevolutionaryWebApp you'll want to change this
    /// </summary>
    private static readonly byte[] Pepper = { 49, 227, 73, 64, 254, 28, 52, 20 };

    /// <summary>
    ///   Creates a salted password from the given password string
    /// </summary>
    /// <param name="password">The password string to set as the password</param>
    /// <returns>The versioned hash string to store</returns>
    public static string CreateSaltedPasswordHash(string password)
    {
        return CreateSaltedPasswordHash(password, RandomNumberGenerator.GetBytes(SaltLength));
    }

    public static string CreateSaltedPasswordHash(string password, byte[] salt)
    {
        var hash = Hash(password, salt, CurrentHashingIterations, CurrentHashBytes);

        return string.Join(':', CurrentVersionPrefix,
            CurrentHashingIterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public static bool CheckPassword(string saltedHash, string passwordAttempt)
    {
        var parts = saltedHash.Split(':');

        byte[] salt;
        byte[] expected;
        int iterations;

        if (parts.Length == 2)
        {
            // Legacy format
            salt = Convert.FromBase64String(parts[0]);
            expected = Convert.FromBase64String(parts[1]);
            iterations = LegacyHashingIterations;
        }
        else if (parts.Length == 4 && parts[0] == CurrentVersionPrefix)
        {
            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) ||
                iterations < 1 || iterations > MaxAllowedIterations)
            {
                throw new ArgumentException("salted password iteration count is invalid");
            }

            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        else
        {
            throw new ArgumentException("salted password format is wrong");
        }

        if (expected.Length < 1)
            throw new ArgumentException("salted password hash is empty");

        var attemptHash = Hash(passwordAttempt, salt, iterations, expected.Length);

        return CryptographicOperations.FixedTimeEquals(attemptHash, expected);
    }

    /// <summary>
    ///   Checks if a stored hash uses old parameters and should be replaced (after the password has been verified)
    /// </summary>
    public static bool NeedsRehash(string saltedHash)
    {
        var parts = saltedHash.Split(':');

        if (parts.Length != 4 || parts[0] != CurrentVersionPrefix)
            return true;

        return !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) ||
            iterations < CurrentHashingIterations;
    }

    private static byte[] Hash(string password, byte[] salt, int iterations, int length)
    {
        return KeyDerivation.Pbkdf2(password, CreateCombinedSaltPepper(salt), KeyDerivationPrf.HMACSHA256, iterations,
            length);
    }

    private static byte[] CreateCombinedSaltPepper(byte[] salt)
    {
        byte[] combined = new byte[salt.Length + Pepper.Length];

        Array.Copy(salt, 0, combined, 0, salt.Length);
        Array.Copy(Pepper, 0, combined, salt.Length, Pepper.Length);
        return combined;
    }
}
