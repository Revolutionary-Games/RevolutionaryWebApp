namespace CIExecutor.Tests;

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using RevolutionaryWebApp.Server.Common.Services;
using Utilities;
using Xunit;

public sealed class CacheFilesystemTests : IDisposable
{
    private readonly TemporaryFolder temporary = new();
    private readonly IJobOutputForwarder output = Substitute.For<IJobOutputForwarder>();

    [Fact]
    public void RemoveNestedGitEntries_KeepsTopLevelGitAndRemovesOthers()
    {
        var repo = temporary.Join("repo");
        Directory.CreateDirectory(Path.Join(repo, ".git", "hooks"));
        File.WriteAllText(Path.Join(repo, ".git", "config"), "top level");

        // Submodule pointer, nested repository, and a link named .git
        Directory.CreateDirectory(Path.Join(repo, "sub"));
        File.WriteAllText(Path.Join(repo, "sub", ".git"), "gitdir: /somewhere/evil");
        File.WriteAllText(Path.Join(repo, "sub", "keep.txt"), "build cache");
        Directory.CreateDirectory(Path.Join(repo, "deep", "nested", ".git", "hooks"));
        Directory.CreateDirectory(Path.Join(repo, "linked"));
        File.CreateSymbolicLink(Path.Join(repo, "linked", ".git"), temporary.Join("evil-git-dir"));

        Assert.Equal(3, ExecutorCacheHelpers.RemoveNestedGitEntries(repo));

        Assert.Equal("top level", File.ReadAllText(Path.Join(repo, ".git", "config")));
        Assert.True(Directory.Exists(Path.Join(repo, ".git", "hooks")));
        Assert.False(File.Exists(Path.Join(repo, "sub", ".git")));
        Assert.True(File.Exists(Path.Join(repo, "sub", "keep.txt")));
        Assert.False(Path.Exists(Path.Join(repo, "deep", "nested", ".git")));
        Assert.True(Directory.Exists(Path.Join(repo, "deep", "nested")));
        Assert.Null(new FileInfo(Path.Join(repo, "linked", ".git")).LinkTarget);
    }

    [Fact]
    public void RemoveNestedGitEntries_DoesNotFollowLinksOutOfWorktree()
    {
        var outside = temporary.Join("outside");
        Directory.CreateDirectory(Path.Join(outside, "project", ".git"));
        File.WriteAllText(Path.Join(outside, "project", ".git", "config"), "must stay");

        var repo = temporary.Join("repo");
        Directory.CreateDirectory(Path.Join(repo, ".git"));
        Directory.CreateSymbolicLink(Path.Join(repo, "escape"), outside);

        Assert.Equal(0, ExecutorCacheHelpers.RemoveNestedGitEntries(repo));

        Assert.Equal("must stay", File.ReadAllText(Path.Join(outside, "project", ".git", "config")));
    }

    [Fact]
    public void RemoveNestedGitEntries_MissingFolder_DoesNothing()
    {
        Assert.Equal(0, ExecutorCacheHelpers.RemoveNestedGitEntries(temporary.Join("missing")));
    }

    [Fact]
    public void RemoveLinksIntoFolder_RemovesOnlyLinksIntoForbiddenFolder()
    {
        var safe = temporary.Join("executor", "safe");
        Directory.CreateDirectory(Path.Join(safe, "shared", "v10-lfs"));
        Directory.CreateDirectory(Path.Join(safe, "shared", "v12-builds"));
        File.WriteAllText(Path.Join(safe, "shared", "v10-lfs", "object"), "safe data");

        var similarName = temporary.Join("executor", "safe-other");
        Directory.CreateDirectory(similarName);
        var outside = temporary.Join("outside");
        Directory.CreateDirectory(outside);

        var seeded = temporary.Join("executor", "unsafe-v2", "named", "fork", "v22-master-build");
        Directory.CreateDirectory(Path.Join(seeded, ".git"));
        Directory.CreateDirectory(Path.Join(seeded, "sub"));

        Directory.CreateSymbolicLink(Path.Join(seeded, ".git", "lfs"), Path.Join(safe, "shared", "v10-lfs"));
        Directory.CreateSymbolicLink(Path.Join(seeded, "builds"), Path.Join(safe, "shared", "v12-builds"));
        Directory.CreateSymbolicLink(Path.Join(seeded, "sub", "relative"),
            "../../../../../safe/shared");
        Directory.CreateSymbolicLink(Path.Join(seeded, "safe-root"), safe);

        Directory.CreateSymbolicLink(Path.Join(seeded, "keep-outside"), outside);
        Directory.CreateSymbolicLink(Path.Join(seeded, "keep-similar-name"), similarName);
        Directory.CreateSymbolicLink(Path.Join(seeded, "keep-internal"), "sub");

        // The forbidden folder given with a trailing separator must work the same
        Assert.Equal(4, ExecutorCacheHelpers.RemoveLinksIntoFolder(seeded, safe + "/"));

        Assert.False(Path.Exists(Path.Join(seeded, ".git", "lfs")));
        Assert.False(Path.Exists(Path.Join(seeded, "builds")));
        Assert.False(Path.Exists(Path.Join(seeded, "sub", "relative")));
        Assert.False(Path.Exists(Path.Join(seeded, "safe-root")));

        Assert.NotNull(new DirectoryInfo(Path.Join(seeded, "keep-outside")).LinkTarget);
        Assert.NotNull(new DirectoryInfo(Path.Join(seeded, "keep-similar-name")).LinkTarget);
        Assert.NotNull(new DirectoryInfo(Path.Join(seeded, "keep-internal")).LinkTarget);

        // Only the links were deleted, not what they pointed to
        Assert.Equal("safe data", File.ReadAllText(Path.Join(safe, "shared", "v10-lfs", "object")));
        Assert.True(Directory.Exists(Path.Join(safe, "shared", "v12-builds")));
    }

    [Fact]
    public async Task HandleSharedCache_MovesExistingDataToNewSharedCache()
    {
        var source = temporary.Join("repo", ".git", "lfs");
        var destination = temporary.Join("git-shared", "v10-lfs");
        Directory.CreateDirectory(Path.Join(source, "objects"));
        File.WriteAllText(Path.Join(source, "objects", "data"), "downloaded");
        Directory.CreateDirectory(temporary.Join("git-shared"));

        await ExecutorCacheHelpers.HandleSharedCache(source, destination, "v10-lfs", output);

        Assert.Equal(destination, new DirectoryInfo(source).LinkTarget);
        Assert.Equal("downloaded", File.ReadAllText(Path.Join(destination, "objects", "data")));
    }

    [Fact]
    public async Task HandleSharedCache_ReplacesFolderWhenSharedCacheExists()
    {
        var source = temporary.Join("repo", ".git", "lfs");
        var destination = temporary.Join("git-shared", "v10-lfs");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Join(source, "local"), "local");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Join(destination, "shared"), "shared");

        await ExecutorCacheHelpers.HandleSharedCache(source, destination, "v10-lfs", output);

        Assert.Equal(destination, new DirectoryInfo(source).LinkTarget);
        Assert.True(File.Exists(Path.Join(source, "shared")));
        Assert.False(File.Exists(Path.Join(destination, "local")));
    }

    [Fact]
    public async Task HandleSharedCache_KeepsCorrectExistingLink()
    {
        var source = temporary.Join("repo", ".git", "lfs");
        var destination = temporary.Join("git-shared", "v10-lfs");
        Directory.CreateDirectory(destination);
        Directory.CreateDirectory(temporary.Join("repo", ".git"));
        Directory.CreateSymbolicLink(source, destination);

        await ExecutorCacheHelpers.HandleSharedCache(source, destination, "v10-lfs", output);

        Assert.Equal(destination, new DirectoryInfo(source).LinkTarget);
    }

    [Fact]
    public async Task HandleSharedCache_ReplacesLinkToAnotherCacheWithoutTouchingIt()
    {
        // For example a cache seeded from a safe cache which links to the safe LFS data
        var safeLfs = temporary.Join("safe", "shared", "v10-lfs");
        Directory.CreateDirectory(safeLfs);
        File.WriteAllText(Path.Join(safeLfs, "object"), "safe data");

        var source = temporary.Join("repo", ".git", "lfs");
        var destination = temporary.Join("git-shared", "v10-lfs");
        Directory.CreateDirectory(temporary.Join("repo", ".git"));
        Directory.CreateSymbolicLink(source, safeLfs);

        await ExecutorCacheHelpers.HandleSharedCache(source, destination, "v10-lfs", output);

        Assert.Equal(destination, new DirectoryInfo(source).LinkTarget);
        Assert.True(Directory.Exists(destination));
        Assert.Equal("safe data", File.ReadAllText(Path.Join(safeLfs, "object")));
    }

    [Fact]
    public async Task HandleSharedCache_ReplacesDanglingLink()
    {
        var source = temporary.Join("repo", ".git", "lfs");
        var destination = temporary.Join("git-shared", "v10-lfs");
        Directory.CreateDirectory(temporary.Join("repo", ".git"));
        Directory.CreateSymbolicLink(source, temporary.Join("deleted"));

        await ExecutorCacheHelpers.HandleSharedCache(source, destination, "v10-lfs", output);

        Assert.Equal(destination, new DirectoryInfo(source).LinkTarget);
        Assert.True(Directory.Exists(source));
    }

    [Fact]
    public void DeleteOldUnsafeCache_DeletesOnlyOldFolderWithoutFollowingLinks()
    {
        var root = temporary.Join("cache");
        var old = Path.Join(root, ExecutorCacheHelpers.OldUnsafeCacheFolder);
        Directory.CreateDirectory(Path.Join(old, "named", "v22-pull-1-build", ".git", "hooks"));
        File.WriteAllText(Path.Join(old, "named", "v22-pull-1-build", ".git", "hooks", "post-checkout"), "evil");

        var outside = temporary.Join("outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Join(outside, "important"), "keep");
        Directory.CreateSymbolicLink(Path.Join(old, "named", "escape"), outside);

        var safe = Path.Join(root, ExecutorCacheHelpers.SafeCacheFolder, "named");
        var unsafeNew = Path.Join(root, ExecutorCacheHelpers.UnsafeCacheFolder, "named");
        Directory.CreateDirectory(safe);
        Directory.CreateDirectory(unsafeNew);

        ExecutorCacheHelpers.DeleteOldUnsafeCache(root, NullLogger.Instance);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(safe));
        Assert.True(Directory.Exists(unsafeNew));
        Assert.Equal("keep", File.ReadAllText(Path.Join(outside, "important")));

        // Running again when already deleted is fine
        ExecutorCacheHelpers.DeleteOldUnsafeCache(root, NullLogger.Instance);
    }

    public void Dispose()
    {
        temporary.Dispose();
    }
}
