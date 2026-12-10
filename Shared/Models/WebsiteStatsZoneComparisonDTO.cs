namespace RevolutionaryWebApp.Shared.Models;

/// <summary>
///   Statistics of a single zone for comparing different sites with each other
/// </summary>
public class WebsiteStatsZoneComparisonDTO
{
    public long PullZoneId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public WebsiteStatsCountersDTO Current { get; set; } = new();

    /// <summary>
    ///   Statistics of the previous period of the same length (or the same day on the previous week when a single
    ///   day is selected)
    /// </summary>
    public WebsiteStatsCountersDTO Previous { get; set; } = new();

    public bool IncludesLiveData { get; set; }
}
