namespace CIExecutor.Tests;

using System;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using RevolutionaryWebApp.Server.Common.Utilities;
using Utilities;
using Xunit;

public class JobInputChecksTests
{
    [Theory]
    [InlineData("https://github.com/Revolutionary-Games/Thrive.git")]
    [InlineData("https://GitHub.com/Revolutionary-Games/Thrive")]
    [InlineData("https://gitlab.com/someone/project.git")]
    [InlineData("ssh://git@github.com/Revolutionary-Games/Thrive.git")]
    [InlineData("git@github.com:Revolutionary-Games/Thrive.git")]
    [InlineData("git@gitlab.com:someone/project.git")]
    public void SubmoduleUrl_AllowedHostsAreAccepted(string url)
    {
        Assert.True(JobInputChecks.IsAllowedSubmoduleUrl(url));
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://example.com/repo.git")]
    [InlineData("https://github.com.example.com/repo.git")]
    [InlineData("https://github.com@example.com/repo.git")]
    [InlineData("https://example.com\\@github.com/repo.git")]
    [InlineData("https://notgithub.com/repo.git")]
    [InlineData("http://github.com/repo.git")]
    [InlineData("git://github.com/repo.git")]
    [InlineData("file:///home/user/repo")]
    [InlineData("/home/user/repo")]
    [InlineData("../other.git")]
    [InlineData("./other")]
    [InlineData("git@example.com:repo.git")]
    [InlineData("example.com:github.com/repo.git")]
    [InlineData("ext::sh -c touch% /tmp/pwned")]
    [InlineData("-uhttps://github.com/repo.git")]
    [InlineData("https://github.com/repo.git\nhttps://example.com")]
    public void SubmoduleUrl_OtherUrlsAreRejected(string url)
    {
        Assert.False(JobInputChecks.IsAllowedSubmoduleUrl(url));
    }

    [Fact]
    public async Task LimitedRead_ReadsSmallFile()
    {
        using var temporary = new TemporaryFolder();
        var file = temporary.Join("config.yml");
        await File.WriteAllTextAsync(file, "﻿jobs: {}\n");

        var text = await LimitedSizeFileReader.ReadLimitedSizeTextFile(file, 100, CancellationToken.None);

        Assert.Equal("jobs: {}\n", text);
    }

    [Fact]
    public async Task LimitedRead_ExactlyMaxSizeIsAllowed()
    {
        using var temporary = new TemporaryFolder();
        var file = temporary.Join("config.yml");
        await File.WriteAllTextAsync(file, new string('a', 100));

        var text = await LimitedSizeFileReader.ReadLimitedSizeTextFile(file, 100, CancellationToken.None);

        Assert.Equal(100, text.Length);
    }

    [Fact]
    public async Task LimitedRead_TooLargeFileIsRejected()
    {
        using var temporary = new TemporaryFolder();
        var file = temporary.Join("config.yml");
        await File.WriteAllTextAsync(file, new string('a', 101));

        var exception = await Assert.ThrowsAsync<JobInputRejectedException>(() =>
            LimitedSizeFileReader.ReadLimitedSizeTextFile(file, 100, CancellationToken.None));

        Assert.Contains("too large", exception.Message);
    }

    [Fact]
    public async Task LimitedRead_SymbolicLinkIsRejected()
    {
        using var temporary = new TemporaryFolder();
        var file = temporary.Join("config.yml");
        File.CreateSymbolicLink(file, "/dev/zero");

        await Assert.ThrowsAsync<JobInputRejectedException>(() =>
            LimitedSizeFileReader.ReadLimitedSizeTextFile(file, 100, CancellationToken.None));
    }

    [Fact]
    public async Task LimitedRead_MissingFileThrowsNormalError()
    {
        using var temporary = new TemporaryFolder();

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            LimitedSizeFileReader.ReadLimitedSizeTextFile(temporary.Join("missing.yml"), 100, CancellationToken.None));
    }
}

/// <summary>
///   Submodule URL checks with real Git repositories. Allowed GitHub URLs are redirected to local repositories with
///   Git configuration from the environment so that no network access is needed.
/// </summary>
[SupportedOSPlatform("linux")]
[Collection(nameof(GitEnvironmentCollection))]
public sealed class SubmoduleUrlCheckTests : IDisposable
{
    private readonly TemporaryFolder temporary = new();

    private readonly string repo;
    private readonly string library;

    public SubmoduleUrlCheckTests()
    {
        // Git run by the code under test reads these from the environment
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "2");
        Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", "protocol.file.allow");
        Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", "always");
        Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_1", $"url.{temporary.Path}/.insteadOf");
        Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_1", "https://github.com/test/");

        CreateRepo("nested");
        library = CreateRepo("library");
        repo = CreateRepo("main");
    }

    [Fact]
    public async Task AllowedSubmodules_AreUpdatedRecursively()
    {
        AddSubmodule(library, "https://github.com/test/nested", "nested");
        AddSubmodule(repo, "https://github.com/test/library", "sub");
        var clone = CloneMain();

        var error = await JobInputChecks.UpdateSubmodulesWithUrlChecks(clone, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal("nested", File.ReadAllText(Path.Join(clone, "sub", "nested", "file.txt")));
    }

    [Fact]
    public async Task DisallowedSubmodule_IsNotFetched()
    {
        AddSubmodule(repo, "https://github.com/test/library", "sub");
        Git(repo, "config", "--file", ".gitmodules", "submodule.sub.url", library);
        Git(repo, "commit", "-q", "-am", "local url");
        var clone = CloneMain();

        var error = await JobInputChecks.UpdateSubmodulesWithUrlChecks(clone, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("submodule.sub.url", error);
        Assert.Contains(library, error);
        Assert.False(File.Exists(Path.Join(clone, "sub", "file.txt")));
    }

    [Fact]
    public async Task DisallowedNestedSubmodule_IsNotFetched()
    {
        AddSubmodule(library, "https://github.com/test/nested", "nested");
        Git(library, "config", "--file", ".gitmodules", "submodule.nested.url", "https://example.com/nested");
        Git(library, "commit", "-q", "-am", "bad url");
        AddSubmodule(repo, "https://github.com/test/library", "sub");
        var clone = CloneMain();

        var error = await JobInputChecks.UpdateSubmodulesWithUrlChecks(clone, CancellationToken.None);

        Assert.NotNull(error);
        Assert.Contains("sub/.gitmodules", error);
        Assert.Contains("https://example.com/nested", error);
        Assert.True(File.Exists(Path.Join(clone, "sub", "file.txt")));
        Assert.False(File.Exists(Path.Join(clone, "sub", "nested", "file.txt")));
    }

    [Fact]
    public async Task NoSubmodules_Succeeds()
    {
        var error = await JobInputChecks.UpdateSubmodulesWithUrlChecks(repo, CancellationToken.None);

        Assert.Null(error);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_1", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_1", null);
        temporary.Dispose();
    }

    private static void Git(string folder, params string[] arguments)
    {
        TestProcessRunner.Run("git", folder, arguments);
    }

    private string CreateRepo(string name)
    {
        var folder = temporary.Join(name);
        Directory.CreateDirectory(folder);
        Git(folder, "init", "-q");
        File.WriteAllText(Path.Join(folder, "file.txt"), name);
        Git(folder, "add", "file.txt");
        Git(folder, "commit", "-q", "-m", name);
        return folder;
    }

    private void AddSubmodule(string folder, string url, string path)
    {
        Git(folder, "submodule", "add", "-q", url, path);
        Git(folder, "commit", "-q", "-m", $"add {path}");
    }

    private string CloneMain()
    {
        var clone = temporary.Join("clone");
        Git(temporary.Path, "clone", "-q", repo, clone);
        return clone;
    }
}

/// <summary>
///   Tests that change the Git environment variables of the test process must not run in parallel
/// </summary>
[CollectionDefinition(nameof(GitEnvironmentCollection), DisableParallelization = true)]
public class GitEnvironmentCollection;
