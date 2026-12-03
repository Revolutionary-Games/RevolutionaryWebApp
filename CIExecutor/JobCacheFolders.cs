namespace CIExecutor;

/// <summary>
///   The cache folders used by a job
/// </summary>
/// <param name="CacheBaseFolder">Base folder of the safe or unsafe caches</param>
/// <param name="SharedCacheFolder">Shared caches that jobs can write to</param>
/// <param name="UnsafeGitCacheFolder">Shared Git LFS data of unsafe jobs that only the host writes to</param>
/// <param name="SafeCacheBaseFolder">Base folder of the safe caches</param>
/// <param name="JobCacheBaseFolder">Folder containing the named job caches (repository checkouts)</param>
public record JobCacheFolders(string CacheBaseFolder, string SharedCacheFolder, string UnsafeGitCacheFolder,
    string SafeCacheBaseFolder, string JobCacheBaseFolder);
