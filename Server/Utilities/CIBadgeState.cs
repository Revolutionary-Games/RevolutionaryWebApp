namespace RevolutionaryWebApp.Server.Utilities;

/// <summary>
///   The states a CI status badge can show
/// </summary>
public enum CIBadgeState
{
    Running,
    Succeeded,
    Failed,

    /// <summary>
    ///   Used when there is no build to show the status of
    /// </summary>
    Unknown,
}
