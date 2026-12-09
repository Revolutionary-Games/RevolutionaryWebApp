namespace RevolutionaryWebApp.Shared.Models;

using System;
using System.Collections.Generic;

/// <summary>
///   Overview of CDN statistics over a date range, including the previous period of equal length for comparison
/// </summary>
public class WebsiteStatsSummaryDTO
{
    public long PullZoneId { get; set; }

    public DateOnly From { get; set; }

    /// <summary>
    ///   Last included day
    /// </summary>
    public DateOnly To { get; set; }

    public WebsiteStatsCountersDTO Current { get; set; } = new();

    public WebsiteStatsCountersDTO Previous { get; set; } = new();

    /// <summary>
    ///   Data points of the selected range. Daily points, or hourly when only a single day is selected.
    /// </summary>
    public List<WebsiteStatsPointDTO> Series { get; set; } = new();

    /// <summary>
    ///   Data points of the previous period, in the same order as <see cref="Series"/>
    /// </summary>
    public List<WebsiteStatsPointDTO> PreviousSeries { get; set; } = new();

    public bool Hourly { get; set; }

    /// <summary>
    ///   True when the range includes today, for which data is calculated live (and is less accurate)
    /// </summary>
    public bool IncludesLiveData { get; set; }

    /// <summary>
    ///   Number of days in the range that have aggregated data
    /// </summary>
    public int DaysWithData { get; set; }
}

public class WebsiteStatsPointDTO
{
    public DateTime Time { get; set; }

    public long PageViews { get; set; }

    public long Visitors { get; set; }

    public long Requests { get; set; }

    public long BytesSent { get; set; }

    public long BotRequests { get; set; }
}
