namespace RevolutionaryWebApp.Server.Common.Utilities;

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
///   Reads untrusted files (for example from repositories being built) with a size limit
/// </summary>
public static class LimitedSizeFileReader
{
    /// <summary>
    ///   Reads a text file if it is a regular file that isn't larger than the given size
    /// </summary>
    /// <param name="path">The file to read</param>
    /// <param name="maxSize">The maximum size in bytes</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>The text of the file</returns>
    /// <exception cref="JobInputRejectedException">If the file is too large or not a regular file</exception>
    /// <exception cref="IOException">If reading the file fails (or it doesn't exist)</exception>
    public static async Task<string> ReadLimitedSizeTextFile(string path, int maxSize,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);

        // A link could point to a huge file or a device outside the repository
        if (info.LinkTarget != null)
            throw new JobInputRejectedException($"File {info.Name} is a symbolic link, which is not allowed");

        if (!info.Exists)
            throw new FileNotFoundException($"File {info.Name} doesn't exist", path);

        if (info.Length > maxSize)
        {
            throw new JobInputRejectedException(
                $"File {info.Name} is too large ({info.Length} bytes), maximum allowed size is {maxSize} bytes");
        }

        // The size is checked again while reading in case the file changes after the check above
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buffer = new byte[maxSize + 1];
        int read = 0;

        while (read < buffer.Length)
        {
            var readNow = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken);
            if (readNow == 0)
                break;

            read += readNow;
        }

        if (read > maxSize)
        {
            throw new JobInputRejectedException(
                $"File {info.Name} is too large, maximum allowed size is {maxSize} bytes");
        }

        // Skip a byte order mark like File.ReadAllText does
        var preamble = Encoding.UTF8.Preamble;
        var start = buffer.AsSpan(0, read).StartsWith(preamble) ? preamble.Length : 0;

        return Encoding.UTF8.GetString(buffer, start, read - start);
    }
}
