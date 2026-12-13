namespace RevolutionaryWebApp.Server.Models.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Shared.Notifications;
using Utilities;

/// <summary>
///   Folder that groups <see cref="MediaFile"/> objects
/// </summary>
[Index(nameof(Name), nameof(ParentFolderId), IsUnique = true)]
public class MediaFolder : UpdateableModel, IUpdateNotifications
{
    public const long WebsitePartsId = 1;
    public const long WebsitePagesId = 2;
    public const long WebsitePostsId = 3;
    public const long WikiImagesId = 4;
    public const long AvatarsId = 9;
    public const long UserUploadsId = 10;

    public MediaFolder(string name)
    {
        if (name.Contains('/'))
            throw new ArgumentException("Name shouldn't contain slashes");

        Name = name;
    }

    [MaxLength(80)]
    [AllowSortingBy]
    [UpdateFromClientRequest]
    public string Name { get; set; }

    public long? ParentFolderId { get; set; }

    public MediaFolder? ParentFolder { get; set; }

    [UpdateFromClientRequest]
    public GroupType ContentWriteAccess { get; set; } = GroupType.Developer;

    [UpdateFromClientRequest]
    public GroupType ContentReadAccess { get; set; } = GroupType.Developer;

    [UpdateFromClientRequest]
    public GroupType SubFolderModifyAccess { get; set; } = GroupType.Admin;

    [UpdateFromClientRequest]
    public GroupType FolderModifyAccess { get; set; } = GroupType.Admin;

    [UpdateFromClientRequest]
    public long? OwnedById { get; set; }

    public User? OwnedBy { get; set; }

    public long? LastModifiedById { get; set; }

    public User? LastModifiedBy { get; set; }

    /// <summary>
    ///   This bool just exists to make it easier to make folders disappear automatically once the items in them which
    ///   are deleted expire
    /// </summary>
    public bool DeleteIfEmpty { get; set; }

    public ICollection<MediaFolder> SubFolders { get; set; } = new HashSet<MediaFolder>();

    public ICollection<MediaFile> FolderItems { get; set; } = new HashSet<MediaFile>();

    /// <summary>
    ///   Extra access rules applied on top of the basic access groups. These must be loaded (for example with
    ///   <c>Include</c>) before calling <see cref="ComputePermissions"/>.
    /// </summary>
    public ICollection<MediaFolderAccessRule> AccessRules { get; set; } = new HashSet<MediaFolderAccessRule>();

    /// <summary>
    ///   Calculates the effective permissions a user has on this folder. <see cref="AccessRules"/> must be loaded.
    /// </summary>
    /// <param name="user">The user to check, null for not logged in</param>
    /// <returns>The effective permissions</returns>
    /// <remarks>
    ///   <para>
    ///     First the basic access groups (and ownership) give the base permissions. Then allow rules that apply to
    ///     the user add permissions, after which deny rules that apply remove permissions. Deny rules always take
    ///     precedence over allow rules. Admins always have all permissions (system folder edit protection is
    ///     separately checked). Write content and folder modify permissions imply read permission. Without the read
    ///     permission the user has no access at all. The folder owner always keeps read permission so that they
    ///     can't be locked out of their own folder.
    ///   </para>
    /// </remarks>
    public MediaFolderPermissions ComputePermissions(User? user)
    {
        // Not logged-in users can't be targeted by access rules
        if (user == null)
        {
            return ContentReadAccess == GroupType.NotLoggedIn ?
                MediaFolderPermissions.Read :
                MediaFolderPermissions.None;
        }

        var groups = user.AccessCachedGroupsOrThrow();

        if (groups.HasAccessLevel(GroupType.Admin))
            return MediaFolderPermissions.All;

        var permissions = MediaFolderPermissions.None;

        if (OwnedById == user.Id || LastModifiedById == user.Id)
            permissions |= MediaFolderPermissions.Read | MediaFolderPermissions.WriteContent;

        if (groups.HasGroup(ContentReadAccess))
            permissions |= MediaFolderPermissions.Read;

        if (groups.HasGroup(ContentWriteAccess))
            permissions |= MediaFolderPermissions.WriteContent;

        if (groups.HasGroup(SubFolderModifyAccess))
            permissions |= MediaFolderPermissions.ModifySubFolders;

        if (groups.HasGroup(FolderModifyAccess))
            permissions |= MediaFolderPermissions.ModifyFolder;

        var (allowed, denied) = ComputeRulePermissions(user);
        permissions |= allowed;

        // Being able to write or modify the folder (or its files) requires seeing it
        if ((permissions & (MediaFolderPermissions.WriteContent | MediaFolderPermissions.ModifyFolder |
                MediaFolderPermissions.ModifyContent)) != 0)
        {
            permissions |= MediaFolderPermissions.Read;
        }

        permissions &= ~denied;

        // Owners can't be locked out of seeing their own folder
        if (OwnedById == user.Id)
            permissions |= MediaFolderPermissions.Read;

        if ((permissions & MediaFolderPermissions.Read) == 0)
            return MediaFolderPermissions.None;

        return permissions;
    }

    /// <summary>
    ///   Calculates only what the extra access rules allow and deny for a user, without the basic access groups.
    ///   This is what applies to the media files in this folder. <see cref="AccessRules"/> must be loaded.
    /// </summary>
    /// <param name="user">The user to check</param>
    /// <returns>The combined permissions of matching allow rules and matching deny rules</returns>
    public (MediaFolderPermissions Allowed, MediaFolderPermissions Denied) ComputeRulePermissions(User user)
    {
        // Admins are not affected by the rules
        if (user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Admin))
            return (MediaFolderPermissions.All, MediaFolderPermissions.None);

        var allowed = MediaFolderPermissions.None;
        var denied = MediaFolderPermissions.None;

        foreach (var rule in AccessRules)
        {
            if (!rule.AppliesTo(user))
                continue;

            if (rule.Type == AccessRuleType.Deny)
            {
                denied |= rule.Permissions;
            }
            else
            {
                allowed |= rule.Permissions;
            }
        }

        return (allowed, denied);
    }

    public bool HasPermission(User? user, MediaFolderPermissions permission)
    {
        return (ComputePermissions(user) & permission) == permission;
    }

    public bool IsReadableBy(User? user)
    {
        return HasPermission(user, MediaFolderPermissions.Read);
    }

    public MediaFolderInfo GetInfo()
    {
        return new MediaFolderInfo
        {
            Id = Id,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            Name = Name,
            ParentFolderId = ParentFolderId,
            ContentWriteAccess = ContentWriteAccess,
            ContentReadAccess = ContentReadAccess,
            OwnedById = OwnedById,
            LastModifiedById = LastModifiedById,
            DeleteIfEmpty = DeleteIfEmpty,
        };
    }

    public MediaFolderDTO GetDTO()
    {
        return new MediaFolderDTO
        {
            Id = Id,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            Name = Name,
            ParentFolderId = ParentFolderId,
            ContentWriteAccess = ContentWriteAccess,
            ContentReadAccess = ContentReadAccess,
            SubFolderModifyAccess = SubFolderModifyAccess,
            FolderModifyAccess = FolderModifyAccess,
            OwnedById = OwnedById,
            LastModifiedById = LastModifiedById,
            DeleteIfEmpty = DeleteIfEmpty,
        };
    }

    public IEnumerable<Tuple<SerializedNotification, string>> GetNotifications(EntityState entityState)
    {
        yield return new Tuple<SerializedNotification, string>(new MediaFolderUpdated
        {
            Item = GetDTO(),
        }, NotificationGroups.MediaFolderUpdatedPrefix + Id);

        // For now only send update notifications for non-root folder
        if (ParentFolderId != null)
        {
            // To avoid having a bunch of access checked update groups, there's now just a general info about the
            // parent folder having its items updated
            yield return new Tuple<SerializedNotification, string>(new MediaFolderContentsUpdated
            {
                FolderId = ParentFolderId.Value,
            }, NotificationGroups.MediaFolderContentsUpdatedPrefix + ParentFolderId);
        }
    }
}
