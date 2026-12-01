namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public class MailboxDeliveryWorker(IServiceScopeFactory scopes, ILogger<MailboxDeliveryWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCheck = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outbox = scope.ServiceProvider.GetRequiredService<MailboxOutbox>();
                if (DateTime.UtcNow >= nextCheck)
                {
                    await outbox.CheckForFailures(stoppingToken);
                    nextCheck = DateTime.UtcNow.AddMinutes(1);
                }

                if (await outbox.ProcessNext(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogError("Mailbox delivery worker failed: {ErrorType}", e.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
