namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   What kind of client made a CDN request (based on the user agent and behaviour)
/// </summary>
public enum CdnClientType
{
    /// <summary>
    ///   Not a recognized browser, but also doesn't identify as a bot (for example scripts and custom tools)
    /// </summary>
    Unknown = 0,

    Browser = 1,

    /// <summary>
    ///   The user agent says this is a bot or a crawler
    /// </summary>
    DeclaredBot = 2,

    /// <summary>
    ///   Claims to be a browser but behaviour indicates it is likely a bot
    /// </summary>
    SuspectedBot = 3,
}
