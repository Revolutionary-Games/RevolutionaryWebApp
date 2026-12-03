namespace RevolutionaryWebApp.Server.Tests.Authorization.Tests;

using System;
using System.Net;
using System.Threading.Tasks;
using Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;
using NSubstitute;
using Server.Authorization;
using Server.Models;
using Server.Services;
using Shared;
using TestUtilities.Utilities;
using Xunit;

public class CookieAuthenticationTests : IClassFixture<SimpleFewUsersDatabase>
{
    private readonly ApplicationDbContext database;
    private readonly SimpleFewUsersDatabase users;

    public CookieAuthenticationTests(SimpleFewUsersDatabase fixture)
    {
        users = fixture;
        database = fixture.Database;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CookieAuthentication_ExpiredSessionsAreNeverRefreshed(bool idleExpiry)
    {
        using var fixture = new EditableInMemoryDatabaseFixture(Guid.NewGuid().ToString());
        var db = fixture.Database;
        var now = DateTime.UtcNow;
        var lastUsed = idleExpiry ? now.AddSeconds(-AppInfo.SessionExpirySeconds - 1) : now;
        var expiredSession = new Session
        {
            User = new User("expiry@example.test", "Expired"),
            LastUsed = lastUsed,
            StartedAt = idleExpiry ? lastUsed : now.AddSeconds(-AppInfo.AbsoluteMaxSessionDuration - 1),
        };
        await db.Sessions.AddAsync(expiredSession);
        await db.SaveChangesAsync();

        var (user, session) = await UserFromCookiesHelper.GetUserFromSession(expiredSession.Id.ToString(),
            expiredSession.User!.Id, db, clientAddress: IPAddress.Loopback);

        Assert.Null(user);
        Assert.Null(session);
        Assert.Null(await UserFromCookiesHelper.GetUserFromSession(expiredSession, db,
            clientAddress: IPAddress.Loopback));
        Assert.Equal(lastUsed, expiredSession.LastUsed);
    }

    [Fact]
    public async Task CookieAuthentication_CSRFNotNeededWithoutCookies()
    {
        var csrfMock = Substitute.For<ITokenVerifier>();
        csrfMock.IsValidCSRFToken(ArgExtension.IsNotNull<string>(), null, false).Returns(false);

        using var host = await new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        // ReSharper disable once AccessToDisposedClosure
                        services.AddSingleton(database);
                        services.AddSingleton(csrfMock);
                        services.AddSingleton<CustomMemoryCache>();
                        services.AddScoped<TokenOrCookieAuthenticationMiddleware>();
                        services.AddScoped<CSRFCheckerMiddleware>();

                        services.AddControllers();
                        services.AddRouting();
                    })
                    .Configure(app =>
                    {
                        app.UseMiddleware<TokenOrCookieAuthenticationMiddleware>();
                        app.UseMiddleware<CSRFCheckerMiddleware>();
                        app.UseRouting();
                        app.UseEndpoints(endpoints => { endpoints.MapControllers(); });
                    });
            })
            .StartAsync();

        var response = await host.GetTestClient().GetAsync("/dummy");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task CookieAuthentication_CSRFIsNeeded()
    {
        var csrfMock = Substitute.For<ITokenVerifier>();
        csrfMock.IsValidCSRFToken(ArgExtension.IsNotNull<string>(), null, false).Returns(false);

        using var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(database);
                        services.AddSingleton(csrfMock);
                        services.AddSingleton<CustomMemoryCache>();
                        services.AddScoped<TokenOrCookieAuthenticationMiddleware>();
                        services.AddScoped<CSRFCheckerMiddleware>();

                        services.AddControllers();
                        services.AddRouting();
                    })
                    .Configure(app =>
                    {
                        app.UseMiddleware<TokenOrCookieAuthenticationMiddleware>();
                        app.UseMiddleware<CSRFCheckerMiddleware>();
                        app.UseRouting();
                        app.UseEndpoints(endpoints => { endpoints.MapControllers(); });
                    });
            })
            .Build();

        await host.StartAsync();
        var server = host.GetTestServer();

        var requestBuilder = server.CreateRequest(new Uri(server.BaseAddress, "/dummy").ToString());
        requestBuilder.AddHeader(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={users.SessionId1}:1");

        var response = await requestBuilder.GetAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();

        Assert.Contains("CSRF", content);
    }

    [Fact]
    public async Task CookieAuthentication_CSRFIsAccepted()
    {
        var csrfValue = "dummyCSRFString";

        var user = await database.Users.FindAsync(1L);
        Assert.NotNull(user);

        var csrfMock = Substitute.For<ITokenVerifier>();
        csrfMock.IsValidCSRFToken(csrfValue, user, true).Returns(true);

        using var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(database);
                        services.AddSingleton(csrfMock);
                        services.AddSingleton<CustomMemoryCache>();
                        services.AddScoped<TokenOrCookieAuthenticationMiddleware>();
                        services.AddScoped<CSRFCheckerMiddleware>();

                        services.AddControllers();
                        services.AddRouting();
                    })
                    .Configure(app =>
                    {
                        app.UseMiddleware<TokenOrCookieAuthenticationMiddleware>();
                        app.UseMiddleware<CSRFCheckerMiddleware>();
                        app.UseRouting();
                        app.UseEndpoints(endpoints => { endpoints.MapControllers(); });
                    });
            })
            .Build();

        await host.StartAsync();
        var server = host.GetTestServer();

        var requestBuilder = server.CreateRequest(new Uri(server.BaseAddress, "/dummy").ToString());
        requestBuilder.AddHeader(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={users.SessionId1}:{user.Id}");
        requestBuilder.AddHeader("X-CSRF-Token", csrfValue);

        var response = await requestBuilder.GetAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        csrfMock.Received().IsValidCSRFToken(csrfValue, user, true);
    }

    [Fact]
    public async Task CookieAuthentication_AuthorizationWorks()
    {
        var csrfValue = "dummyCSRFString";

        var user = await database.Users.FindAsync(1L);
        Assert.NotNull(user);

        var csrfMock = Substitute.For<ITokenVerifier>();
        csrfMock.IsValidCSRFToken(csrfValue, user, true).Returns(true);

        using var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(database);
                        services.AddSingleton(csrfMock);
                        services.AddSingleton<CustomMemoryCache>();
                        services.AddScoped<TokenOrCookieAuthenticationMiddleware>();
                        services.AddScoped<CSRFCheckerMiddleware>();

                        services.AddControllers();
                        services.AddRouting();
                    })
                    .Configure(app =>
                    {
                        app.UseMiddleware<TokenOrCookieAuthenticationMiddleware>();
                        app.UseMiddleware<CSRFCheckerMiddleware>();
                        app.UseRouting();
                        app.UseEndpoints(endpoints => { endpoints.MapControllers(); });
                    });
            })
            .Build();

        await host.StartAsync();
        var server = host.GetTestServer();

        var requestBuilder = server.CreateRequest(new Uri(server.BaseAddress, "/dummy").ToString());
        requestBuilder.AddHeader(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={users.SessionId1}:{user.Id}");
        requestBuilder.AddHeader("X-CSRF-Token", csrfValue);

        var response = await requestBuilder.GetAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        csrfMock.Received().IsValidCSRFToken(csrfValue, user, true);
    }
}
