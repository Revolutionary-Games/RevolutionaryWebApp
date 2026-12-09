namespace RevolutionaryWebApp.Shared.Models;

public class WebsiteStatsTopEntryDTO
{
    public string Key { get; set; } = string.Empty;

    public long Count { get; set; }

    /// <summary>
    ///   Unique visitors (summed over days when covering multiple days)
    /// </summary>
    public long Visitors { get; set; }
}
