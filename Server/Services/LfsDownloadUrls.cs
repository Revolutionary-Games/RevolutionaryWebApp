namespace RevolutionaryWebApp.Server.Services;

using System;
using Microsoft.Extensions.Configuration;
using Models;

public class LfsDownloadUrls : BaseCDNDownload
{
    public LfsDownloadUrls(IConfiguration configuration, IDownloadTokenRecorder? tokenRecorder = null) : base(
        configuration["Lfs:Download:URL"], configuration["Lfs:Download:Key"], tokenRecorder)
    {
    }

    public static string OidStoragePath(LfsProject project, string oid)
    {
        return $"{project.Slug}/objs/v2/{oid[..2]}/{oid[2..4]}/{oid[4..]}";
    }

    public string CreateDownloadFor(LfsObject lfsObject, TimeSpan expiresIn)
    {
        return GenerateSignedURL(lfsObject.StoragePath, expiresIn, lfsObject.Size);
    }
}
