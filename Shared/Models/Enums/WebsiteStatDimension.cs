namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Dimensions that per-day top lists of CDN statistics are stored for
/// </summary>
public enum WebsiteStatDimension
{
    /// <summary>
    ///   Page views per path (or download counts per file in download zones)
    /// </summary>
    Page = 0,

    /// <summary>
    ///   First page viewed in a session
    /// </summary>
    EntryPage = 1,

    /// <summary>
    ///   Last page viewed in a session
    /// </summary>
    ExitPage = 2,

    /// <summary>
    ///   Host of the referrer of the session entry page
    /// </summary>
    ReferrerHost = 3,

    /// <summary>
    ///   Full referrer (without query string) of the session entry page
    /// </summary>
    ReferrerUrl = 4,

    Country = 5,
    Browser = 6,
    OperatingSystem = 7,
    DeviceType = 8,

    /// <summary>
    ///   Paths that resulted in a 404 response
    /// </summary>
    NotFoundPath = 9,

    /// <summary>
    ///   Referrer of a 404 response, i.e. where a broken link is
    /// </summary>
    NotFoundReferrer = 10,

    /// <summary>
    ///   User agents of feed readers
    /// </summary>
    FeedClient = 11,

    /// <summary>
    ///   Network operator (ASN organization name) of visitors
    /// </summary>
    Network = 12,

    /// <summary>
    ///   Names of declared bots or user agents of suspected bots
    /// </summary>
    Bot = 13,
}
