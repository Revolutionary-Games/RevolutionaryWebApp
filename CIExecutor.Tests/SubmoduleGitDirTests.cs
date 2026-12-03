namespace CIExecutor.Tests;

using System;
using System.IO;
using System.Runtime.Versioning;
using Utilities;
using Xunit;

/// <summary>
///   Tests with real Git that an unsafe job can't make host Git run its code through a submodule ".git" file
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class SubmoduleGitDirTests : IDisposable
{
    private readonly TemporaryFolder temporary = new();

    private readonly string repo;
    private readonly string marker;

    public SubmoduleGitDirTests()
    {
        repo = temporary.Join("main");
        marker = temporary.Join("hook-ran");

        var library = temporary.Join("library");
        Directory.CreateDirectory(library);
        Git(library, "init", "-q");
        File.WriteAllText(Path.Join(library, "file.txt"), "library");
        Git(library, "add", "file.txt");
        Git(library, "commit", "-q", "-m", "library");

        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        File.WriteAllText(Path.Join(repo, "file.txt"), "main");
        Git(repo, "add", "file.txt");
        Git(repo, "submodule", "add", "-q", library, "sub");
        Git(repo, "commit", "-q", "-m", "main");
    }

    [Fact]
    public void RedirectedSubmoduleGitDir_RunsHookWithoutCleanup()
    {
        // This checks that the attack the cleanup protects against works, so that the other test is meaningful
        PoisonSubmodule();

        UpdateSubmodules();

        Assert.True(File.Exists(marker));
    }

    [Fact]
    public void RedirectedSubmoduleGitDir_IsRestoredByCleanup()
    {
        PoisonSubmodule();
        File.WriteAllText(Path.Join(repo, "sub", "build-cache.txt"), "cached");

        Assert.Equal(1, ExecutorCacheHelpers.RemoveNestedGitEntries(repo));
        UpdateSubmodules();

        Assert.False(File.Exists(marker));
        Assert.Equal("gitdir: ../.git/modules/sub", File.ReadAllText(Path.Join(repo, "sub", ".git")).Trim());
        Assert.Equal("library", File.ReadAllText(Path.Join(repo, "sub", "file.txt")));
        Assert.Equal("cached", File.ReadAllText(Path.Join(repo, "sub", "build-cache.txt")));
    }

    public void Dispose()
    {
        temporary.Dispose();
    }

    private static void Git(string folder, params string[] arguments)
    {
        TestProcessRunner.Run("git", folder, ["-c", "protocol.file.allow=always", .. arguments]);
    }

    /// <summary>
    ///   Does what a malicious job could do in its container: points the submodule to a Git directory with a hook
    /// </summary>
    private void PoisonSubmodule()
    {
        var evil = temporary.Join("evil-git-dir");
        TestProcessRunner.Run("cp", temporary.Path, "-r", Path.Join(repo, ".git", "modules", "sub"), evil);

        var hook = Path.Join(evil, "hooks", "post-checkout");
        Directory.CreateDirectory(Path.Join(evil, "hooks"));
        File.WriteAllText(hook, $"#!/bin/sh\ntouch '{marker}'\n");
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        File.WriteAllText(Path.Join(repo, "sub", ".git"), $"gitdir: {evil}\n");
    }

    /// <summary>
    ///   The same submodule update that the executor runs on the host
    /// </summary>
    private void UpdateSubmodules()
    {
        Git(repo, "submodule", "update", "--init", "--recursive", "--force");
    }
}
