namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Models;

/// <summary>
///   Daily contribution budget handling (see <see cref="UserContributionCount"/>). Used both by
///   <see cref="Filters.CountContributionAttribute"/> and directly by services that need to charge the budget from
///   code paths where the action filter doesn't fit (for example HTML form posts that respond with a redirect).
/// </summary>
public static class UserContributionBudget
{
    public const string LimitReachedMessage = "Daily contribution limit reached. Please try again tomorrow.";

    /// <summary>
    ///   Makes sure the user has a contribution count row and checks if the user has budget left
    /// </summary>
    /// <param name="database">
    ///   Database to use. This should not have unsaved changes as this doesn't use change tracking.
    /// </param>
    /// <param name="user">User to check</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>True if the user can still contribute today</returns>
    public static async Task<bool> CanContribute(ApplicationDbContext database, User user,
        CancellationToken cancellationToken)
    {
        // Concurrent first requests may both need to create the row.
        var initialLimit = UserContributionCount.GetInitialLimit(user.AccessCachedGroupsOrThrow());

        // We need a shorter name to fit the SQL in the source code.
        var db = database.Database;
        await db.ExecuteSqlAsync($"""
                                  INSERT INTO user_contribution_counts
                                      (user_id, contribution_limit, current_contribution, 
                                       contribution_exceeded, first_contributed_at)
                                  VALUES ({user.Id}, {initialLimit}, 0, FALSE, {DateTime.UtcNow})
                                  ON CONFLICT (user_id) DO NOTHING
                                  """, cancellationToken);

        var count = await database.UserContributionCounts.Where(count => count.UserId == user.Id).AsNoTracking()
            .SingleAsync(cancellationToken);

        // This is an approximate budget: requests admitted concurrently can finish after the limit is reached.
        // Do not hold a transaction or row lock while the action executes.
        return count.CurrentContribution < count.ContributionLimit;
    }

    /// <summary>
    ///   Consumes budget for a successful contribution. <see cref="CanContribute"/> must have been called before
    ///   for the user (to create the count row). This must be called outside any open transaction on the database,
    ///   and the database shouldn't have unrelated unsaved changes, as those would get saved as well.
    /// </summary>
    /// <remarks>
    ///   <para>
    ///     This intentionally doesn't take a cancellation token: once the user's action has succeeded, quota
    ///     needs to be consumed even if the request is cancelled so that careful timing can't be used to avoid it.
    ///   </para>
    /// </remarks>
    public static async Task Charge(ApplicationDbContext database, User user, int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);

        var counts = database.UserContributionCounts.Where(count => count.UserId == user.Id);

        // Keep the increment, first limit-crossing flag, and log entry atomic with respect to resets.
        await using var transaction = await database.Database.BeginTransactionAsync();
        await counts.ExecuteUpdateAsync(update => update.SetProperty(
            contribution => contribution.CurrentContribution,
            contribution => contribution.CurrentContribution + amount));

        var reachedLimit = await counts.Where(contribution => !contribution.ContributionExceeded &&
                contribution.CurrentContribution >= contribution.ContributionLimit)
            .ExecuteUpdateAsync(update =>
                update.SetProperty(contribution => contribution.ContributionExceeded, true));

        if (reachedLimit > 0)
        {
            var limit = await counts.Select(contribution => contribution.ContributionLimit).SingleAsync();

            database.LogEntries.Add(new LogEntry($"User {user.Id} reached their daily contribution limit of {limit}")
            {
                TargetUserId = user.Id,
            });

            await database.SaveChangesAsync();
        }

        await transaction.CommitAsync();
    }
}
