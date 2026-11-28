namespace AutomatedUITests.Fixtures;

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;
using NSubstitute;
using RevolutionaryWebApp.Server;
using RevolutionaryWebApp.Server.Jobs.Pages;
using RevolutionaryWebApp.Server.Services;

public sealed class MediaUploadServerFixture : WebHostServerFixture<Startup>
{
    private const string UploadUrlPrefix = "/test-media-upload/";

    private readonly ConcurrentDictionary<string, byte[]> uploadedObjects = new();
    private readonly ConcurrentDictionary<string, byte[]> processedObjects = new();
    private readonly TaskCompletionSource<Job> processingJob = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Job> WaitForProcessingJob()
    {
        return processingJob.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public byte[] ReadUploadedObject(string path)
    {
        return uploadedObjects[path];
    }

    public Task InterceptStorageRequests(IPage page)
    {
        return Task.WhenAll(
            page.RouteAsync("**" + UploadUrlPrefix + "**", StoreBrowserUpload),
            page.RouteAsync("**/thumb.webp", ServeThumbnail));
    }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        var storage = Substitute.For<IUploadFileStorage>();
        storage.Configured.Returns(true);
        storage.CreatePresignedUploadURL(Arg.Any<string>(), Arg.Any<TimeSpan>())
            .Returns(call => UploadUrlPrefix + call.Arg<string>());
        storage.GetObjectSize(Arg.Any<string>())
            .Returns(call => Task.FromResult((long)ReadUploadedObject(call.Arg<string>()).Length));
        storage.GetObjectContent(Arg.Any<string>())
            .Returns(call => Task.FromResult<Stream>(new MemoryStream(ReadUploadedObject(call.Arg<string>()), false)));
        storage.MoveObject(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            var currentPath = call.ArgAt<string>(0);
            if (!uploadedObjects.TryRemove(currentPath, out var content))
                throw new FileNotFoundException("The browser did not upload the object", currentPath);

            uploadedObjects[call.ArgAt<string>(1)] = content;
            return Task.CompletedTask;
        });
        storage.DeleteObject(Arg.Any<string>()).Returns(call =>
        {
            uploadedObjects.TryRemove(call.Arg<string>(), out _);
            return Task.CompletedTask;
        });

        var mediaStorage = Substitute.For<IMediaStorage>();
        mediaStorage.UploadFile(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<string>(), false,
            Arg.Any<CancellationToken>()).Returns(async call =>
        {
            using var content = new MemoryStream();
            await call.Arg<Stream>().CopyToAsync(content, call.Arg<CancellationToken>());
            processedObjects[call.ArgAt<string>(0)] = content.ToArray();
        });

        var jobs = Substitute.For<IBackgroundJobClient>();
        jobs.Create(Arg.Any<Job>(), Arg.Any<IState>()).Returns(call =>
        {
            var job = call.Arg<Job>();
            if (job.Type == typeof(ProcessUploadedImageJob))
                processingJob.TrySetResult(job);

            return Guid.NewGuid().ToString("N");
        });

        services.RemoveAll<IUploadFileStorage>();
        services.AddSingleton(storage);
        services.RemoveAll<IMediaStorage>();
        services.AddSingleton(mediaStorage);
        services.RemoveAll<IBackgroundJobClient>();
        services.AddSingleton(jobs);
    }

    private Task StoreBrowserUpload(IRoute route)
    {
        var request = route.Request;
        var content = request.PostDataBuffer;
        if (request.Method != "PUT" || content == null)
            return route.FulfillAsync(new() { Status = 400 });

        var path = new Uri(request.Url).AbsolutePath[UploadUrlPrefix.Length..];
        uploadedObjects[path] = content;
        return route.FulfillAsync(new() { Status = 200 });
    }

    private Task ServeThumbnail(IRoute route)
    {
        var path = new Uri(route.Request.Url).AbsolutePath.TrimStart('/');
        if (!processedObjects.TryGetValue(path, out var thumbnail))
            return route.FulfillAsync(new() { Status = 404 });

        return route.FulfillAsync(new() { ContentType = "image/webp", BodyBytes = thumbnail });
    }
}
