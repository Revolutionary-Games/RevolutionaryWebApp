namespace RevolutionaryWebApp.Server.Tests.Utilities;

using System.Collections.Generic;
using Server.Models;
using Shared.Models;
using Shared.Models.Enums;

public static class UserUtilities
{
    /// <summary>
    ///   Creates a dummy user for some use cases
    /// </summary>
    /// <param name="id">The id to set in the user</param>
    /// <returns>The user object to use in tests</returns>
    public static User CreateDeveloperUser(long id)
    {
        var user = new User("test@example.com", "TestDeveloper")
        {
            Id = id,
        };

        user.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.Developer, GroupType.User));

        return user;
    }

    public static User CreateNormalUser(long id)
    {
        var user = new User("test@example.com", "Test User")
        {
            Id = id,
        };

        user.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.User));

        return user;
    }

    /// <summary>
    ///   Creates a user with exactly the given groups
    /// </summary>
    /// <param name="id">The id to set in the user</param>
    /// <param name="groups">The groups the user has</param>
    /// <returns>The user object to use in tests</returns>
    public static User CreateUserWithGroups(long id, params GroupType[] groups)
    {
        var user = new User($"user{id}@example.com", $"User{id}")
        {
            Id = id,
            Local = true,
            Groups = new List<UserGroup>(),
        };

        user.ForceResolveGroupsForTesting(new CachedUserGroups(groups));

        return user;
    }

    public static User CreateAdminUser(long id)
    {
        var user = new User("test@example.com", "Example admin")
        {
            Id = id,
        };

        user.ForceResolveGroupsForTesting(new CachedUserGroups(GroupType.Developer, GroupType.Admin, GroupType.User));

        return user;
    }
}
