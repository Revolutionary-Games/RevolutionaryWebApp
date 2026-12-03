namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Server.Services;
using Xunit;

public class DevBuildStorageLimitsTests
{
    [Fact]
    public void AnonymousUploadSignatureBindsContentLength()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GeneralStorage:S3Region"] = "us-east-1",
            ["GeneralStorage:S3Endpoint"] = "https://s3.us-east-1.amazonaws.com",
            ["GeneralStorage:S3AccessKey"] = "test-key",
            ["GeneralStorage:S3SecretKey"] = "test-secret",
            ["GeneralStorage:S3Bucket"] = "test-bucket",
        }).Build();
        using var storage = new GeneralRemoteStorage(configuration);
        var url = storage.CreateSizeBoundPresignedUploadURL("@upload/test.bin", TimeSpan.FromMinutes(1), 123);
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        Assert.Contains("content-length", query["X-Amz-SignedHeaders"].ToString().Split(';'));
    }

    [Fact]
    public async Task GZipHashAllowsTheExactByteLimitAndRejectsAnOversizedResult()
    {
        using var compressed = new MemoryStream();
        var data = Encoding.UTF8.GetBytes("A normal test upload");
        await using (var gzip = new GZipStream(compressed, CompressionMode.Compress, true))
        {
            await gzip.WriteAsync(data.AsMemory());
        }

        compressed.Position = 0;
        var fullHash = await BaseRemoteStorage.HashGZip(compressed, null, CancellationToken.None);
        compressed.Position = 0;
        Assert.Equal(fullHash, await BaseRemoteStorage.HashGZip(compressed, data.Length, CancellationToken.None));
        compressed.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BaseRemoteStorage.HashGZip(compressed, data.Length - 1, CancellationToken.None));
    }
}
