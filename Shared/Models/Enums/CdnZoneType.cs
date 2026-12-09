namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Type of a monitored CDN pull zone, determines how the request logs are processed
/// </summary>
public enum CdnZoneType
{
    /// <summary>
    ///   Zone serving a website, collects visitor and page view statistics
    /// </summary>
    Website = 0,

    /// <summary>
    ///   Zone serving token protected file downloads, monitored for download link abuse
    /// </summary>
    Download = 1,
}
