namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Shared.Models.Enums;
using Shared.Models.Pages;

/// <summary>
///   Configuration for CDN log fetching and statistics, loaded from the "CDN:Logs" section
/// </summary>
public class CdnLogSettings
{
    public bool Enabled { get; set; }

    /// <summary>
    ///   The pull zones to fetch logs for. These are configured explicitly to avoid having to query the Bunny API
    ///   for the list of zones.
    /// </summary>
    public List<CdnZoneSettings> Zones { get; set; } = new();

    /// <summary>
    ///   How far behind the current time log fetching stays, to give the CDN time to make all logs available
    /// </summary>
    public int FetchLagMinutes { get; set; } = 3;

    /// <summary>
    ///   How much already fetched time is fetched again to catch any late arriving log entries
    /// </summary>
    public int FetchOverlapMinutes { get; set; } = 5;

    public int FetchPageSize { get; set; } = 5000;

    /// <summary>
    ///   How long raw request logs are kept for
    /// </summary>
    public int RawRetentionDays { get; set; } = 30;

    /// <summary>
    ///   Inactivity time after which a new session is started for a visitor
    /// </summary>
    public int SessionTimeoutMinutes { get; set; } = 30;

    /// <summary>
    ///   Extra hosts that are counted as internal navigation for all zones (for example an apex domain that
    ///   redirects to www). Each zone's own <see cref="CdnZoneSettings.Hosts"/> are always internal. Hosts of our
    ///   other sites (like the forums or the other zones) should not be put here so that they show up as referrers.
    /// </summary>
    public List<string> OwnHosts { get; set; } = new();

    /// <summary>
    ///   Path prefixes that are always static assets and not pages
    /// </summary>
    public List<string> AssetPathPrefixes { get; set; } = new();

    /// <summary>
    ///   Path prefixes of non-page requests that don't have a file extension, like API calls done from JavaScript
    ///   (for example wiki search suggestions). These are not counted as page views.
    /// </summary>
    public List<string> NonPagePathPrefixes { get; set; } = new();

    /// <summary>
    ///   Paths (prefixes) that are RSS / Atom feeds
    /// </summary>
    public List<string> FeedPaths { get; set; } = new();

    /// <summary>
    ///   Extra (case-insensitive) substrings that mark a user agent as a bot in addition to the user agent
    ///   parser's built-in bot detection
    /// </summary>
    public List<string> BotUserAgentPatterns { get; set; } = new();

    /// <summary>
    ///   Browsers older than these major versions are considered to be likely bots
    /// </summary>
    public Dictionary<string, int> MinimumBrowserVersions { get; set; } = new();

    /// <summary>
    ///   If true, then TLS fingerprints that are used with user agents claiming to be both Firefox and some other
    ///   browser are considered to be bots. Firefox has its own TLS implementation so a real browser can't do that.
    /// </summary>
    public bool DetectFingerprintMismatch { get; set; } = true;

    /// <summary>
    ///   Visitors with at least this many page views without loading any assets are considered to be bots
    /// </summary>
    public int CrawlerPageViewsWithoutAssets { get; set; } = 5;

    /// <summary>
    ///   How many entries per top list are saved per day / month
    /// </summary>
    public int TopEntriesPerDimension { get; set; } = 100;

    public DownloadAbuseSettings DownloadAbuse { get; set; } = new();

    public static CdnLogSettings Load(IConfiguration configuration)
    {
        var settings = configuration.GetSection("CDN:Logs").Get<CdnLogSettings>() ?? new CdnLogSettings();

        // Remove invalid entries
        settings.Zones = settings.Zones.Where(z => z.Id > 0).ToList();

        return settings;
    }

    public CdnZoneSettings? GetZone(long pullZoneId)
    {
        return Zones.FirstOrDefault(z => z.Id == pullZoneId);
    }
}

public class CdnZoneSettings
{
    /// <summary>
    ///   Bunny pull zone ID
    /// </summary>
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public CdnZoneType Type { get; set; }

    /// <summary>
    ///   Hosts served by this zone, the first one is the primary one. Referrers from these are counted as internal
    ///   navigation. The primary host is also used to tell apart paths of different zones in combined statistics.
    /// </summary>
    public List<string> Hosts { get; set; } = new();

    /// <summary>
    ///   How page view paths are matched to CMS pages. For example the main site has pages and posts directly
    ///   under "/" and the wiki has wiki pages under "/wiki/".
    /// </summary>
    public List<CdnPageMapping> PageMappings { get; set; } = new();

    /// <summary>
    ///   Name used to identify this zone in combined statistics
    /// </summary>
    public string DisplayHost
    {
        get
        {
            if (Hosts.Count > 0)
                return Hosts[0];

            return string.IsNullOrWhiteSpace(Name) ? Id.ToString(CultureInfo.InvariantCulture) : Name;
        }
    }
}

public class CdnPageMapping
{
    /// <summary>
    ///   Path under which the pages are, for example "/" or "/wiki/"
    /// </summary>
    public string BasePath { get; set; } = "/";

    /// <summary>
    ///   Types of CMS pages served under <see cref="BasePath"/>
    /// </summary>
    public List<PageType> PageTypes { get; set; } = new();
}

public class DownloadAbuseSettings
{
    /// <summary>
    ///   Alert when a token is used to download the file more than this many times
    /// </summary>
    public int MaxDownloads { get; set; } = 5;

    /// <summary>
    ///   Alert when a token is used from more than this many anonymized IP addresses. IPv4 and IPv6 addresses are
    ///   counted separately and the larger count is used so that dual-stack clients don't cause alerts.
    /// </summary>
    public int MaxAddresses { get; set; } = 3;

    /// <summary>
    ///   Alert when a token is used from more than this many networks (ASNs)
    /// </summary>
    public int MaxNetworks { get; set; } = 2;

    /// <summary>
    ///   Alert when a token has been attempted to be used more than this many times after it expired. Some
    ///   attempts are allowed as users may retry broken downloads.
    /// </summary>
    public int MaxExpiredUses { get; set; } = 5;

    /// <summary>
    ///   How far back request logs are checked each time
    /// </summary>
    public int LookbackHours { get; set; } = 26;

    /// <summary>
    ///   How long info about issued tokens is kept after the token expires
    /// </summary>
    public int IssuedTokenKeepHours { get; set; } = 48;
}
