namespace RevolutionaryWebApp.Shared.Models;

using System;

public class WebsiteMonthlyStatsDTO
{
    public DateOnly Month { get; set; }

    public int Days { get; set; }

    public WebsiteStatsCountersDTO Counters { get; set; } = new();
}
