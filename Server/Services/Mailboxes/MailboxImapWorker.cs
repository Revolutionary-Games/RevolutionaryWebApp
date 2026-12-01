namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Models;
using Npgsql;

public class MailboxImapWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    MailboxSynchronizer synchronizer, ILogger<MailboxImapWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(Random.Shared.Next(10, 21));
            try
            {
                if (await HasActiveMailboxes(stoppingToken))
                {
                    await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(
                        configuration.GetConnectionString("WebApiConnection"))
                    {
                        Pooling = false,
                        Multiplexing = false,
                        Timeout = 15,
                        CommandTimeout = 15,
                    }.ConnectionString);
                    await connection.OpenAsync(stoppingToken);

                    // This connection owns the lock for the entire round. Closing the session releases it.
                    await using var command = new NpgsqlCommand(
                        "SELECT pg_try_advisory_lock(hashtextextended('RevolutionaryWebApp:MailboxImapSync', 0))",
                        connection);
                    if (await command.ExecuteScalarAsync(stoppingToken) is true)
                    {
                        var connectionFailure = await RunRound(connection, stoppingToken);
                        delay = connectionFailure ?
                            TimeSpan.FromSeconds(Random.Shared.Next(5 * 60, 30 * 60 + 1)) :
                            TimeSpan.FromMinutes(1);
                    }
                }
                else
                {
                    delay = TimeSpan.FromSeconds(30);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogError("Mailbox synchronization round failed: {ErrorType}", e.GetType().Name);
                delay = TimeSpan.FromMinutes(1);
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    private static IQueryable<Mailbox> ActiveMailboxes(ApplicationDbContext database)
    {
        return database.Mailboxes.AsNoTracking()
            .Where(mailbox => mailbox.Address != null && !mailbox.Archived && !mailbox.Disabled);
    }

    private async Task<bool> HasActiveMailboxes(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await ActiveMailboxes(database).AnyAsync(cancellationToken);
    }

    private async Task<List<Mailbox>> LoadMailboxes(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await ActiveMailboxes(database).ToListAsync(cancellationToken);
    }

    private async Task<bool> RunRound(NpgsqlConnection connection, CancellationToken stoppingToken)
    {
        using var round = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        round.CancelAfter(TimeSpan.FromMinutes(60));

        var sessions = new Dictionary<long, MailboxSession>();
        var nextSettingsCheck = DateTime.MinValue;

        try
        {
            while (!round.IsCancellationRequested)
            {
                // Check the lock-owning connection even when all IMAP connections are idle.
                await using (var heartbeat = new NpgsqlCommand("SELECT 1", connection))
                {
                    await heartbeat.ExecuteScalarAsync(round.Token);
                }

                if (DateTime.UtcNow >= nextSettingsCheck)
                {
                    var mailboxes = await LoadMailboxes(round.Token);
                    if (mailboxes.Count == 0)
                        return false;

                    var active = mailboxes.ToDictionary(mailbox => mailbox.Id);
                    foreach (var (id, session) in sessions.ToArray())
                    {
                        if (active.TryGetValue(id, out var mailbox) && mailbox.SourceId == session.SourceId &&
                            mailbox.ProtectedPassword == session.Password)
                        {
                            continue;
                        }

                        await session.Stop();
                        sessions.Remove(id);
                    }

                    foreach (var mailbox in mailboxes.Where(mailbox => !sessions.ContainsKey(mailbox.Id)))
                    {
                        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(round.Token);
                        sessions.Add(mailbox.Id, new MailboxSession(mailbox.SourceId, mailbox.ProtectedPassword,
                            cancellation, synchronizer.Run(mailbox, cancellation.Token)));
                    }

                    nextSettingsCheck = DateTime.UtcNow.AddSeconds(20);
                }

                var pause = Task.Delay(TimeSpan.FromSeconds(10), round.Token);
                var finished = await Task.WhenAny(sessions.Values.Select(session => (Task)session.Completion)
                    .Append(pause));
                await finished;

                if (!round.IsCancellationRequested && sessions.Values.Any(session =>
                        session.Completion.IsCompletedSuccessfully && !session.Completion.Result))
                {
                    return true;
                }
            }
        }
        catch (OperationCanceledException) when (round.IsCancellationRequested)
        {
        }
        finally
        {
            await round.CancelAsync();
            await Task.WhenAll(sessions.Values.Select(session => session.Stop()));
        }

        return false;
    }

    private sealed record MailboxSession(Guid SourceId, string? Password, CancellationTokenSource Cancellation,
        Task<bool> Completion)
    {
        public async Task Stop()
        {
            try
            {
                await Cancellation.CancelAsync();
                await Completion;
            }
            catch (OperationCanceledException) when (Cancellation.IsCancellationRequested)
            {
            }
            finally
            {
                Cancellation.Dispose();
            }
        }
    }
}
