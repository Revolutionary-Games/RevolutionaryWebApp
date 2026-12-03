namespace RevolutionaryWebApp.Server.Utilities;

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Shared;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Memory;

internal static class MediaImageDecodeLimits
{
    private const int MaxFrames = 240;
    private const long MaxDecodedPixels = 40_000_000;

    private static readonly Configuration DecodeConfiguration = CreateConfiguration();

    public static async Task ValidateAsync(Stream source, CancellationToken cancellationToken)
    {
        using var buffer = await BufferUploadAsync(source, cancellationToken);
        await IdentifyAsync(buffer, cancellationToken);
    }

    public static async Task<Image> DecodeAsync(Stream source, CancellationToken cancellationToken)
    {
        using var buffer = await BufferUploadAsync(source, cancellationToken);
        var allowedFrames = await IdentifyAsync(buffer, cancellationToken);
        buffer.Position = 0;

        var image = await Image.LoadAsync(new DecoderOptions
        {
            Configuration = DecodeConfiguration,
            MaxFrames = (uint)allowedFrames + 1,
        }, buffer, cancellationToken);

        // A sentinel frame catches decoders that report fewer frames during identification.
        if (image.Frames.Count > allowedFrames ||
            (long)image.Width * image.Height * image.Frames.Count > MaxDecodedPixels)
        {
            image.Dispose();
            throw new InvalidDataException("The image exceeds the decoded frame or pixel limit.");
        }

        return image;
    }

    private static Configuration CreateConfiguration()
    {
        var configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            AllocationLimitMegabytes = 256,
            SingleBufferAllocationLimitMegabytes = 128,
            AccumulativeAllocationLimitMegabytes = 512,
            MaximumPoolSizeMegabytes = 64,
        });
        return configuration;
    }

    private static async Task<int> IdentifyAsync(Stream source, CancellationToken cancellationToken)
    {
        var info = await Image.IdentifyAsync(new DecoderOptions
        {
            Configuration = DecodeConfiguration,
            MaxFrames = MaxFrames + 1,
            SkipMetadata = true,
        }, source, cancellationToken);

        if (info.Metadata.DecodedImageFormat is not (PngFormat or JpegFormat or GifFormat or WebpFormat))
            throw new InvalidDataException("The uploaded image format is not supported.");

        var size = info.Size;
        if (size.Width <= 0 || size.Height <= 0 || size.Width > AppInfo.MaxMediaImageDimension ||
            size.Height > AppInfo.MaxMediaImageDimension)
        {
            throw new InvalidDataException(
                $"Maximum image dimensions are {AppInfo.MaxMediaImageDimension}x{AppInfo.MaxMediaImageDimension}.");
        }

        var framesAllowed = (int)Math.Min(MaxFrames, MaxDecodedPixels / ((long)size.Width * size.Height));
        if (info.Metadata.DecodedImageFormat is PngFormat)
        {
            if (info.FrameMetadataCollection.Count > 1)
                throw new InvalidDataException("Animated PNG images are not supported.");

            framesAllowed = Math.Min(framesAllowed, 1);
        }

        if (Math.Max(1, info.FrameMetadataCollection.Count) > framesAllowed)
            throw new InvalidDataException("The image exceeds the decoded frame or pixel limit.");

        return framesAllowed;
    }

    private static async Task<MemoryStream> BufferUploadAsync(Stream source, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(chunk.AsMemory(), cancellationToken);
                if (read == 0)
                    break;

                if (buffer.Length + read > AppInfo.MaxMediaFileSize)
                    throw new InvalidDataException("The compressed image exceeds the upload size limit.");

                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }
}
