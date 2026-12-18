namespace RevolutionaryWebApp.Server.Jobs.Maintenance;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MimeKit;
using Models;
using Models.Pages;
using Pages;
using Services;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   Uploads local image files as <see cref="MediaFile"/>s for the content import maintenance jobs
/// </summary>
internal static class LocalMediaImport
{
    private const int MinimumImageSize = 100;

    /// <summary>
    ///   Uploads a local image to the media storage and queues it for processing
    /// </summary>
    /// <returns>The created media file (not yet processed)</returns>
    public static async Task<MediaFile> UploadImage(ApplicationDbContext database, IBackgroundJobClient jobClient,
        IUploadFileStorage fileStorage, ILogger logger, string sourceFile, string name, MediaFolder folder,
        GroupType modifyAccess)
    {
        // Open a stream here to make sure the file is readable
        await using var uploadStream = File.OpenRead(sourceFile);

        return await UploadImage(database, jobClient, fileStorage, logger, uploadStream,
            MimeTypes.GetMimeType(sourceFile), name, folder, modifyAccess);
    }

    /// <summary>
    ///   Uploads in-memory image data to the media storage and queues it for processing. This doesn't need any
    ///   write access to the local file system.
    /// </summary>
    /// <returns>The created media file (not yet processed)</returns>
    public static async Task<MediaFile> UploadImage(ApplicationDbContext database, IBackgroundJobClient jobClient,
        IUploadFileStorage fileStorage, ILogger logger, byte[] data, string name, MediaFolder folder,
        GroupType modifyAccess)
    {
        await using var uploadStream = new MemoryStream(data, false);

        return await UploadImage(database, jobClient, fileStorage, logger, uploadStream,
            MimeTypes.GetMimeType(name), name, folder, modifyAccess);
    }

    private static async Task<MediaFile> UploadImage(ApplicationDbContext database, IBackgroundJobClient jobClient,
        IUploadFileStorage fileStorage, ILogger logger, Stream uploadStream, string mimeType, string name,
        MediaFolder folder, GroupType modifyAccess)
    {
        var expectedSize = uploadStream.Length;

        var databaseImage = new MediaFile(name, Guid.NewGuid(), folder.Id, null)
        {
            MetadataVisibility = GroupType.Developer,
            ModifyAccess = modifyAccess,
            OriginalFileSize = expectedSize,
        };

        if (databaseImage.OriginalFileSize < MinimumImageSize)
            throw new Exception($"Image is very small ({name}), will not consider it valid");

        if (await database.MediaFiles.AnyAsync(m => m.GlobalId == databaseImage.GlobalId))
            throw new Exception("Conflicting UUID, please retry");

        await database.MediaFiles.AddAsync(databaseImage);

        // We have to save the image here to know for sure what the intermediate processing path will be (as it uses
        // the image ID)
        await database.SaveChangesAsync();

        var savePath = databaseImage.GetIntermediateProcessingPath();

        // Queue a job to make sure failed uploads are deleted
        jobClient.Schedule<DeleteUploadStorageFileJob>(x => x.Execute(savePath,
                DeleteUploadStorageFileJob.RelatedRecordType.None, 0, CancellationToken.None),
            AppInfo.RemoteStorageUploadExpireTime * 4);
        try
        {
            await fileStorage.UploadFile(savePath, uploadStream, mimeType, true, CancellationToken.None);

            var uploadedSize = await fileStorage.GetObjectSize(savePath);

            if (uploadedSize != expectedSize)
            {
                await fileStorage.DeleteObject(savePath);
                throw new Exception("Size mismatch on image upload");
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to upload image {ImageName}, removing from DB", name);

            // Don't keep around in the database
            database.MediaFiles.Remove(databaseImage);
            await database.SaveChangesAsync();
            throw;
        }

        // Now that it is uploaded, we can trigger a background job to handle the upload
        jobClient.Enqueue<ProcessUploadedImageJob>(x =>
            x.Execute(databaseImage.Id, savePath, CancellationToken.None));

        return databaseImage;
    }
}
