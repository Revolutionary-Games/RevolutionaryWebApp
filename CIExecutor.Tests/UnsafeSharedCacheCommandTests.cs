namespace CIExecutor.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using Utilities;
using Xunit;

/// <summary>
///   Runs the commands that unsafe jobs use to link their shared caches with bash directly instead of in a container
/// </summary>
public sealed class UnsafeSharedCacheCommandTests : IDisposable
{
    private readonly TemporaryFolder temporary = new();

    [Fact]
    public void Commands_SkipGitMetadataAndInvalidPaths()
    {
        var repo = temporary.Join("repo");
        var shared = temporary.Join("shared");

        var commands = ExecutorCacheHelpers.CreateUnsafeSharedCacheCommands(repo, shared,
            new Dictionary<string, string>
            {
                { ".git/lfs", "v10-lfs" },
                { ".git/hooks", "hooks" },
                { "sub/.git", "sub-git" },
                { "../outside", "v1-outside" },
                { "builds/../../outside", "v1-outside2" },
                { "native_libs", "nested/name" },
                { "native", ".." },
                { "builds", "v12-builds" },
            });

        // Only the valid "builds" entry creates commands
        Assert.Equal(2, commands.Count);
        Assert.All(commands, c => Assert.Contains("v12-builds", c, StringComparison.Ordinal));
    }

    [Fact]
    public void Commands_MoveExistingDataAndLinkSharedCaches()
    {
        var repo = temporary.Join("repo");
        var shared = temporary.Join("shared");
        Directory.CreateDirectory(Path.Join(repo, "builds"));
        File.WriteAllText(Path.Join(repo, "builds", "existing"), "old build");
        Directory.CreateDirectory(shared);

        var caches = new Dictionary<string, string>
        {
            { "builds", "v12-builds" },
            { ".godot/imported", "v20-import" },
        };

        RunCommands(ExecutorCacheHelpers.CreateUnsafeSharedCacheCommands(repo, shared, caches));

        Assert.Equal(Path.Join(shared, "v12-builds"), new DirectoryInfo(Path.Join(repo, "builds")).LinkTarget);
        Assert.Equal("old build", File.ReadAllText(Path.Join(shared, "v12-builds", "existing")));
        Assert.Equal(Path.Join(shared, "v20-import"),
            new DirectoryInfo(Path.Join(repo, ".godot", "imported")).LinkTarget);

        // A later job (for example in a newly seeded checkout) uses the existing shared data
        var otherRepo = temporary.Join("other-repo");
        Directory.CreateDirectory(Path.Join(otherRepo, "builds"));
        File.WriteAllText(Path.Join(otherRepo, "builds", "local"), "local");

        RunCommands(ExecutorCacheHelpers.CreateUnsafeSharedCacheCommands(otherRepo, shared, caches));

        Assert.Equal(Path.Join(shared, "v12-builds"), new DirectoryInfo(Path.Join(otherRepo, "builds")).LinkTarget);
        Assert.True(File.Exists(Path.Join(otherRepo, "builds", "existing")));
        Assert.False(File.Exists(Path.Join(shared, "v12-builds", "local")));

        // Running again in the same checkout keeps the links working
        RunCommands(ExecutorCacheHelpers.CreateUnsafeSharedCacheCommands(otherRepo, shared, caches));
        Assert.True(File.Exists(Path.Join(otherRepo, "builds", "existing")));
    }

    [Fact]
    public void Commands_ReplaceLinksToOtherCaches()
    {
        // A checkout seeded from a safe cache can have links to folders the container can't access
        var repo = temporary.Join("repo");
        var shared = temporary.Join("shared");
        var safeShared = temporary.Join("safe-shared", "v12-builds");
        Directory.CreateDirectory(repo);
        Directory.CreateDirectory(safeShared);
        File.WriteAllText(Path.Join(safeShared, "safe"), "safe");
        Directory.CreateSymbolicLink(Path.Join(repo, "builds"), safeShared);

        RunCommands(ExecutorCacheHelpers.CreateUnsafeSharedCacheCommands(repo, shared,
            new Dictionary<string, string> { { "builds", "v12-builds" } }));

        Assert.Equal(Path.Join(shared, "v12-builds"), new DirectoryInfo(Path.Join(repo, "builds")).LinkTarget);
        Assert.Equal("safe", File.ReadAllText(Path.Join(safeShared, "safe")));
    }

    [Fact]
    public void Commands_QuotePathsSafely()
    {
        var repo = temporary.Join("repo with 'quotes' and $(spaces)");
        var shared = temporary.Join("shared");
        var marker = temporary.Join("injected");
        Directory.CreateDirectory(repo);

        var cachePath = $"x'; touch '{marker}'; echo '";

        RunCommands(ExecutorCacheHelpers.CreateUnsafeSharedCacheCommands(repo, shared,
            new Dictionary<string, string> { { cachePath, "v1-cache" } }));

        Assert.False(File.Exists(marker));
        Assert.Equal(Path.Join(shared, "v1-cache"), new DirectoryInfo(Path.Join(repo, cachePath)).LinkTarget);
    }

    [Theory]
    [InlineData("simple", "'simple'")]
    [InlineData("it's", "'it'\"'\"'s'")]
    [InlineData("$(whoami)", "'$(whoami)'")]
    public void QuoteShellArgument_QuotesValues(string value, string expected)
    {
        Assert.Equal(expected, ExecutorCacheHelpers.QuoteShellArgument(value));
    }

    public void Dispose()
    {
        temporary.Dispose();
    }

    private void RunCommands(List<string> commands)
    {
        var script = temporary.Join($"script-{Guid.NewGuid():N}.sh");
        File.WriteAllLines(script, commands);
        TestProcessRunner.Run("bash", temporary.Path, script);
    }
}
