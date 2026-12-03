namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Server.Utilities;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

public class MediaImageDecodeLimitsTests
{
    [Fact]
    public async Task ImageIdentificationRejectsMoreThanTheAllowedFrames()
    {
        using var image = new Image<Rgba32>(8, 8);
        for (int i = 1; i < MediaImageDecodeLimits.MaxFrames + 1; ++i)
            image.Frames.AddFrame(image.Frames.RootFrame);

        using var stream = new MemoryStream();
        await image.SaveAsGifAsync(stream);
        stream.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MediaImageDecodeLimits.ValidateAsync(stream, CancellationToken.None));
    }
}
