namespace RevolutionaryWebApp.Server.Tests.Authorization.Tests;

using System;
using System.Net;
using System.Threading.Tasks;
using Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Authorization;
using Server.Controllers;
using Server.Models;
using Server.Services;
using Shared.Models;
using Shared.Models.Enums;
using Xunit;

public class APIKeyEndpointScopeTests
{
    [Theory]
    [InlineData("Launcher", "CheckStatus", true)]
    [InlineData("LFSFileDownload", "Download", false)]
    public async Task LauncherCredentialsRequireEndpointOptIn(string controller, string action, bool allowed)
    {
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services => services.AddControllers().AddApplicationPart(typeof(LauncherController)
                .Assembly))
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).StartAsync();

        var endpoint = Assert.Single(host.Services.GetRequiredService<EndpointDataSource>().Endpoints, endpoint =>
        {
            var descriptor = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            return descriptor?.ControllerName == controller && descriptor.ActionName == action;
        });

        using var fixture = new EditableInMemoryDatabaseFixture(Guid.NewGuid().ToString());
        var link = new LauncherLink
        {
            LinkCode = Guid.NewGuid().ToString(),
            User = new User("launcher@example.test", "Launcher User"),
            LastIp = IPAddress.Loopback.ToString(),
            CachedUserGroups = new CachedUserGroups(GroupType.Developer, GroupType.User),
        };
        await fixture.Database.LauncherLinks.AddAsync(link);
        await fixture.Database.SaveChangesAsync();

        var context = new DefaultHttpContext();
        context.SetEndpoint(endpoint);
        context.Request.Headers.Authorization = link.LinkCode;
        context.Connection.RemoteIpAddress = IPAddress.Loopback;

        var cache = new CustomMemoryCache();
        using var cacheLifetime = cache.Cache;
        var middleware = new TokenOrCookieAuthenticationMiddleware(
            NullLogger<TokenOrCookieAuthenticationMiddleware>.Instance, fixture.Database, cache);
        bool nextCalled = false;
        await middleware.InvokeAsync(context, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        Assert.Equal(allowed, nextCalled);
        Assert.Equal(allowed ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal(allowed ? 1 : 0, link.TotalApiCalls);
    }

    [Theory]
    [InlineData("CIProject", "Get", APIKeyScope.ContinuousIntegration)]
    [InlineData("CIProject", "GetSingle", APIKeyScope.ContinuousIntegration)]
    [InlineData("CIProject", "GetJob", APIKeyScope.ContinuousIntegration)]
    [InlineData("CIProject", "CreateNew", APIKeyScope.CIConfiguration)]
    [InlineData("CIProject", "DeleteResource", APIKeyScope.CIConfiguration)]
    [InlineData("CIProject", "RestoreResource", APIKeyScope.CIConfiguration)]
    [InlineData("CISecrets", "Get", APIKeyScope.CIConfiguration)]
    [InlineData("CIBuildManagement", "ReRunBuild", APIKeyScope.ContinuousIntegration)]
    [InlineData("CrashReport", "GetSingle", APIKeyScope.GameReports)]
    [InlineData("CrashReport", "ReProcessCrashDump", APIKeyScope.Tools)]
    [InlineData("ReleaseStats", "Get", APIKeyScope.PublicInfo)]
    [InlineData("ReleaseStats", "GetSingle", APIKeyScope.PublicInfo)]
    [InlineData("ReleaseStats", "GetConfiguration", APIKeyScope.Administration)]
    [InlineData("ReleaseStats", "Create", APIKeyScope.Administration)]
    [InlineData("PrecompiledObject", "GetSingleByName", APIKeyScope.PrecompiledObjects)]
    [InlineData("PrecompiledObject", "Create", APIKeyScope.PrecompiledObjects)]
    [InlineData("PrecompiledObjectVersion", "Get", APIKeyScope.PrecompiledObjects)]
    [InlineData("PrecompiledObjectVersion", "StartUpload", APIKeyScope.PrecompiledObjects)]
    [InlineData("WikiExport", "Get", APIKeyScope.Wiki)]
    [InlineData("WikiPages", "GetSingle", APIKeyScope.Wiki)]
    [InlineData("WikiPages", "UpdatePage", APIKeyScope.Wiki)]
    [InlineData("Pages", "GetSingle", APIKeyScope.Pages)]
    [InlineData("SuggestionsApi", "Create", APIKeyScope.Suggestions)]
    [InlineData("SuggestionsApi", "EditComment", APIKeyScope.Suggestions)]
    public async Task RoutingUsesExpectedScope(string controller, string action, APIKeyScope expectedScope)
    {
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services => services.AddControllers().AddApplicationPart(typeof(CIProjectController)
                .Assembly))
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).StartAsync();

        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints;
        var endpoint = Assert.Single(endpoints, endpoint =>
        {
            var descriptor = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            return descriptor?.ControllerName == controller && descriptor.ActionName == action;
        });

        Assert.Equal(expectedScope, endpoint.Metadata.GetMetadata<APIKeyScopeAttribute>()?.Scope);
    }
}
