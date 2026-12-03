namespace RevolutionaryWebApp.Server.Common.Utilities;

using System;

/// <summary>
///   Thrown when repository content of a job is not acceptable. The message is safe to show in the public job output.
/// </summary>
public class JobInputRejectedException : Exception
{
    public JobInputRejectedException(string message) : base(message)
    {
    }
}
