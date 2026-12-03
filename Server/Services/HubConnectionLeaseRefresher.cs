namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

/// <summary>
///   Periodically extends the leases of the hub connections open on this server so that they keep counting towards
///   the connection limits
/// </summary>
public class HubConnectionLeaseRefresher : BackgroundService
{
    private static readonly TimeSpan RefreshInterval = HubConnectionLimiter.LeaseDuration / 3;

    private readonly IHubConnectionLimiter limiter;
    private readonly ILogger<HubConnectionLeaseRefresher> logger;

    public HubConnectionLeaseRefresher(IHubConnectionLimiter limiter, ILogger<HubConnectionLeaseRefresher> logger)
    {
        this.limiter = limiter;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RefreshInterval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await limiter.RefreshLeases(stoppingToken);
            }
            catch (Exception e) when (e is RedisException or TimeoutException)
            {
                logger.LogError(e, "Could not refresh hub connection leases");
            }
        }
    }
}
