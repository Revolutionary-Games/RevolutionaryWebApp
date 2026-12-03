namespace CIExecutor.Tests.Utilities;

using System;
using System.IO;

/// <summary>
///   A temporary folder that is deleted (without following links) when disposed
/// </summary>
public sealed class TemporaryFolder : IDisposable
{
    public TemporaryFolder()
    {
        Path = System.IO.Path.Join(System.IO.Path.GetTempPath(), $"ciexecutor-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Join(params string[] parts)
    {
        return System.IO.Path.Join([Path, .. parts]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
