namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Models.CdnStatistics;
using MyCSharp.HttpUserAgentParser;
using Shared;
using Shared.Models.Enums;
using SharedBase.Utilities;

/// <summary>
///   Classifies and normalizes the data in raw CDN request logs
/// </summary>
public partial class CdnLogClassifier
{
    public const string DirectReferrer = "(direct)";
    public const string InternalReferrer = "(internal)";

    private static readonly string[] DefaultBotPatterns =
    [
        "bot", "crawl", "spider", "slurp", "scan", "monitor", "curl/", "wget/", "python", "go-http-client",
        "java/", "okhttp", "headless", "phantomjs", "httpclient", "libwww", "scrapy", "axios/", "node-fetch",
        "uptime", "check_http", "zgrab", "nmap", "masscan", "censys", "expanse", "palo alto",
    ];

    private static readonly string[] PageExtensions = [".html", ".htm", ".php", ".aspx"];

    private readonly CdnLogSettings settings;
    private readonly string[] botPatterns;
    private readonly HashSet<string> ownHosts;

    public CdnLogClassifier(CdnLogSettings settings)
    {
        this.settings = settings;

        botPatterns = DefaultBotPatterns
            .Concat(settings.BotUserAgentPatterns.Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim().ToLowerInvariant())).Distinct().ToArray();

        ownHosts = new HashSet<string>(settings.OwnHosts.Select(h => h.Trim().ToLowerInvariant()),
            StringComparer.Ordinal);
    }

    /// <summary>
    ///   Hashes a download token to the format used for storing it
    /// </summary>
    public static string HashToken(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexStringLower(hash, 0, AppInfo.CdnTokenHashLength / 2);
    }

    public static string HashUserAgent(string userAgent)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(userAgent)));
    }

    /// <summary>
    ///   Splits a logged path into the decoded path and the download token info
    /// </summary>
    /// <param name="rawPath">Path as logged by the CDN, may include a query string</param>
    /// <param name="tokenHash">Hash of the download token if there was one</param>
    /// <param name="tokenExpires">When the token expires if the expiry time was included</param>
    /// <returns>The decoded path</returns>
    public static string ParsePath(string? rawPath, out string? tokenHash, out DateTime? tokenExpires)
    {
        tokenHash = null;
        tokenExpires = null;

        if (string.IsNullOrEmpty(rawPath))
            return "/";

        var queryStart = rawPath.IndexOf('?');
        var path = queryStart >= 0 ? rawPath[..queryStart] : rawPath;

        if (queryStart >= 0)
        {
            var query = QueryHelpers.ParseQuery(rawPath[queryStart..]);

            if (query.TryGetValue("token", out var token) && !string.IsNullOrEmpty(token.ToString()))
                tokenHash = HashToken(token.ToString());

            if (query.TryGetValue("expires", out var expires) &&
                long.TryParse(expires.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var expiresTimestamp))
            {
                try
                {
                    tokenExpires = DateTimeOffset.FromUnixTimeSeconds(expiresTimestamp).UtcDateTime;
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Invalid timestamp
                }
            }
        }

        try
        {
            path = Uri.UnescapeDataString(path);
        }
        catch (Exception)
        {
            // Keep the raw path if it can't be decoded
        }

        if (path.Length < 1 || path[0] != '/')
            path = "/" + path;

        return path.Truncate(AppInfo.MaxCdnPathLength);
    }

    /// <summary>
    ///   Gets the anonymized prefix of an IP address (/24 for IPv4 and /64 for IPv6)
    /// </summary>
    /// <returns>The prefix or null if the address is missing or fully anonymized</returns>
    public static string? GetIpPrefix(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip.Trim(), out var address))
            return null;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.None))
            return null;

        var bytes = address.GetAddressBytes();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            bytes[3] = 0;
        }
        else
        {
            for (int i = 8; i < bytes.Length; ++i)
                bytes[i] = 0;
        }

        return new IPAddress(bytes).ToString();
    }

    public static string? GetIpPrefix(IPAddress? address)
    {
        return address == null ? null : GetIpPrefix(address.ToString());
    }

    /// <summary>
    ///   Computes a hash that identifies a single visitor during a single day. If the IP address is not available
    ///   then the network, country and TLS fingerprint are used instead as a less accurate fallback.
    /// </summary>
    public static byte[] ComputeVisitorHash(byte[] salt, long pullZoneId, string? ipPrefix, int? asn,
        string? countryCode, string? ja4, string userAgent)
    {
        var addressPart = ipPrefix ?? $"n:{asn}|{countryCode}|{ja4}";

        var hash = HMACSHA256.HashData(salt,
            Encoding.UTF8.GetBytes($"{pullZoneId.ToString(CultureInfo.InvariantCulture)}|{addressPart}|{userAgent}"));
        return hash[..AppInfo.CdnVisitorHashLength];
    }

    /// <summary>
    ///   Finds TLS fingerprints that are used by clients claiming to be both Firefox and some other browser. As
    ///   Firefox has its own TLS implementation, this is not possible for real browsers. iOS is ignored as all
    ///   browsers there use the same system TLS implementation.
    /// </summary>
    /// <param name="fingerprintBrowsers">Fingerprint, browser name and operating system combinations</param>
    /// <returns>The fingerprints that are likely used by bots</returns>
    public static HashSet<string> FindMismatchedFingerprints(
        IEnumerable<(string Fingerprint, string? Browser, string? OperatingSystem)> fingerprintBrowsers)
    {
        var firefox = new HashSet<string>();
        var other = new HashSet<string>();

        foreach (var (fingerprint, browser, operatingSystem) in fingerprintBrowsers)
        {
            if (string.IsNullOrEmpty(browser) ||
                (operatingSystem != null && operatingSystem.Contains("iOS", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase))
            {
                firefox.Add(fingerprint);
            }
            else
            {
                other.Add(fingerprint);
            }
        }

        firefox.IntersectWith(other);
        return firefox;
    }

    public static string? GetReferrerHost(string? referrer)
    {
        if (string.IsNullOrEmpty(referrer) || !Uri.TryCreate(referrer, UriKind.Absolute, out var uri))
            return null;

        return uri.Host.ToLowerInvariant();
    }

    /// <summary>
    ///   Normalizes a referrer by removing the query string and fragment (for privacy)
    /// </summary>
    /// <returns>The normalized referrer or null if there wasn't one</returns>
    public static string? NormalizeReferrer(string? referrer)
    {
        if (string.IsNullOrWhiteSpace(referrer) || referrer == "-")
            return null;

        referrer = referrer.Trim();

        if (Uri.TryCreate(referrer, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            referrer = uri.GetLeftPart(UriPartial.Path);
        }
        else
        {
            // Android apps can send referrers like "android-app://..." just strip the query part
            var queryStart = referrer.IndexOfAny(['?', '#']);
            if (queryStart >= 0)
                referrer = referrer[..queryStart];
        }

        return referrer.Truncate(AppInfo.MaxCdnReferrerLength);
    }

    /// <summary>
    ///   Normalizes a page path for statistics (removes a trailing slash)
    /// </summary>
    public static string NormalizePagePath(string path)
    {
        if (path.Length > 1 && path.EndsWith('/'))
            return path.TrimEnd('/');

        return path;
    }

    /// <summary>
    ///   Checks if a (referrer) host is internal, i.e. one of the zone's own hosts or a globally configured own
    ///   host
    /// </summary>
    /// <param name="host">The host to check (lowercase)</param>
    /// <param name="zoneHosts">The hosts of the zone the request was made to</param>
    /// <returns>True if internal</returns>
    public bool IsOwnHost(string? host, IEnumerable<string>? zoneHosts = null)
    {
        if (string.IsNullOrEmpty(host))
            return false;

        if (ownHosts.Contains(host))
            return true;

        return zoneHosts != null && zoneHosts.Any(h => host.Equals(h.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public CdnRequestKind ClassifyRequest(CdnZoneType zoneType, string path, int statusCode)
    {
        if (statusCode == 404)
            return CdnRequestKind.NotFound;

        if (zoneType == CdnZoneType.Download)
            return CdnRequestKind.Download;

        foreach (var feedPath in settings.FeedPaths)
        {
            if (path.StartsWith(feedPath, StringComparison.OrdinalIgnoreCase))
                return CdnRequestKind.Feed;
        }

        foreach (var prefix in settings.AssetPathPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return CdnRequestKind.Asset;
        }

        foreach (var prefix in settings.NonPagePathPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return CdnRequestKind.Other;
        }

        var lastSegmentStart = path.LastIndexOf('/');
        var lastSegment = lastSegmentStart >= 0 ? path[(lastSegmentStart + 1)..] : path;

        if (FileExtensionRegex().IsMatch(lastSegment) &&
            !PageExtensions.Any(e => lastSegment.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            return CdnRequestKind.Asset;
        }

        if (statusCode is (>= 200 and < 300) or 304)
            return CdnRequestKind.Page;

        return CdnRequestKind.Other;
    }

    /// <summary>
    ///   Parses a user agent string to the info that is stored about it
    /// </summary>
    public CdnUserAgent ParseUserAgent(string userAgent)
    {
        var result = new CdnUserAgent
        {
            UserAgent = userAgent.Truncate(AppInfo.MaxCdnUserAgentLength),
            Hash = HashUserAgent(userAgent),
            ClientType = CdnClientType.Unknown,
        };

        if (string.IsNullOrWhiteSpace(userAgent) || userAgent == "-")
        {
            result.Name = "(empty)";
            return result;
        }

        HttpUserAgentInformation info;
        try
        {
            info = HttpUserAgentParser.Parse(userAgent);
        }
        catch (Exception)
        {
            result.Name = GetGenericClientName(userAgent);
            return result;
        }

        var lower = userAgent.ToLowerInvariant();
        bool declaredBot = info.Type == HttpUserAgentType.Robot || botPatterns.Any(lower.Contains);

        result.OperatingSystem = info.Platform?.Name.Truncate(100);

        if (declaredBot)
        {
            result.ClientType = CdnClientType.DeclaredBot;
            result.Name = (info.Type == HttpUserAgentType.Robot && !string.IsNullOrEmpty(info.Name) ?
                info.Name :
                GetBotName(userAgent)).Truncate(100);
            return result;
        }

        if (info.Type == HttpUserAgentType.Browser && !string.IsNullOrEmpty(info.Name))
        {
            result.ClientType = CdnClientType.Browser;
            result.Name = info.Name.Truncate(100);
            result.MajorVersion = ParseMajorVersion(info.Version);

            if (info.IsMobile())
            {
                result.DeviceType = CdnDeviceType.Mobile;
            }
            else if (info.Platform != null)
            {
                result.DeviceType = CdnDeviceType.Desktop;
            }

            return result;
        }

        result.Name = GetGenericClientName(userAgent);
        return result;
    }

    /// <summary>
    ///   Checks if a browser is so old that it is likely a bot pretending to be a browser
    /// </summary>
    public bool IsTooOldBrowser(string? name, int? majorVersion)
    {
        if (name == null || majorVersion == null)
            return false;

        return settings.MinimumBrowserVersions.TryGetValue(name, out var minimum) && majorVersion.Value < minimum;
    }

    private static int? ParseMajorVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
            return null;

        var end = version.IndexOf('.');
        var major = end >= 0 ? version[..end] : version;

        return int.TryParse(major, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ?
            parsed :
            null;
    }

    private static string GetBotName(string userAgent)
    {
        var match = BotNameRegex().Match(userAgent);
        if (match.Success)
            return match.Groups[1].Value;

        return GetGenericClientName(userAgent);
    }

    /// <summary>
    ///   Gets a name for a non-browser client, the first product token of the user agent
    /// </summary>
    private static string GetGenericClientName(string userAgent)
    {
        var name = userAgent.Trim();

        var slash = name.IndexOf('/');
        if (slash > 0)
            name = name[..slash];

        return name.Truncate(100);
    }

    [GeneratedRegex(@"\.[a-zA-Z0-9]{1,5}$")]
    private static partial Regex FileExtensionRegex();

    [GeneratedRegex(@"([\w\-\.]*(?:bot|crawler|spider)[\w\-\.]*)", RegexOptions.IgnoreCase)]
    private static partial Regex BotNameRegex();
}
