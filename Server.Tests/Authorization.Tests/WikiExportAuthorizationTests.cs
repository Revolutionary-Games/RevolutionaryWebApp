namespace RevolutionaryWebApp.Server.Tests.Authorization.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Server.Authorization;
using Server.Controllers.Pages;
using Server.Models;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Xunit;

public class WikiExportAuthorizationTests
{
    [Theory]
    [InlineData(new[] { GroupType.Admin }, null)]
    [InlineData(new[] { GroupType.Developer }, null)]
    [InlineData(new[] { GroupType.User, GroupType.WikiEditor }, typeof(ForbidResult))]
    [InlineData(new[] { GroupType.User, GroupType.SitePageEditor, GroupType.PostEditor }, typeof(ForbidResult))]
    [InlineData(new[] { GroupType.User }, typeof(ForbidResult))]
    [InlineData(new GroupType[0], typeof(UnauthorizedResult))]
    public async Task ExportIsOnlyAllowedForDevelopersAndAdmins(GroupType[] groups, Type? expectedResult)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity("Test")),
        };

        if (groups.Length > 0)
        {
            var user = new User("exporter@example.com", "Exporter");
            user.ForceResolveGroupsForTesting(new CachedUserGroups(groups));
            http.Items[AppInfo.CurrentUserMiddlewareKey] = user;
            http.Items[AppInfo.AuthenticationScopeRestrictionMiddleWareKey] = AuthenticationScopeRestriction.None;
        }

        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>());

        var filters = typeof(WikiExportController).GetCustomAttributes<AuthorizeBasicAccessLevelFilterAttribute>()
            .ToList();
        Assert.NotEmpty(filters);

        foreach (var filter in filters)
        {
            await filter.OnAuthorizationAsync(context);

            if (context.Result != null)
                break;
        }

        if (expectedResult == null)
        {
            Assert.Null(context.Result);
        }
        else
        {
            Assert.IsType(expectedResult, context.Result);
        }
    }

    [Fact]
    public void ExportRequiresWikiAPIKeyScope()
    {
        var scope = typeof(WikiExportController).GetCustomAttribute<APIKeyScopeAttribute>();
        Assert.NotNull(scope);
        Assert.Equal(APIKeyScope.Wiki, scope.Scope);
    }
}
