namespace RevolutionaryWebApp.Server.Authorization;

using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

/// <summary>
///   Binds CSRF tokens of anonymous (not logged-in) visitors to the client IP address. This intentionally does not
///   use cookies so that no cookies are issued to anonymous visitors. The address is only stored as a keyed hash in
///   the token.
/// </summary>
internal static class AnonymousCsrfBinding
{
    public const string BindingClaim = "AnonymousBinding";

    public static string? GetBinding(HttpContext? context, byte[] key)
    {
        var address = context?.Connection.RemoteIpAddress;
        if (address == null)
            return null;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        return Convert.ToHexStringLower(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes($"anonymous-csrf:{address}")));
    }
}
