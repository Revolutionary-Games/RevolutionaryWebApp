namespace CIExecutor.Tests.Utilities;

using System.Diagnostics;
using Xunit;

/// <summary>
///   Runs tools like git and bash for tests
/// </summary>
public static class TestProcessRunner
{
    /// <summary>
    ///   Runs a process and fails the test if it fails
    /// </summary>
    /// <returns>The combined output of the process</returns>
    public static string Run(string executable, string workingDirectory, params string[] arguments)
    {
        var (exitCode, output) = RunAllowFailure(executable, workingDirectory, arguments);
        Assert.True(exitCode == 0, $"{executable} {string.Join(' ', arguments)} failed ({exitCode}): {output}");
        return output;
    }

    public static (int ExitCode, string Output) RunAllowFailure(string executable, string workingDirectory,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Isolate Git from the configuration of the machine running the tests
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_AUTHOR_NAME"] = "Test";
        startInfo.Environment["GIT_AUTHOR_EMAIL"] = "test@example.com";
        startInfo.Environment["GIT_COMMITTER_NAME"] = "Test";
        startInfo.Environment["GIT_COMMITTER_EMAIL"] = "test@example.com";

        using var process = Process.Start(startInfo)!;

        var errorTask = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return (process.ExitCode, output + errorTask.Result);
    }
}
