namespace RevolutionaryWebApp.Shared.Models.Enums;

using System;

/// <summary>
///   Permissions that can be granted (or denied) on a media folder
/// </summary>
[Flags]
public enum MediaFolderPermissions
{
    None = 0,

    /// <summary>
    ///   Can view the folder and list its contents. Denying this removes all access to the folder.
    /// </summary>
    Read = 1,

    /// <summary>
    ///   Can upload new media files to the folder
    /// </summary>
    WriteContent = 2,

    /// <summary>
    ///   Can create subfolders in the folder
    /// </summary>
    ModifySubFolders = 4,

    /// <summary>
    ///   Can edit the folder properties and access rules, and delete the folder
    /// </summary>
    ModifyFolder = 8,

    /// <summary>
    ///   Can modify and delete existing media files in the folder (including ones uploaded by other users). Only
    ///   granted by folder access rules (or being an admin), the basic folder access groups don't give this.
    /// </summary>
    ModifyContent = 16,

    All = Read | WriteContent | ModifySubFolders | ModifyFolder | ModifyContent,
}
