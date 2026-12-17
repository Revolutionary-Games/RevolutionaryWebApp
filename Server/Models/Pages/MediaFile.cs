namespace RevolutionaryWebApp.Server.Models.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using DevCenterCommunication.Models;
using Interfaces;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Shared.Notifications;
using Shared.Utilities;
using Utilities;

/// <summary>
///   Media file that is uploaded to be accessed through a CDN for a <see cref="VersionedPage"/> (this is a separate
///   thing as these don't have read access control in contrast to <see cref="StorageFile"/>
/// </summary>
[Index(nameof(GlobalId), IsUnique = true)]
[Index(nameof(Name), nameof(FolderId), IsUnique = true)]
public class MediaFile : UpdateableModel, IMediaFileInfo, IMediaFileAccessData, ISoftDeletable, IUpdateNotifications
{
    public MediaFile(string name, Guid globalId, long folderId, long? uploadedById)
    {
        if (name.Contains('/'))
            throw new ArgumentException("Name shouldn't contain a slash");

        if (!name.Contains('.') || name.EndsWith('.'))
            throw new ArgumentException("Name should have an extension");

        Name = name;
        GlobalId = globalId;
        FolderId = folderId;
        UploadedById = uploadedById;
    }

    /// <summary>
    ///   Name of the file. May not be changed after upload, unless also the storage item in S3 is moved. Links to the
    ///   original size will become useless (if they use the full name, which hopefully won't get used)
    /// </summary>
    [MaxLength(100)]
    [AllowSortingBy]
    public string Name { get; set; }

    public Guid GlobalId { get; set; }

    [UpdateFromClientRequest]
    public long FolderId { get; set; }

    public MediaFolder Folder { get; set; } = null!;

    /// <summary>
    ///   Size of the original upload before processing and of the re-encoded original after processing.
    ///   Older processed uploads may still contain the upload size, so their download size is approximate.
    /// </summary>
    public long OriginalFileSize { get; set; }

    /// <summary>
    ///   Original image width in pixels, or zero if unknown.
    /// </summary>
    public int OriginalWidth { get; set; }

    /// <summary>
    ///   Original image height in pixels, or zero if unknown.
    /// </summary>
    public int OriginalHeight { get; set; }

    /// <summary>
    ///   Additional groups of users who can see this item in folder listings etc. All media assets are publicly
    ///   downloadable if the name is known
    /// </summary>
    [UpdateFromClientRequest]
    public GroupType MetadataVisibility { get; set; } = GroupType.SystemOnly;

    /// <summary>
    ///   Additional users who can modify this file (besides the uploader / last modifier)
    /// </summary>
    [UpdateFromClientRequest]
    public GroupType ModifyAccess { get; set; } = GroupType.Admin;

    public long? UploadedById { get; set; }

    public User? UploadedBy { get; set; }

    public long? LastModifiedById { get; set; }

    public User? LastModifiedBy { get; set; }

    /// <summary>
    ///   All image sizes are only uploaded after the image is processed (so this isn't fully considered uploaded until
    ///   then and may be purged as a failed upload)
    /// </summary>
    public bool Processed { get; set; }

    /// <summary>
    ///   Allows lossy compression when generating WebP previews of this PNG upload.
    /// </summary>
    public bool AllowLossyWebpPreviews { get; set; }

    public bool Deleted { get; set; }

    public DateTime? DeletedAt { get; set; }

    public bool PurgeStarted { get; set; }

    /// <summary>
    ///   For user uploaded media (that is tracked through <see cref="MediaFileUsage"/>), the time when this file
    ///   stopped being used anywhere. Null if in use or never used (in which case the creation time is used to
    ///   determine how long it has been unused).
    /// </summary>
    public DateTime? UnusedSince { get; set; }

    public ICollection<SiteLayoutPart> UsedInSiteParts { get; set; } = new HashSet<SiteLayoutPart>();

    /// <summary>
    ///   Generic usages that can come from quite many different sources, so for simplicity of querying this is a
    ///   combined table
    /// </summary>
    public ICollection<MediaFileUsage> Usages { get; set; } = new HashSet<MediaFileUsage>();

    /// <summary>
    ///   Checks if a user can see this file's metadata (for example in folder listings)
    /// </summary>
    /// <param name="user">The user to check, null if not logged in</param>
    /// <param name="folder">
    ///   The folder of this file with its access rules loaded. Only the rules of the folder apply to files, not the
    ///   basic folder access groups.
    /// </param>
    /// <returns>True if visible</returns>
    public bool IsVisibleTo(User? user, MediaFolder folder)
    {
        CheckIsParentFolder(folder);

        if (user == null)
        {
            return MediaFileAccess.CanView(this, null, null, MediaFolderPermissions.None,
                MediaFolderPermissions.None);
        }

        var (allowed, denied) = folder.ComputeRulePermissions(user);
        return MediaFileAccess.CanView(this, user.Id, user.AccessCachedGroupsOrThrow(), allowed, denied);
    }

    /// <summary>
    ///   Checks if a user can modify (or delete / restore) this file
    /// </summary>
    /// <param name="user">The user to check</param>
    /// <param name="folder">The folder of this file with its access rules loaded</param>
    /// <returns>True if the user can modify this</returns>
    public bool CanBeModifiedBy(User user, MediaFolder folder)
    {
        CheckIsParentFolder(folder);

        var (allowed, denied) = folder.ComputeRulePermissions(user);
        return MediaFileAccess.CanModify(this, user.Id, user.AccessCachedGroupsOrThrow(), allowed, denied);
    }

    public void MarkDeleted()
    {
        Deleted = true;
        this.BumpUpdatedAt();
        DeletedAt = UpdatedAt;
    }

    public string? GetStoragePath(MediaFileSize size)
    {
        if (Deleted || !Processed)
            return null;

        return MediaFileExtensions.GetStoragePath(this, size);
    }

    public string GetUploadPath()
    {
        var extension = Path.GetExtension(Name);

        return $"@mediaUpload/{GlobalId}{extension}";
    }

    public string GetIntermediateProcessingPath()
    {
        return $"@processing/{GlobalId}:{Id}";
    }

    public MediaFileInfo GetInfo()
    {
        return new MediaFileInfo
        {
            Id = Id,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            Name = Name,
            GlobalId = GlobalId,
            OriginalWidth = OriginalWidth,
            OriginalHeight = OriginalHeight,
            MetadataVisibility = MetadataVisibility,
            ModifyAccess = ModifyAccess,
            UploadedById = UploadedById,
            LastModifiedById = LastModifiedById,
            Processed = Processed,
            AllowLossyWebpPreviews = AllowLossyWebpPreviews,
            Deleted = Deleted,
            PurgeStarted = PurgeStarted,
        };
    }

    public MediaFileDTO GetDTO()
    {
        return new MediaFileDTO
        {
            Id = Id,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            Name = Name,
            GlobalId = GlobalId,
            OriginalWidth = OriginalWidth,
            OriginalHeight = OriginalHeight,
            MetadataVisibility = MetadataVisibility,
            ModifyAccess = ModifyAccess,
            UploadedById = UploadedById,
            LastModifiedById = LastModifiedById,
            Processed = Processed,
            AllowLossyWebpPreviews = AllowLossyWebpPreviews,
            Deleted = Deleted,
            PurgeStarted = PurgeStarted,
        };
    }

    public IEnumerable<Tuple<SerializedNotification, string>> GetNotifications(EntityState entityState)
    {
        yield return new Tuple<SerializedNotification, string>(new MediaFileUpdated
            {
                Item = GetDTO(),
            },
            NotificationGroups.MediaFileUpdatedPrefix + Id);

        // To avoid having a bunch of access-checked update groups, there's now just a general info about the
        // parent folder having its items updated
        yield return new Tuple<SerializedNotification, string>(new MediaFolderContentsUpdated
            {
                FolderId = FolderId,
            },
            NotificationGroups.MediaFolderContentsUpdatedPrefix + FolderId);
    }

    private void CheckIsParentFolder(MediaFolder folder)
    {
        if (folder.Id != FolderId)
            throw new ArgumentException("Wrong folder given for media file permission check");
    }
}
