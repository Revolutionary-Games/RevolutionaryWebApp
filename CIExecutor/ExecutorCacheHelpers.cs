namespace CIExecutor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Mono.Unix;
using RevolutionaryWebApp.Server.Common.Services;
using RevolutionaryWebApp.Shared.Utilities;

/// <summary>
///   The executor cache folder layout and the security-sensitive cache handling. This is separate from
///   <see cref="JobExecutor"/> so that the logic can be tested without running podman.
/// </summary>
public static class ExecutorCacheHelpers
{
    public const string SafeCacheFolder = "executor/safe";

    /// <summary>
    ///   Folder for unsafe job caches. Changed from "executor/unsafe" when unsafe jobs lost write access to the
    ///   cached Git metadata, as the old caches may contain malicious Git hooks or configuration.
    /// </summary>
    public const string UnsafeCacheFolder = "executor/unsafe-v2";

    public const string OldUnsafeCacheFolder = "executor/unsafe";

    /// <summary>
    ///   Maximum number of characters taken from the fork name for a cache folder (a hash is added after this)
    /// </summary>
    public const int MaxForkNameLengthInCache = 32;

    /// <summary>
    ///   Calculates the cache folders a job uses
    /// </summary>
    /// <param name="cacheRootFolder">The base folder of the whole executor cache</param>
    /// <param name="isSafe">True for safe jobs</param>
    /// <param name="forkRepository">The fork an unsafe job is from</param>
    /// <returns>The folders for the job</returns>
    public static JobCacheFolders GetJobCacheFolders(string cacheRootFolder, bool isSafe, string? forkRepository)
    {
        var safeCacheBaseFolder = Path.Join(cacheRootFolder, SafeCacheFolder);
        var cacheBaseFolder = isSafe ? safeCacheBaseFolder : Path.Join(cacheRootFolder, UnsafeCacheFolder);

        var jobCacheBaseFolder = Path.Join(cacheBaseFolder, "named");

        // Cache names come from the CI configuration in the built commit, so unsafe jobs could name any cache.
        // Each fork gets its own folder so that one fork can't modify caches used by another one.
        if (!isSafe)
            jobCacheBaseFolder = Path.Join(jobCacheBaseFolder, GetForkCacheFolderName(forkRepository));

        // Only the host writes to the Git folder, so it is safe for host Git to follow links into it
        var unsafeGitCacheFolder = Path.Join(cacheBaseFolder, "git-shared");

        return new JobCacheFolders(cacheBaseFolder, Path.Join(cacheBaseFolder, "shared"), unsafeGitCacheFolder,
            safeCacheBaseFolder, jobCacheBaseFolder);
    }

    /// <summary>
    ///   Creates a folder name for the caches of a fork. The readable part is limited in length, and a hash of the full
    ///   name keeps truncated names unique.
    /// </summary>
    /// <param name="forkRepository">Full name of the fork, like "owner/repo"</param>
    /// <returns>A folder name safe to use as a single path component</returns>
    public static string GetForkCacheFolderName(string? forkRepository)
    {
        if (string.IsNullOrWhiteSpace(forkRepository))
            return "unknown-fork";

        // GitHub names are case-insensitive
        var normalized = forkRepository.Trim().ToLowerInvariant();

        var readable = new StringBuilder(MaxForkNameLengthInCache);
        foreach (var character in normalized)
        {
            if (readable.Length >= MaxForkNameLengthInCache)
                break;

            readable.Append(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '-');
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));

        return $"{readable}-{hash[..12]}";
    }

    /// <summary>
    ///   Converts a cache name from a CI configuration to a folder name
    /// </summary>
    /// <param name="cachePath">The cache name, which may contain "{Branch}"</param>
    /// <param name="branch">The branch to put in the name</param>
    /// <returns>A folder name usable as a single path component</returns>
    /// <exception cref="InvalidOperationException">If the result is not a valid folder name</exception>
    public static string HandleCacheTemplates(string cachePath, string branch)
    {
        var name = cachePath.Replace("{Branch}", branch).Replace("/", "-");
        if (name is "" or "." or "..")
            throw new InvalidOperationException("Invalid CI cache folder name");

        return name;
    }

    /// <summary>
    ///   Gets the folders that a new job cache can be initialized from, in the order they should be tried
    /// </summary>
    /// <param name="loadFrom">The cache names from the CI configuration</param>
    /// <param name="branch">The branch of the job</param>
    /// <param name="folders">The cache folders of the job</param>
    /// <param name="isSafe">True for safe jobs</param>
    /// <returns>The folders to try, and whether each one is a safe cache being used to seed an unsafe one</returns>
    public static List<(string Path, bool FromSafe)> GetCacheCopySources(IEnumerable<string> loadFrom,
        string branch, JobCacheFolders folders, bool isSafe)
    {
        var names = loadFrom.Select(p => HandleCacheTemplates(p, branch)).ToList();

        var result = names.Select(n => (Path: Path.Join(folders.JobCacheBaseFolder, n), FromSafe: false)).ToList();

        // Unsafe jobs can be seeded from safe caches when there is no unsafe one yet. Copying in this direction
        // can't let unsafe jobs modify the safe caches.
        if (!isSafe)
        {
            var safeNamedFolder = Path.Join(folders.SafeCacheBaseFolder, "named");
            result.AddRange(names.Select(n => (Path: Path.Join(safeNamedFolder, n), FromSafe: true)));
        }

        return result;
    }

    /// <summary>
    ///   Checks if a shared cache path is the Git LFS data, which is the only part of the Git metadata that unsafe jobs
    ///   can share
    /// </summary>
    /// <param name="path">The shared cache path relative to the repository root</param>
    /// <returns>True if the path is inside the LFS data folder</returns>
    public static bool IsLfsCachePath(string path)
    {
        return path == ".git/lfs" || path.StartsWith(".git/lfs/", StringComparison.Ordinal);
    }

    /// <summary>
    ///   Deletes all Git metadata entries below the top level of a repository worktree. Submodules have a ".git" file
    ///   pointing to their Git directory, and an unsafe job could point it at a directory with malicious hooks or
    ///   configuration. Submodule update recreates the correct files afterwards.
    /// </summary>
    /// <param name="folder">The worktree root</param>
    /// <returns>The number of deleted entries</returns>
    public static int RemoveNestedGitEntries(string folder)
    {
        if (!Directory.Exists(folder))
            return 0;

        int removed = 0;
        var root = new DirectoryInfo(folder);
        var foldersToCheck = new Stack<DirectoryInfo>();
        foldersToCheck.Push(root);

        while (foldersToCheck.Count > 0)
        {
            var current = foldersToCheck.Pop();
            var isRoot = ReferenceEquals(current, root);

            foreach (var entry in current.EnumerateFileSystemInfos("*", CreateEnumerationOptions()))
            {
                if (entry.Name == ".git")
                {
                    // The real repository metadata is only the top level one
                    if (isRoot)
                        continue;

                    if (entry is DirectoryInfo directory && entry.LinkTarget == null)
                    {
                        directory.Delete(true);
                    }
                    else
                    {
                        // Files and symbolic links (deleting a link doesn't touch its target)
                        File.Delete(entry.FullName);
                    }

                    ++removed;
                    continue;
                }

                // Symbolic links are never followed so that this cannot be made to touch anything outside the worktree
                if (entry is DirectoryInfo subfolder && entry.LinkTarget == null)
                    foldersToCheck.Push(subfolder);
            }
        }

        return removed;
    }

    /// <summary>
    ///   Deletes symbolic links within a folder that point into another folder. Links are not followed.
    /// </summary>
    /// <param name="folder">The folder to check recursively</param>
    /// <param name="forbiddenTarget">Links pointing to this folder or inside it are deleted</param>
    /// <returns>The number of deleted links</returns>
    public static int RemoveLinksIntoFolder(string folder, string forbiddenTarget)
    {
        if (!Directory.Exists(folder))
            return 0;

        var forbidden = Path.TrimEndingDirectorySeparator(Path.GetFullPath(forbiddenTarget));

        int removed = 0;
        var foldersToCheck = new Stack<DirectoryInfo>();
        foldersToCheck.Push(new DirectoryInfo(folder));

        while (foldersToCheck.Count > 0)
        {
            var current = foldersToCheck.Pop();

            foreach (var entry in current.EnumerateFileSystemInfos("*", CreateEnumerationOptions()))
            {
                var linkTarget = entry.LinkTarget;
                if (linkTarget == null)
                {
                    if (entry is DirectoryInfo subfolder)
                        foldersToCheck.Push(subfolder);

                    continue;
                }

                var resolved = Path.GetFullPath(linkTarget, current.FullName);
                if (resolved == forbidden ||
                    resolved.StartsWith(forbidden + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    File.Delete(entry.FullName);
                    ++removed;
                }
            }
        }

        return removed;
    }

    /// <summary>
    ///   Makes a folder in a job cache a link to a shared cache. Existing data in the folder is moved to the shared
    ///   cache if the shared cache doesn't exist yet.
    /// </summary>
    /// <param name="fullSource">The folder in the job cache</param>
    /// <param name="fullDestination">The shared cache folder</param>
    /// <param name="destination">Name of the shared cache for messages</param>
    /// <param name="output">Where to report what was done</param>
    public static async Task HandleSharedCache(string fullSource, string fullDestination, string destination,
        IJobOutputForwarder output)
    {
        // TODO: is a separate handling needed for when the fullSource is a single file and
        // not a directory?

        var existingLinkTarget = new FileInfo(fullSource).LinkTarget;
        var isAlreadySymlink = existingLinkTarget != null;

        if (isAlreadySymlink && Path.GetFullPath(existingLinkTarget!, PathParser.GetParentPath(fullSource)) !=
            Path.GetFullPath(fullDestination))
        {
            await output.ForwardOutputToActiveSection(
                $"Replacing link {Path.GetFileName(fullSource)} that points to a different cache\n");

            // Deletes only the link and not what it points to
            File.Delete(fullSource);
            isAlreadySymlink = false;
        }

        if (Directory.Exists(fullSource) && !Directory.Exists(fullDestination) && !isAlreadySymlink)
        {
            await output.ForwardOutputToActiveSection($"Using existing folder to create shared cache {destination}\n");
            Directory.Move(fullSource, fullDestination);
        }

        if (!Directory.Exists(fullDestination))
        {
            await output.ForwardOutputToActiveSection($"Creating new shared cache {destination}\n");
            Directory.CreateDirectory(fullDestination);
        }

        if (isAlreadySymlink)
            return;

        if (Directory.Exists(fullSource))
        {
            await output.ForwardOutputToActiveSection(
                $"Deleting existing directory {Path.GetFileName(fullSource)} to link to shared cache {destination}\n");
            Directory.Delete(fullSource, true);
        }

        // Make sure the folder we are going to create the symbolic link in exists
        Directory.CreateDirectory(PathParser.GetParentPath(fullSource));

        await output.ForwardOutputToActiveSection($"Using shared cache {destination}\n");
        new UnixSymbolicLinkInfo(fullSource).CreateSymbolicLinkTo(fullDestination);
    }

    /// <summary>
    ///   Creates the podman arguments for mounting the job folders
    /// </summary>
    /// <param name="isSafe">True for safe jobs</param>
    /// <param name="buildRootFolder">The job cache folder containing the repository</param>
    /// <param name="folders">The cache folders of the job</param>
    /// <returns>The arguments to add to the podman command</returns>
    public static List<string> CreateMountArguments(bool isSafe, string buildRootFolder, JobCacheFolders folders)
    {
        var arguments = new List<string>
        {
            "--mount",
            $"type=bind,source={buildRootFolder},destination={buildRootFolder},relabel=shared",
        };

        if (!isSafe)
        {
            // Unsafe jobs can write to the Git metadata only through a disposable overlay layer. Otherwise, they could
            // add hooks or configuration that the host Git would run in the next job. The worktree mount above stays
            // writable so build caches persist. The overlay is a mount point, so it cannot be removed or replaced from
            // inside the container.
            var gitFolder = Path.Join(buildRootFolder, ".git");
            arguments.Add("--volume");
            arguments.Add($"{gitFolder}:{gitFolder}:O");

            // The shared Git LFS data that ".git/lfs" links to is also an overlay, so that Git LFS inside the
            // container keeps working, but the job can't modify the data the host uses
            arguments.Add("--volume");
            arguments.Add($"{folders.UnsafeGitCacheFolder}:{folders.UnsafeGitCacheFolder}:O");
        }

        arguments.Add("--mount");
        arguments.Add(
            $"type=bind,source={folders.SharedCacheFolder},destination={folders.SharedCacheFolder},relabel=shared");

        return arguments;
    }

    /// <summary>
    ///   Creates the shell commands that link the shared caches of an unsafe job inside its container. The host never
    ///   follows these links, as the job can write to the shared caches.
    /// </summary>
    /// <param name="folder">The repository folder</param>
    /// <param name="sharedCacheFolder">The shared cache folder of the job</param>
    /// <param name="caches">The shared caches from the CI configuration</param>
    /// <returns>The commands to run inside the container</returns>
    public static List<string> CreateUnsafeSharedCacheCommands(string folder, string sharedCacheFolder,
        Dictionary<string, string> caches)
    {
        var commands = new List<string>();

        foreach (var (relativePath, cacheName) in caches)
        {
            var sourcePath = Path.GetFullPath(Path.Join(folder, relativePath));
            if (!sourcePath.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relativePath.Split('/').Contains(".git") || Path.GetFileName(cacheName) != cacheName ||
                cacheName is "" or "." or "..")
            {
                continue;
            }

            var targetPath = Path.Join(sharedCacheFolder, cacheName);
            var source = QuoteShellArgument(sourcePath);
            var target = QuoteShellArgument(targetPath);
            var parent = QuoteShellArgument(Path.GetDirectoryName(sourcePath)!);

            // Only real folders are moved to create the shared cache. An existing link is just replaced below.
            commands.Add($"if [ -d {source} ] && [ ! -L {source} ] && [ ! -e {target} ]; then " +
                $"mv -- {source} {target} || exit 1; fi");
            commands.Add($"mkdir -p -- {parent} {target} && rm -rf -- {source} && " +
                $"ln -s -- {target} {source} || exit 1");
        }

        return commands;
    }

    /// <summary>
    ///   Deletes the unsafe job cache folder used by older executor versions. It can't be trusted, as unsafe jobs
    ///   could write to its Git metadata.
    /// </summary>
    /// <param name="cacheRootFolder">The base folder of the executor cache</param>
    /// <param name="logger">Logger for reporting the deletion</param>
    public static void DeleteOldUnsafeCache(string cacheRootFolder, ILogger logger)
    {
        var oldFolder = Path.Join(cacheRootFolder, OldUnsafeCacheFolder);

        if (!Directory.Exists(oldFolder))
            return;

        logger.LogInformation("Deleting old unsafe job cache at {Folder}", oldFolder);

        // Recursive delete doesn't follow symbolic links, so links left by jobs can't redirect this
        Directory.Delete(oldFolder, true);
    }

    public static string QuoteShellArgument(string value)
    {
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }

    private static EnumerationOptions CreateEnumerationOptions()
    {
        return new EnumerationOptions
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
        };
    }
}
