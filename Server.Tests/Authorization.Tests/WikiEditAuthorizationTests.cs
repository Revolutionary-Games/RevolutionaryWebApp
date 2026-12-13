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

public class WikiEditAuthorizationTests
{
    public static TheoryData<GroupType[], Type?> EditAccessCases => new()
    {
        { [GroupType.Admin], null },
        { [GroupType.Developer], null },
        { [GroupType.User, GroupType.WikiEditor], null },
        { [GroupType.Developer, GroupType.WikiEditor], null },
        { [GroupType.User, GroupType.SitePageEditor, GroupType.PostEditor], typeof(ForbidResult) },
        { [GroupType.User], typeof(ForbidResult) },
        { [], typeof(UnauthorizedResult) },
    };

    [Theory]
    [MemberData(nameof(EditAccessCases))]
    public async Task WikiPagesAreEditableByDevelopersAndWikiEditors(GroupType[] groups, Type? expectedResult)
    {
        await CheckFilters(typeof(WikiPagesController).GetCustomAttributes<AuthorizeGroupMemberFilterAttribute>(),
            groups, expectedResult);
    }

    [Theory]
    [MemberData(nameof(EditAccessCases))]
    public async Task WikiCategoryListIsAccessibleToDevelopersAndWikiEditors(GroupType[] groups,
        Type? expectedResult)
    {
        await CheckFilters(
            typeof(WikiCategoriesController).GetCustomAttributes<AuthorizeGroupMemberFilterAttribute>(), groups,
            expectedResult);
    }

    [Theory]
    [MemberData(nameof(EditAccessCases))]
    public async Task WikiPreviewIsAccessibleToDevelopersAndWikiEditors(GroupType[] groups, Type? expectedResult)
    {
        var method = typeof(WikiController).GetMethod(nameof(WikiController.Preview));
        Assert.NotNull(method);

        await CheckFilters(method.GetCustomAttributes<AuthorizeGroupMemberFilterAttribute>(), groups,
            expectedResult);
    }

    [Theory]
    [InlineData(new[] { GroupType.Admin }, null)]
    [InlineData(new[] { GroupType.Developer }, null)]
    [InlineData(new[] { GroupType.Developer, GroupType.WikiEditor }, null)]
    [InlineData(new[] { GroupType.User, GroupType.WikiEditor }, typeof(ForbidResult))]
    [InlineData(new[] { GroupType.User }, typeof(ForbidResult))]
    [InlineData(new GroupType[0], typeof(UnauthorizedResult))]
    public async Task WikiFullTextSearchIsOnlyAccessibleToDevelopers(GroupType[] groups, Type? expectedResult)
    {
        var method = typeof(WikiPagesController).GetMethod(nameof(WikiPagesController.FullTextSearch));
        Assert.NotNull(method);

        // Class level filters run before the method ones
        var filters = typeof(WikiPagesController).GetCustomAttributes().OfType<IAsyncAuthorizationFilter>()
            .Concat(method.GetCustomAttributes().OfType<IAsyncAuthorizationFilter>()).ToList();
        Assert.Contains(filters, f => f is AuthorizeBasicAccessLevelFilterAttribute);

        await CheckFilters(filters, groups, expectedResult);
    }

    [Fact]
    public void WikiFullTextSearchRequiresPost()
    {
        var method = typeof(WikiPagesController).GetMethod(nameof(WikiPagesController.FullTextSearch));
        Assert.NotNull(method);

        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.Null(method.GetCustomAttribute<HttpGetAttribute>());
    }

    /// <summary>
    ///   Publishing wiki pages checks the primary group (wiki editor) or the extra access group (developer) with
    ///   <see cref="HttpContextAuthorizationExtensions.HasAuthenticatedUserWithGroup"/>. This verifies that the
    ///   developer group check also passes for admins.
    /// </summary>
    [Theory]
    [InlineData(new[] { GroupType.Admin }, true)]
    [InlineData(new[] { GroupType.Developer }, true)]
    [InlineData(new[] { GroupType.User, GroupType.WikiEditor }, false)]
    [InlineData(new[] { GroupType.User }, false)]
    public void DeveloperGroupCheckIncludesAdmins(GroupType[] groups, bool expected)
    {
        var http = CreateContext(groups);

        Assert.Equal(expected,
            http.HasAuthenticatedUserWithGroup(GroupType.Developer, AuthenticationScopeRestriction.None));
    }

    private static DefaultHttpContext CreateContext(GroupType[] groups)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity("Test")),
        };

        if (groups.Length > 0)
        {
            var user = new User("editor@example.com", "Editor");
            user.ForceResolveGroupsForTesting(new CachedUserGroups(groups));
            http.Items[AppInfo.CurrentUserMiddlewareKey] = user;
            http.Items[AppInfo.AuthenticationScopeRestrictionMiddleWareKey] = AuthenticationScopeRestriction.None;
        }

        return http;
    }

    private static async Task CheckFilters(IEnumerable<IAsyncAuthorizationFilter> filterSource,
        GroupType[] groups, Type? expectedResult)
    {
        var filters = filterSource.ToList();
        Assert.NotEmpty(filters);

        var context = new AuthorizationFilterContext(
            new ActionContext(CreateContext(groups), new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>());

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
}
