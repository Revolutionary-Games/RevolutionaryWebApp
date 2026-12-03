namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;

/// <summary>
///   Deletes redeemable codes granting dangerous resources (like admin access) once they are older than
///   <see cref="RedeemableCode.DangerousCodeLifetime"/>, even if they were never redeemed
/// </summary>
public class DeleteExpiredDangerousRedeemableCodesJob : IJob
{
    private readonly ILogger<DeleteExpiredDangerousRedeemableCodesJob> logger;
    private readonly ApplicationDbContext database;

    public DeleteExpiredDangerousRedeemableCodesJob(ILogger<DeleteExpiredDangerousRedeemableCodesJob> logger,
        ApplicationDbContext database)
    {
        this.logger = logger;
        this.database = database;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow - RedeemableCode.DangerousCodeLifetime;

        var expired = await database.RedeemableCodes
            .Where(c => RedeemableCode.DangerousResources.Contains(c.GrantedResource) && c.CreatedAt < cutoff)
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
            return;

        database.RedeemableCodes.RemoveRange(expired);
        await database.LogEntries.AddAsync(
            new LogEntry($"Deleted {expired.Count} expired redeemable code(s) granting dangerous resources"),
            cancellationToken);
        await database.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Deleted {Count} expired dangerous redeemable codes", expired.Count);
    }
}
