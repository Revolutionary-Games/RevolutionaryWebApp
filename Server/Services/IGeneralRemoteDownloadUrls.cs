namespace RevolutionaryWebApp.Server.Services;

using System;
using Microsoft.Extensions.Configuration;
using Models;

public interface IGeneralRemoteDownloadUrls : IBaseCDNDownload
{
    public string CreateDownloadFor(StorageFile file, TimeSpan expiresIn);
}

public class GeneralRemoteDownloadUrls : BaseCDNDownload, IGeneralRemoteDownloadUrls
{
    public GeneralRemoteDownloadUrls(IConfiguration configuration, IDownloadTokenRecorder? tokenRecorder = null) :
        base(configuration["GeneralStorage:Download:URL"], configuration["GeneralStorage:Download:Key"],
            tokenRecorder)
    {
    }

    public string CreateDownloadFor(StorageFile file, TimeSpan expiresIn)
    {
        return GenerateSignedURL(file.StoragePath, expiresIn, file.Size);
    }
}
