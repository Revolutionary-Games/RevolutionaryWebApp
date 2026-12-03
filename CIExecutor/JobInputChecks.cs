namespace CIExecutor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SharedBase.Utilities;

/// <summary>
///   Checks for repository content that the executor reads or acts on with the host tools before a job's build runs.
///   The checked content comes from the tested commit, so it is untrusted.
/// </summary>
public static class JobInputChecks
{
    /// <summary>
    ///   Maximum size of the CI configuration file to read. This protects against denial of service with huge YAML.
    /// </summary>
    public const int MaxCIConfigurationFileSize = 1024 * 1024;

    /// <summary>
    ///   How deep nested submodules may be
    /// </summary>
    public const int MaxSubmoduleDepth = 10;

    private static readonly string[] AllowedSubmoduleHosts = ["github.com", "gitlab.com"];

    private static readonly string[] AllowedSubmoduleSchemes = ["https", "ssh"];

    /// <summary>
    ///   Matches the "user@host:path" form of SSH remotes. Git uses this form only when there is no slash before the
    ///   colon.
    /// </summary>
    private static readonly Regex ScpLikeUrlRegex =
        new("^(?:[A-Za-z0-9._-]+@)?(?<host>[A-Za-z0-9.-]+):(?!/)[^:]", RegexOptions.CultureInvariant);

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

    /// <summary>
    ///   Checks that a submodule URL points to an allowed Git host. Relative URLs and local paths are not allowed.
    /// </summary>
    /// <param name="url">The URL from a submodules file</param>
    /// <returns>True if allowed</returns>
    public static bool IsAllowedSubmoduleUrl(string url)
    {
        // Strict format so that Git and this check cannot interpret the URL differently
        if (string.IsNullOrEmpty(url) || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\'))
            return false;

        string host;

        var scpMatch = ScpLikeUrlRegex.Match(url);
        if (scpMatch.Success)
        {
            host = scpMatch.Groups["host"].Value;
        }
        else
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return false;

            if (!AllowedSubmoduleSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
                return false;

            host = uri.Host;
        }

        return AllowedSubmoduleHosts.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///   Reads the submodule URLs from the ".gitmodules" file of a repository with Git so that the file is parsed the
    ///   same way as by the following submodule update
    /// </summary>
    /// <param name="repoFolder">The repository worktree</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>Submodule configuration names and their URLs, empty if there is no ".gitmodules" file</returns>
    public static async Task<List<(string Name, string Url)>> ReadSubmoduleUrls(string repoFolder,
        CancellationToken cancellationToken)
    {
        var file = Path.Join(repoFolder, ".gitmodules");

        var result = new List<(string Name, string Url)>();

        if (!File.Exists(file))
            return result;

        var startInfo = new ProcessStartInfo("git")
        {
            CreateNoWindow = true,
            WorkingDirectory = repoFolder,
        };

        startInfo.ArgumentList.Add("config");
        startInfo.ArgumentList.Add("--file");
        startInfo.ArgumentList.Add(file);
        startInfo.ArgumentList.Add("--no-includes");
        startInfo.ArgumentList.Add("--null");
        startInfo.ArgumentList.Add("--get-regexp");
        startInfo.ArgumentList.Add(@"^submodule\..*\.url$");

        var processResult = await ProcessRunHelpers.RunProcessAsync(startInfo, cancellationToken);

        // Exit code 1 means no matching keys
        if (processResult.ExitCode == 1)
            return result;

        if (processResult.ExitCode != 0)
            throw new Exception($"Failed to read submodule configuration: {processResult.FullOutput}");

        // With --null each entry is "key\nvalue\0"
        foreach (var entry in processResult.Output.Split('\0'))
        {
            var trimmed = entry.TrimStart('\n');
            if (trimmed.Length < 1)
                continue;

            var separator = trimmed.IndexOf('\n');
            if (separator < 0)
            {
                // A key without a value
                result.Add((trimmed, string.Empty));
                continue;
            }

            result.Add((trimmed.Substring(0, separator), trimmed.Substring(separator + 1)));
        }

        return result;
    }

    /// <summary>
    ///   Finds submodules in a repository that have URLs which are not allowed
    /// </summary>
    /// <param name="repoFolder">The repository worktree</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>The disallowed submodule entries</returns>
    public static async Task<List<(string Name, string Url)>> FindDisallowedSubmoduleUrls(string repoFolder,
        CancellationToken cancellationToken)
    {
        var urls = await ReadSubmoduleUrls(repoFolder, cancellationToken);
        return urls.Where(u => !IsAllowedSubmoduleUrl(u.Url)).ToList();
    }

    /// <summary>
    ///   Initializes and updates submodules recursively, one level at a time, so that the submodules file of each
    ///   level is checked before Git fetches anything based on it
    /// </summary>
    /// <param name="repoFolder">The repository worktree</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>Null on success, otherwise an error suitable for public job output</returns>
    public static async Task<string?> UpdateSubmodulesWithUrlChecks(string repoFolder,
        CancellationToken cancellationToken)
    {
        return await UpdateSubmodulesWithUrlChecks(repoFolder, repoFolder, 0, cancellationToken);
    }

    private static async Task<string?> UpdateSubmodulesWithUrlChecks(string rootFolder, string repoFolder, int depth,
        CancellationToken cancellationToken)
    {
        var relativePath = Path.GetRelativePath(rootFolder, Path.Join(repoFolder, ".gitmodules"));

        if (depth > MaxSubmoduleDepth)
            return $"Submodules are nested too deeply (at {relativePath}), maximum depth is {MaxSubmoduleDepth}";

        var disallowed = await FindDisallowedSubmoduleUrls(repoFolder, cancellationToken);
        if (disallowed.Count > 0)
        {
            var details = string.Join("\n", disallowed.Select(d => $"  {d.Name} = {d.Url}"));
            return $"Submodules file {relativePath} contains URLs that are not allowed. Only absolute https or " +
                $"ssh URLs pointing to {string.Join(" or ", AllowedSubmoduleHosts)} are allowed. " +
                $"Disallowed entries:\n{details}";
        }

        if (!File.Exists(Path.Join(repoFolder, ".gitmodules")))
            return null;

        await GitRunHelpers.UpdateSubmodules(repoFolder, true, false, cancellationToken);

        foreach (var submodulePath in await GitRunHelpers.SubmodulePaths(repoFolder, cancellationToken, false))
        {
            var error = await UpdateSubmodulesWithUrlChecks(rootFolder, Path.Join(repoFolder, submodulePath),
                depth + 1, cancellationToken);

            if (error != null)
                return error;
        }

        return null;
    }
}
