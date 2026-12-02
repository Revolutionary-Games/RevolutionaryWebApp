namespace RevolutionaryWebApp.Server.Models;

using System.Threading;
using System.Threading.Tasks;

/// <summary>
///   A PostgreSQL advisory lock for serializing operations on one user across application instances.
/// </summary>
public static class UserAdvisoryLock
{
    public static Task<DatabaseAdvisoryLock> AcquireAsync(ApplicationDbContext database, long userId,
        CancellationToken cancellationToken = default)
    {
        return DatabaseAdvisoryLock.AcquireAsync(database, "RevolutionaryWebApp:User:", userId, cancellationToken);
    }
}
