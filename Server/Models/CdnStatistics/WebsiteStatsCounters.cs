namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using Shared.Models;

/// <summary>
///   Counters shared by the daily and monthly CDN statistics. All of these are additive, so monthly values are
///   just sums of the daily values.
/// </summary>
public abstract class WebsiteStatsCounters
{
    public long PullZoneId { get; set; }

    public long Requests { get; set; }

    public long BytesSent { get; set; }

    /// <summary>
    ///   Requests served from the CDN cache
    /// </summary>
    public long CachedRequests { get; set; }

    /// <summary>
    ///   Responses with a 2xx status code
    /// </summary>
    public long SuccessResponses { get; set; }

    /// <summary>
    ///   Responses with a 3xx status code
    /// </summary>
    public long RedirectResponses { get; set; }

    /// <summary>
    ///   Responses with a 4xx status code
    /// </summary>
    public long ClientErrorResponses { get; set; }

    /// <summary>
    ///   Responses with a 5xx status code
    /// </summary>
    public long ServerErrorResponses { get; set; }

    /// <summary>
    ///   Page views by (likely) humans
    /// </summary>
    public long PageViews { get; set; }

    /// <summary>
    ///   Unique (human) visitors. For monthly statistics this is the sum of daily unique visitors as visitors
    ///   can't be linked between days.
    /// </summary>
    public long Visitors { get; set; }

    public long Sessions { get; set; }

    /// <summary>
    ///   Sessions with just a single page view
    /// </summary>
    public long BouncedSessions { get; set; }

    /// <summary>
    ///   Total length of all non-bounced sessions, used to calculate the average
    /// </summary>
    public long TotalSessionSeconds { get; set; }

    public long BotRequests { get; set; }
    public long BotPageViews { get; set; }
    public long BotVisitors { get; set; }

    public long FeedRequests { get; set; }

    /// <summary>
    ///   Unique clients that fetched a feed
    /// </summary>
    public long FeedReaders { get; set; }

    public long NotFoundRequests { get; set; }

    /// <summary>
    ///   Complete downloads (only relevant for download zones)
    /// </summary>
    public long Downloads { get; set; }

    public void CopyCountersTo(WebsiteStatsCountersDTO dto)
    {
        dto.Requests = Requests;
        dto.BytesSent = BytesSent;
        dto.CachedRequests = CachedRequests;
        dto.SuccessResponses = SuccessResponses;
        dto.RedirectResponses = RedirectResponses;
        dto.ClientErrorResponses = ClientErrorResponses;
        dto.ServerErrorResponses = ServerErrorResponses;
        dto.PageViews = PageViews;
        dto.Visitors = Visitors;
        dto.Sessions = Sessions;
        dto.BouncedSessions = BouncedSessions;
        dto.TotalSessionSeconds = TotalSessionSeconds;
        dto.BotRequests = BotRequests;
        dto.BotPageViews = BotPageViews;
        dto.BotVisitors = BotVisitors;
        dto.FeedRequests = FeedRequests;
        dto.FeedReaders = FeedReaders;
        dto.NotFoundRequests = NotFoundRequests;
        dto.Downloads = Downloads;
    }

    public void ResetCounters()
    {
        Requests = 0;
        BytesSent = 0;
        CachedRequests = 0;
        SuccessResponses = 0;
        RedirectResponses = 0;
        ClientErrorResponses = 0;
        ServerErrorResponses = 0;
        PageViews = 0;
        Visitors = 0;
        Sessions = 0;
        BouncedSessions = 0;
        TotalSessionSeconds = 0;
        BotRequests = 0;
        BotPageViews = 0;
        BotVisitors = 0;
        FeedRequests = 0;
        FeedReaders = 0;
        NotFoundRequests = 0;
        Downloads = 0;
    }

    public void AddCountersFrom(WebsiteStatsCounters other)
    {
        Requests += other.Requests;
        BytesSent += other.BytesSent;
        CachedRequests += other.CachedRequests;
        SuccessResponses += other.SuccessResponses;
        RedirectResponses += other.RedirectResponses;
        ClientErrorResponses += other.ClientErrorResponses;
        ServerErrorResponses += other.ServerErrorResponses;
        PageViews += other.PageViews;
        Visitors += other.Visitors;
        Sessions += other.Sessions;
        BouncedSessions += other.BouncedSessions;
        TotalSessionSeconds += other.TotalSessionSeconds;
        BotRequests += other.BotRequests;
        BotPageViews += other.BotPageViews;
        BotVisitors += other.BotVisitors;
        FeedRequests += other.FeedRequests;
        FeedReaders += other.FeedReaders;
        NotFoundRequests += other.NotFoundRequests;
        Downloads += other.Downloads;
    }
}
