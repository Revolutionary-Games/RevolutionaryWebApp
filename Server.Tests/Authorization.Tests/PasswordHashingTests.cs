namespace RevolutionaryWebApp.Server.Tests.Authorization.Tests;

using Server.Authorization;
using Xunit;

public class PasswordHashingTests
{
    // Hashed strings have nonsense in them
    // ReSharper disable StringLiteralTypo
    private const string LegacyHash =
        "AQIDBAUGBwg=:9CtRsYKuet+gr6NRVnrIjd37nKwH1sTCEI3kdt8i5N0oJF+n1JUR3Idy2SuU1+zi";

    // ReSharper restore StringLiteralTypo

    [Fact]
    public void PasswordHashing_KnownPasswordHashMatches()
    {
        byte[] salt = { 1, 2, 3, 4, 5, 6, 7, 8 };

        var hashed = Passwords.CreateSaltedPasswordHash("test1234", salt);

        Assert.StartsWith($"v2:{Passwords.CurrentHashingIterations}:AQIDBAUGBwg=:", hashed);
        Assert.Equal(hashed, Passwords.CreateSaltedPasswordHash("test1234", salt));
        Assert.True(Passwords.CheckPassword(hashed, "test1234"));
        Assert.False(Passwords.NeedsRehash(hashed));
    }

    [Fact]
    public void PasswordHashing_LegacyHashStillVerifies()
    {
        Assert.True(Passwords.CheckPassword(LegacyHash, "test1234"));
        Assert.False(Passwords.CheckPassword(LegacyHash, "test12345"));
        Assert.True(Passwords.NeedsRehash(LegacyHash));
    }

    [Fact]
    public void PasswordHashing_LowIterationVersionedHashNeedsRehash()
    {
        Assert.True(Passwords.NeedsRehash("v2:1000:AQIDBAUGBwg=:AAAA"));
    }

    [Fact]
    public void PasswordHashing_MalformedHashIsRejected()
    {
        Assert.Throws<System.ArgumentException>(() => Passwords.CheckPassword("v3:1:2:3", "test1234"));
        Assert.Throws<System.ArgumentException>(() =>
            Passwords.CheckPassword("v2:999999999:AQIDBAUGBwg=:AAAA", "test1234"));
    }

    [Fact]
    public void PasswordHashing_DifferentSaltsHaveDifferentResults()
    {
        byte[] salt1 = { 1, 2, 3, 4, 5, 6, 7, 8 };
        byte[] salt2 = { 2, 2, 3, 4, 5, 6, 7, 8 };

        Assert.NotEqual(Passwords.CreateSaltedPasswordHash("test1234", salt1),
            Passwords.CreateSaltedPasswordHash("test1234", salt2));
    }

    [Fact]
    public void PasswordHashing_AutomaticallyGeneratedSaltsAreDifferent()
    {
        var result1 = Passwords.CreateSaltedPasswordHash("test1234");
        var result2 = Passwords.CreateSaltedPasswordHash("test1234");
        var result3 = Passwords.CreateSaltedPasswordHash("test1234");

        if (result1 == result2 && result2 == result3)
            Assert.Fail("subsequently created hashes without set salt should be different");
    }

    [Fact]
    public void PasswordHashing_PasswordVerificationWorks()
    {
        var hashed = Passwords.CreateSaltedPasswordHash("test1234");

        Assert.True(Passwords.CheckPassword(hashed, "test1234"));
        Assert.False(Passwords.CheckPassword(hashed, "test12345"));
        Assert.False(Passwords.CheckPassword(hashed, "test123"));
    }
}
