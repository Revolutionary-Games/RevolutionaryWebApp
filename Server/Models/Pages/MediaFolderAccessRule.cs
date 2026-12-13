namespace RevolutionaryWebApp.Server.Models.Pages;

using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Pages;

/// <summary>
///   Extra access rule for a <see cref="MediaFolder"/>. These are applied on top of the basic folder access groups to
///   allow giving extra permissions to (or denying permissions from) specific groups or users. Exactly one of
///   <see cref="Group"/> or <see cref="UserId"/> is set.
/// </summary>
public class MediaFolderAccessRule : BaseModel
{
    public long FolderId { get; set; }

    public MediaFolder Folder { get; set; } = null!;

    /// <summary>
    ///   Group this rule applies to. Basic access levels (user, developer, admin) apply to all users at that access
    ///   level or above.
    /// </summary>
    public GroupType? Group { get; set; }

    /// <summary>
    ///   Single user this rule applies to
    /// </summary>
    public long? UserId { get; set; }

    public User? User { get; set; }

    public MediaFolderPermissions Permissions { get; set; }

    public AccessRuleType Type { get; set; }

    /// <summary>
    ///   Checks if this rule applies to the given user
    /// </summary>
    /// <param name="user">The user to check</param>
    /// <returns>True if this rule affects the user</returns>
    public bool AppliesTo(User user)
    {
        if (UserId != null)
            return UserId == user.Id;

        if (Group == null)
            return false;

        return Group.Value.IsAccessLevelGroup() ?
            user.AccessCachedGroupsOrThrow().HasAccessLevel(Group.Value) :
            user.AccessCachedGroupsOrThrow().HasGroup(Group.Value);
    }

    public MediaFolderAccessRuleDTO GetDTO()
    {
        return new MediaFolderAccessRuleDTO
        {
            Id = Id,
            Group = Group,
            UserId = UserId,
            Permissions = Permissions,
            Type = Type,
        };
    }

    /// <summary>
    ///   Creates a copy of this rule to be added to another folder
    /// </summary>
    /// <returns>A new unsaved rule</returns>
    public MediaFolderAccessRule CloneWithoutFolder()
    {
        return new MediaFolderAccessRule
        {
            Group = Group,
            UserId = UserId,
            Permissions = Permissions,
            Type = Type,
        };
    }
}
