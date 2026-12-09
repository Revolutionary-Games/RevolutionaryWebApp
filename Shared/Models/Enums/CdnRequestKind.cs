namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Classification of a single CDN request
/// </summary>
public enum CdnRequestKind
{
    Other = 0,

    /// <summary>
    ///   A successful request for a (HTML) page
    /// </summary>
    Page = 1,

    /// <summary>
    ///   Static asset like an image, script or a font
    /// </summary>
    Asset = 2,

    /// <summary>
    ///   Request for an RSS / Atom feed
    /// </summary>
    Feed = 3,

    /// <summary>
    ///   File download from a download zone
    /// </summary>
    Download = 4,

    /// <summary>
    ///   Request that resulted in a 404
    /// </summary>
    NotFound = 5,
}
