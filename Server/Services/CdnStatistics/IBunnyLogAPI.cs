namespace RevolutionaryWebApp.Server.Services.CdnStatistics;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

/// <summary>
///   Access to the Bunny CDN logging API (v2)
/// </summary>
public interface IBunnyLogAPI
{
    public bool Configured { get; }

    /// <summary>
    ///   Fetches all log entries for a pull zone in a time range
    /// </summary>
    /// <param name="pullZoneId">The zone to get logs for</param>
    /// <param name="from">Start time (inclusive)</param>
    /// <param name="to">End time (exclusive)</param>
    /// <param name="pageSize">How many entries to fetch per request</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>All log entries in the range</returns>
    public Task<List<BunnyLogEntry>> GetLogs(long pullZoneId, DateTime from, DateTime to, int pageSize,
        CancellationToken cancellationToken);
}

public class BunnyLogAPI : IBunnyLogAPI
{
    public const string HttpClientName = "bunnyLogs";

    private const int MaxPageSize = 10000;
    private const int MaxRateLimitRetries = 5;

    /// <summary>
    ///   Safety limit to not get stuck in a loop if the API keeps reporting more data
    /// </summary>
    private const int MaxPages = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ILogger<BunnyLogAPI> logger;
    private readonly IHttpClientFactory clientFactory;
    private readonly string? apiKey;

    public BunnyLogAPI(ILogger<BunnyLogAPI> logger, IConfiguration configuration, IHttpClientFactory clientFactory)
    {
        this.logger = logger;
        this.clientFactory = clientFactory;

        apiKey = configuration["CDN:BunnyCDN:LogAPIKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = configuration["CDN:BunnyCDN:APIKey"];

        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = null;
    }

    public bool Configured => apiKey != null;

    public async Task<List<BunnyLogEntry>> GetLogs(long pullZoneId, DateTime from, DateTime to, int pageSize,
        CancellationToken cancellationToken)
    {
        if (apiKey == null)
            throw new InvalidOperationException("Bunny API key is not configured");

        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var result = new List<BunnyLogEntry>();
        using var client = clientFactory.CreateClient(HttpClientName);

        int offset = 0;

        for (int page = 0; page < MaxPages; ++page)
        {
            var url = $"v2/pullzones/{pullZoneId}/logs" +
                QueryString.Create(new Dictionary<string, string?>
                {
                    { "from", from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) },
                    { "to", to.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) },
                    { "limit", pageSize.ToString(CultureInfo.InvariantCulture) },
                    { "offset", offset.ToString(CultureInfo.InvariantCulture) },
                    { "order", "asc" },
                });

            var response = await SendWithRetries(client, url, cancellationToken);

            if (response.Data != null)
                result.AddRange(response.Data);

            var returned = response.Pagination?.Returned ?? response.Data?.Count ?? 0;

            if (response.Pagination?.HasMore != true || returned < 1)
                return result;

            offset += returned;
        }

        logger.LogWarning("Bunny log fetch hit the maximum page count for zone {ZoneId}", pullZoneId);
        return result;
    }

    private async Task<BunnyLogResponse> SendWithRetries(HttpClient client, string url,
        CancellationToken cancellationToken)
    {
        int attempt = 0;

        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("AccessKey", apiKey);

            using var response = await client.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxRateLimitRetries)
            {
                ++attempt;
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt);
                logger.LogInformation("Bunny log API rate limited, waiting {Delay}", delay);
                await Task.Delay(delay, cancellationToken);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException(
                    $"Bunny log API request failed with status {(int)response.StatusCode}: " +
                    content[..Math.Min(content.Length, 500)], null, response.StatusCode);
            }

            return await response.Content.ReadFromJsonAsync<BunnyLogResponse>(JsonOptions, cancellationToken) ??
                throw new HttpRequestException("Bunny log API returned an empty response");
        }
    }
}
