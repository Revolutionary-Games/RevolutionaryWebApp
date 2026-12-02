namespace RevolutionaryWebApp.Server.Models;

using System.Threading;
using System.Threading.Tasks;

/// <summary>
///   A PostgreSQL advisory lock that makes folder changes and the folder list part of mailbox synchronization take
///   turns, across application instances
/// </summary>
public static class MailboxAdvisoryLock
{
    public static Task<DatabaseAdvisoryLock> AcquireAsync(ApplicationDbContext database, long mailboxId,
        CancellationToken cancellationToken = default)
    {
        return DatabaseAdvisoryLock.AcquireAsync(database, "RevolutionaryWebApp:Mailbox:", mailboxId,
            cancellationToken);
    }
}
