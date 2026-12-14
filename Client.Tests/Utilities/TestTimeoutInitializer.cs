namespace RevolutionaryWebApp.Client.Tests.Utilities;

using System;
using System.Runtime.CompilerServices;
using Bunit;

/// <summary>
///   Configures global bUnit settings before any test runs
/// </summary>
public static class TestTimeoutInitializer
{
    /// <summary>
    ///   bUnit's default wait timeout is 1 second, which is too short on loaded CI machines where other test
    ///   projects run in parallel (and the first render also pays for JIT), causing spurious failures.
    /// </summary>
    [ModuleInitializer]
    public static void Initialize()
    {
        BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(15);
    }
}
