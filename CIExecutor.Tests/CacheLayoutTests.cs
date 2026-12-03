namespace CIExecutor.Tests;

using System;
using System.IO;
using System.Linq;
using Xunit;

public class CacheLayoutTests
{
    private const string Root = "/cache";

    [Fact]
    public void SafeJob_UsesSafeFoldersWithoutForkFolder()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, true, "someone/Thrive");

        Assert.Equal("/cache/executor/safe", folders.CacheBaseFolder);
        Assert.Equal("/cache/executor/safe/shared", folders.SharedCacheFolder);
        Assert.Equal("/cache/executor/safe/named", folders.JobCacheBaseFolder);
        Assert.Equal("/cache/executor/safe", folders.SafeCacheBaseFolder);
    }

    [Fact]
    public void UnsafeJob_UsesSeparateFoldersFromSafeJobs()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "someone/Thrive");

        Assert.Equal("/cache/executor/unsafe-v2", folders.CacheBaseFolder);
        Assert.Equal("/cache/executor/unsafe-v2/shared", folders.SharedCacheFolder);
        Assert.Equal("/cache/executor/unsafe-v2/git-shared", folders.UnsafeGitCacheFolder);
        Assert.Equal("/cache/executor/safe", folders.SafeCacheBaseFolder);

        foreach (var folder in new[]
                 {
                     folders.CacheBaseFolder, folders.SharedCacheFolder, folders.UnsafeGitCacheFolder,
                     folders.JobCacheBaseFolder,
                 })
        {
            Assert.False(IsInside(folder, folders.SafeCacheBaseFolder), folder);
        }
    }

    [Fact]
    public void UnsafeJob_DoesNotUseOldUnsafeCacheFolder()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "someone/Thrive");

        var oldFolder = Path.Join(Root, ExecutorCacheHelpers.OldUnsafeCacheFolder);
        Assert.False(IsInside(folders.CacheBaseFolder, oldFolder));
        Assert.False(IsInside(folders.JobCacheBaseFolder, oldFolder));
    }

    [Fact]
    public void UnsafeJobs_FromDifferentForks_UseDifferentJobCacheFolders()
    {
        var first = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "first/Thrive");
        var second = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "second/Thrive");

        Assert.NotEqual(first.JobCacheBaseFolder, second.JobCacheBaseFolder);
        Assert.StartsWith("/cache/executor/unsafe-v2/named/", first.JobCacheBaseFolder, StringComparison.Ordinal);

        // Shared caches are intentionally shared between all forks
        Assert.Equal(first.SharedCacheFolder, second.SharedCacheFolder);
        Assert.Equal(first.UnsafeGitCacheFolder, second.UnsafeGitCacheFolder);
    }

    [Fact]
    public void UnsafeJobs_FromSameForkWithDifferentCase_UseSameFolder()
    {
        var first = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "Someone/Thrive");
        var second = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, " someone/thrive ");

        Assert.Equal(first.JobCacheBaseFolder, second.JobCacheBaseFolder);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ForkFolderName_MissingFork_UsesUnknownFolder(string? fork)
    {
        Assert.Equal("unknown-fork", ExecutorCacheHelpers.GetForkCacheFolderName(fork));
    }

    [Theory]
    [InlineData("someone/Thrive")]
    [InlineData("../../../etc")]
    [InlineData("a/b/c/../d")]
    [InlineData("..")]
    [InlineData("name with spaces and 'quotes'")]
    [InlineData("very-long-organization-name-that-goes-on-and-on/and-a-very-long-repository-name")]
    public void ForkFolderName_IsSingleSafePathComponentWithLimitedLength(string fork)
    {
        var name = ExecutorCacheHelpers.GetForkCacheFolderName(fork);

        Assert.True(name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_'), name);
        Assert.NotEqual(".", name);
        Assert.NotEqual("..", name);

        // Readable part, separator, and 12 hash characters
        Assert.True(name.Length <= ExecutorCacheHelpers.MaxForkNameLengthInCache + 1 + 12, name);
    }

    [Fact]
    public void ForkFolderName_ReadablePartIsTruncatedFromTheFullName()
    {
        var name = ExecutorCacheHelpers.GetForkCacheFolderName("Someone/Thrive");

        Assert.StartsWith("someone-thrive-", name, StringComparison.Ordinal);
        Assert.Equal("someone-thrive-".Length + 12, name.Length);
    }

    [Fact]
    public void ForkFolderName_ForksWithSameTruncatedName_AreStillDifferent()
    {
        var prefix = new string('a', ExecutorCacheHelpers.MaxForkNameLengthInCache);

        var first = ExecutorCacheHelpers.GetForkCacheFolderName(prefix + "/first");
        var second = ExecutorCacheHelpers.GetForkCacheFolderName(prefix + "/second");

        Assert.NotEqual(first, second);
        Assert.StartsWith(prefix + "-", first, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v22-{Branch}-build", "master", "v22-master-build")]
    [InlineData("v22-{Branch}-build", "pull/123", "v22-pull-123-build")]
    [InlineData("v22-{Branch}-build", "feature/some/thing", "v22-feature-some-thing-build")]
    [InlineData("v22-master-build", "pull/1", "v22-master-build")]
    public void CacheTemplates_CreateSingleFolderNames(string template, string branch, string expected)
    {
        Assert.Equal(expected, ExecutorCacheHelpers.HandleCacheTemplates(template, branch));
    }

    [Theory]
    [InlineData("{Branch}", "..")]
    [InlineData("{Branch}", ".")]
    [InlineData("{Branch}", "")]
    [InlineData("..", "master")]
    public void CacheTemplates_RejectInvalidFolderNames(string template, string branch)
    {
        Assert.Throws<InvalidOperationException>(() => ExecutorCacheHelpers.HandleCacheTemplates(template, branch));
    }

    [Fact]
    public void CacheCopySources_ForSafeJob_OnlyUseSafeCaches()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, true, null);

        var sources = ExecutorCacheHelpers.GetCacheCopySources(["v22-{Branch}-build", "v22-master-build"],
            "feature", folders, true);

        Assert.Equal(
        [
            ("/cache/executor/safe/named/v22-feature-build", false),
            ("/cache/executor/safe/named/v22-master-build", false),
        ], sources);
    }

    [Fact]
    public void CacheCopySources_ForUnsafeJob_TryForkCachesBeforeSeedingFromSafeCaches()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "someone/Thrive");

        var sources = ExecutorCacheHelpers.GetCacheCopySources(["v22-{Branch}-build", "v22-master-build"],
            "pull/5", folders, false);

        Assert.Equal(4, sources.Count);

        Assert.Equal(Path.Join(folders.JobCacheBaseFolder, "v22-pull-5-build"), sources[0].Path);
        Assert.False(sources[0].FromSafe);
        Assert.Equal(Path.Join(folders.JobCacheBaseFolder, "v22-master-build"), sources[1].Path);
        Assert.False(sources[1].FromSafe);

        Assert.Equal("/cache/executor/safe/named/v22-pull-5-build", sources[2].Path);
        Assert.True(sources[2].FromSafe);
        Assert.Equal("/cache/executor/safe/named/v22-master-build", sources[3].Path);
        Assert.True(sources[3].FromSafe);
    }

    [Theory]
    [InlineData(".git/lfs", true)]
    [InlineData(".git/lfs/objects", true)]
    [InlineData(".git", false)]
    [InlineData(".git/hooks", false)]
    [InlineData(".git/config", false)]
    [InlineData(".git/lfsx", false)]
    [InlineData(".github/lfs", false)]
    [InlineData("lfs", false)]
    public void LfsCachePath_OnlyMatchesLfsDataFolder(string path, bool expected)
    {
        Assert.Equal(expected, ExecutorCacheHelpers.IsLfsCachePath(path));
    }

    [Fact]
    public void MountArguments_ForSafeJob_HaveNoOverlays()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, true, null);
        var buildRoot = Path.Join(folders.JobCacheBaseFolder, "v22-master-build");

        var arguments = ExecutorCacheHelpers.CreateMountArguments(true, buildRoot, folders);

        Assert.Equal(
        [
            "--mount", $"type=bind,source={buildRoot},destination={buildRoot},relabel=shared",
            "--mount",
            $"type=bind,source={folders.SharedCacheFolder},destination={folders.SharedCacheFolder},relabel=shared",
        ], arguments);
    }

    [Fact]
    public void MountArguments_ForUnsafeJob_ProtectGitMetadataAndLfsData()
    {
        var folders = ExecutorCacheHelpers.GetJobCacheFolders(Root, false, "someone/Thrive");
        var buildRoot = Path.Join(folders.JobCacheBaseFolder, "v22-pull-5-build");
        var gitFolder = Path.Join(buildRoot, ".git");

        var arguments = ExecutorCacheHelpers.CreateMountArguments(false, buildRoot, folders);

        // The worktree persists so that build caches work
        Assert.Contains($"type=bind,source={buildRoot},destination={buildRoot},relabel=shared", arguments);

        // Git metadata and the LFS data the host uses are only writable through disposable overlays
        Assert.Contains($"{gitFolder}:{gitFolder}:O", arguments);
        Assert.Contains($"{folders.UnsafeGitCacheFolder}:{folders.UnsafeGitCacheFolder}:O", arguments);
        Assert.DoesNotContain(arguments,
            a => a.StartsWith("type=bind", StringComparison.Ordinal) &&
                (a.Contains(gitFolder, StringComparison.Ordinal) ||
                    a.Contains(folders.UnsafeGitCacheFolder, StringComparison.Ordinal)));

        // Unsafe jobs never get access to the safe caches
        Assert.DoesNotContain(arguments, a => a.Contains(folders.SafeCacheBaseFolder, StringComparison.Ordinal));
    }

    private static bool IsInside(string path, string folder)
    {
        return path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);
    }
}
