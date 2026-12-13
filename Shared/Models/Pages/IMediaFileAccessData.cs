namespace RevolutionaryWebApp.Shared.Models.Pages;

using Enums;

/// <summary>
///   The properties of a media file that affect who can access it
/// </summary>
public interface IMediaFileAccessData
{
    public long? UploadedById { get; }
    public long? LastModifiedById { get; }
    public GroupType MetadataVisibility { get; }
    public GroupType ModifyAccess { get; }
}
