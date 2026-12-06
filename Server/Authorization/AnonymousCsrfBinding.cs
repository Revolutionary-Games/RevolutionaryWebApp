namespace RevolutionaryWebApp.Server.Authorization;

using System;
using System.Net;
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

        // All loopback addresses are the same machine. Browsers may reach "localhost" over IPv4 for one request
        // and IPv6 for another, so these need to be treated as the same address.
        var addressText = IPAddress.IsLoopback(address) ? "loopback" : address.ToString();

        return Convert.ToHexStringLower(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes($"anonymous-csrf:{addressText}")));
    }
}
