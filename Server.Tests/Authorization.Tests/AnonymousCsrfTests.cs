namespace RevolutionaryWebApp.Server.Tests.Authorization.Tests;

using System.Collections.Generic;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Models;
using Server.Services;
using Xunit;

public class AnonymousCsrfTests
{
    [Fact]
    public void AnonymousCsrfIsBoundToAddressWithoutIssuingCookies()
    {
        var issuingContext = new DefaultHttpContext();
        issuingContext.Request.Scheme = "https";
        issuingContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        var accessor = new HttpContextAccessor { HttpContext = issuingContext };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CSRF:Secret"] = "anonymous-antiforgery-test-secret-with-enough-bytes",
            ["CSRF:Expiry"] = "3600",
        }).Build();

        var verifier = new TokenVerifier(configuration, NullLogger<TokenVerifier>.Instance, accessor);
        var token = new TokenGenerator(configuration, accessor).GenerateCSRFToken(null);
        Assert.Equal(0, issuingContext.Response.Headers.SetCookie.Count);
        Assert.Equal("private, no-store", issuingContext.Response.Headers.CacheControl.ToString());

        var postingContext = new DefaultHttpContext();
        postingContext.Request.Scheme = "https";
        postingContext.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:192.0.2.1");
        accessor.HttpContext = postingContext;
        Assert.True(verifier.IsValidCSRFToken(token, null));

        postingContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.2");
        Assert.False(verifier.IsValidCSRFToken(token, null));

        postingContext.Connection.RemoteIpAddress = null;
        Assert.False(verifier.IsValidCSRFToken(token, null));

        accessor.HttpContext = null;
    }

    [Fact]
    public void AnonymousCsrfUsesExplicitRequestContextWhenAccessorHasNone()
    {
        var issuingContext = new DefaultHttpContext();
        issuingContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        var accessor = new HttpContextAccessor { HttpContext = issuingContext };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CSRF:Secret"] = "anonymous-antiforgery-test-secret-with-enough-bytes",
            ["CSRF:Expiry"] = "3600",
        }).Build();

        var verifier = new TokenVerifier(configuration, NullLogger<TokenVerifier>.Instance, accessor);
        var token = new TokenGenerator(configuration, accessor).GenerateCSRFToken(null);

        // Like in a SignalR hub, the accessor doesn't have the request
        accessor.HttpContext = null;

        var hubContext = new DefaultHttpContext();
        hubContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Assert.False(verifier.IsValidCSRFToken(token, null));
        Assert.True(verifier.IsValidCSRFToken(token, null, true, hubContext));

        hubContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.2");
        Assert.False(verifier.IsValidCSRFToken(token, null, true, hubContext));
    }

    [Fact]
    public void AnonymousCsrfTreatsAllLoopbackAddressesAsSame()
    {
        var issuingContext = new DefaultHttpContext();
        issuingContext.Connection.RemoteIpAddress = IPAddress.IPv6Loopback;
        var accessor = new HttpContextAccessor { HttpContext = issuingContext };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CSRF:Secret"] = "anonymous-antiforgery-test-secret-with-enough-bytes",
            ["CSRF:Expiry"] = "3600",
        }).Build();

        var verifier = new TokenVerifier(configuration, NullLogger<TokenVerifier>.Instance, accessor);
        var token = new TokenGenerator(configuration, accessor).GenerateCSRFToken(null);

        var postingContext = new DefaultHttpContext();
        postingContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        Assert.True(verifier.IsValidCSRFToken(token, null, true, postingContext));

        postingContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Assert.False(verifier.IsValidCSRFToken(token, null, true, postingContext));
    }

    [Fact]
    public void SignedInPageIsNotCacheable()
    {
        var context = new DefaultHttpContext();
        var accessor = new HttpContextAccessor { HttpContext = context };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CSRF:Secret"] = "anonymous-antiforgery-test-secret-with-enough-bytes",
            ["CSRF:Expiry"] = "3600",
        }).Build();

        new TokenGenerator(configuration, accessor).GenerateCSRFToken(new User("user@example.com", "user"));

        Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
    }
}
