namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests.Pages;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Server.Controllers.Pages;
using StackExchange.Redis;
using Xunit;

public class ImageProxyControllerTests
{
    private const string VideoId = "dQw4w9WgXcQ";

    [Fact]
    public async Task YoutubeThumbnail_TriesAllSizesUntilOneWorks()
    {
        var image = new byte[] { 0xFF, 0xD8, 0xFF };
        var handler = new SizeHandler(new Dictionary<string, Func<HttpResponseMessage>>
        {
            ["maxresdefault"] = () => new HttpResponseMessage(HttpStatusCode.NotFound),
            ["hqdefault"] = () => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            ["mqdefault"] = () => Jpeg(image),
        });
        var (controller, database) = CreateController(handler);

        var result = await controller.YoutubeThumbnail(VideoId);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal(image, file.FileContents);
        Assert.Equal(["maxresdefault", "hqdefault", "mqdefault"], handler.Requested);
        Assert.Equal([Convert.ToBase64String(image)], StoredValues(database));
    }

    [Fact]
    public async Task YoutubeThumbnail_OnlyCachesFailureWhenEverySizeIsMissing()
    {
        var handler = new SizeHandler(new Dictionary<string, Func<HttpResponseMessage>>());
        var (controller, database) = CreateController(handler);

        var result = await controller.YoutubeThumbnail(VideoId);

        Assert.Equal(StatusCodes.Status404NotFound, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(["maxresdefault", "hqdefault", "mqdefault", "default"], handler.Requested);
        Assert.Equal(["FAIL"], StoredValues(database));

        // Browser caching of a missing thumbnail matches the server-side failure cache time (10 minutes)
        Assert.Equal("public, max-age=600", controller.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task YoutubeThumbnail_DoesNotCacheFailureOnUpstreamErrors()
    {
        var handler = new SizeHandler(new Dictionary<string, Func<HttpResponseMessage>>
        {
            ["hqdefault"] = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
        });
        var (controller, database) = CreateController(handler);

        var result = await controller.YoutubeThumbnail(VideoId);

        Assert.Equal(StatusCodes.Status502BadGateway, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(4, handler.Requested.Count);
        Assert.Empty(StoredValues(database));
    }

    [Fact]
    public async Task YoutubeThumbnail_MalformedIdIsPubliclyCacheable()
    {
        var handler = new SizeHandler(new Dictionary<string, Func<HttpResponseMessage>>());
        var (controller, _) = CreateController(handler);

        var result = await controller.YoutubeThumbnail("not/valid");

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Empty(handler.Requested);
        Assert.Equal("public, max-age=86400", controller.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task YoutubeThumbnail_RateLimitResponseIsNotCached()
    {
        var handler = new SizeHandler(new Dictionary<string, Func<HttpResponseMessage>>());
        var (controller, database) = CreateController(handler);
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>()).Returns(RedisResult.Create(1000));

        var result = await controller.YoutubeThumbnail("not/valid");

        Assert.Equal(StatusCodes.Status429TooManyRequests, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
    }

    private static List<string> StoredValues(IDatabase database)
    {
        return database.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IDatabase.StringSetAsync))
            .Select(c => ((RedisValue)c.GetArguments()[1]!).ToString()).ToList();
    }

    private static HttpResponseMessage Jpeg(byte[] data)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static (ImageProxyController Controller, IDatabase Database) CreateController(HttpMessageHandler handler)
    {
        var database = Substitute.For<IDatabase>();
        database.StringGetAsync(Arg.Any<RedisKey>(), Arg.Any<CommandFlags>()).Returns(RedisValue.Null);
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>()).Returns(RedisResult.Create(1));

        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var clientFactory = Substitute.For<IHttpClientFactory>();
        clientFactory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");

        var controller = new ImageProxyController(redis, clientFactory)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };

        return (controller, database);
    }

    /// <summary>
    ///   Responds based on the thumbnail size in the URL, unknown sizes get a 404
    /// </summary>
    private sealed class SizeHandler(Dictionary<string, Func<HttpResponseMessage>> responses) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var size = System.IO.Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath);
            Requested.Add(size);

            return Task.FromResult(responses.TryGetValue(size, out var factory) ?
                factory() :
                new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
