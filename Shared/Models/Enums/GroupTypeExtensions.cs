namespace RevolutionaryWebApp.Shared.Models.Enums;

using System;
using System.Collections.Generic;

public static class GroupTypeExtensions
{
    /// <summary>
    ///   Checks if the group is one of the basic access levels where higher levels also count as having the group
    /// </summary>
    /// <param name="group">The group to check</param>
    /// <returns>True for access level groups</returns>
    public static bool IsAccessLevelGroup(this GroupType group)
    {
        return group is GroupType.RestrictedUser or GroupType.User or GroupType.Developer or GroupType.Admin;
    }

    /// <summary>
    ///   Checks if a group can be the target of an access rule (for example a media folder access rule)
    /// </summary>
    /// <param name="group">The group to check</param>
    /// <returns>True if allowed</returns>
    public static bool IsValidAccessRuleGroup(this GroupType group)
    {
        // Rules can't target not logged-in users, and some special values don't represent actual groups
        if (group is GroupType.NotLoggedIn or GroupType.SystemOnly or GroupType.Custom or GroupType.Max or < 0)
            return false;

        // Custom groups don't have enum values
        return group > GroupType.Custom || Enum.IsDefined(group);
    }

    /// <summary>
    ///   Gets names of valid group types for picking in the GUI (i.e. the enum values but filtered)
    /// </summary>
    /// <returns>Valid group names</returns>
    public static IEnumerable<string> GetValidGroupTypes()
    {
        foreach (var name in Enum.GetNames<GroupType>())
        {
            if (name is "Custom" or "Max")
            {
                continue;
            }

            yield return name;
        }
    }
}
