namespace RevolutionaryWebApp.Shared.Models;

using System.Text.Json.Serialization;

/// <summary>
///   Additive counters of CDN statistics over some time period
/// </summary>
public class WebsiteStatsCountersDTO
{
    public long Requests { get; set; }
    public long BytesSent { get; set; }
    public long CachedRequests { get; set; }
    public long SuccessResponses { get; set; }
    public long RedirectResponses { get; set; }
    public long ClientErrorResponses { get; set; }
    public long ServerErrorResponses { get; set; }
    public long PageViews { get; set; }

    /// <summary>
    ///   Unique visitors. When covering multiple days, this is the sum of daily unique visitors.
    /// </summary>
    public long Visitors { get; set; }

    public long Sessions { get; set; }
    public long BouncedSessions { get; set; }
    public long TotalSessionSeconds { get; set; }
    public long BotRequests { get; set; }
    public long BotPageViews { get; set; }
    public long BotVisitors { get; set; }
    public long FeedRequests { get; set; }
    public long FeedReaders { get; set; }
    public long NotFoundRequests { get; set; }
    public long Downloads { get; set; }

    [JsonIgnore]
    public double BounceRate => Sessions > 0 ? (double)BouncedSessions / Sessions : 0;

    [JsonIgnore]
    public double CacheHitRate => Requests > 0 ? (double)CachedRequests / Requests : 0;

    [JsonIgnore]
    public double BotShare => Requests > 0 ? (double)BotRequests / Requests : 0;

    /// <summary>
    ///   Average length of the sessions that didn't bounce
    /// </summary>
    [JsonIgnore]
    public double AverageSessionSeconds =>
        Sessions - BouncedSessions > 0 ? (double)TotalSessionSeconds / (Sessions - BouncedSessions) : 0;

    [JsonIgnore]
    public double PageViewsPerSession => Sessions > 0 ? (double)PageViews / Sessions : 0;

    public void Add(WebsiteStatsCountersDTO other)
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
