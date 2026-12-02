namespace RevolutionaryWebApp.Server.Models;

using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

/// <summary>
///   A PostgreSQL advisory lock for serializing operations on one resource across application instances. The lock is
///   held by the connection of the database context until this is disposed.
/// </summary>
public sealed class DatabaseAdvisoryLock : IAsyncDisposable
{
    private const string LockKeyExpression = "hashtextextended(@scope || CAST(@id AS text), 0)";

    private readonly DbConnection? connection;
    private readonly string scope;
    private readonly long id;
    private readonly bool closeConnection;

    private DatabaseAdvisoryLock(DbConnection? connection, string scope, long id, bool closeConnection)
    {
        this.connection = connection;
        this.scope = scope;
        this.id = id;
        this.closeConnection = closeConnection;
    }

    /// <summary>
    ///   Waits until the lock is acquired
    /// </summary>
    /// <param name="database">The database to use, the lock is bound to its connection</param>
    /// <param name="scope">Prefix of the lock key, for example "RevolutionaryWebApp:User:"</param>
    /// <param name="id">ID of the locked resource</param>
    /// <param name="cancellationToken">Cancellation for waiting for the lock</param>
    /// <returns>The lock that needs to be disposed to release it</returns>
    public static async Task<DatabaseAdvisoryLock> AcquireAsync(ApplicationDbContext database, string scope, long id,
        CancellationToken cancellationToken = default)
    {
        if (database.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            if (database.Database.IsRelational())
                throw new InvalidOperationException("Advisory locks require the PostgreSQL provider");

            return new DatabaseAdvisoryLock(null, scope, id, false);
        }

        var connection = database.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;
        if (closeConnection)
            await connection.OpenAsync(cancellationToken);

        try
        {
            await ExecuteLockCommand(connection, scope, id, true, cancellationToken);
            return new DatabaseAdvisoryLock(connection, scope, id, closeConnection);
        }
        catch
        {
            if (closeConnection)
                await connection.CloseAsync();

            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection == null)
            return;

        try
        {
            await ExecuteLockCommand(connection, scope, id, false, CancellationToken.None);
        }
        finally
        {
            if (closeConnection)
                await connection.CloseAsync();
        }
    }

    private static async Task ExecuteLockCommand(DbConnection connection, string scope, long id, bool acquire,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 0;
        if (acquire)
        {
            command.CommandText = "SELECT pg_advisory_lock(" + LockKeyExpression + ")";
        }
        else
        {
            command.CommandText = "SELECT pg_advisory_unlock(" + LockKeyExpression + ")";
        }

        var scopeParameter = command.CreateParameter();
        scopeParameter.ParameterName = "scope";
        scopeParameter.DbType = DbType.String;
        scopeParameter.Value = scope;
        command.Parameters.Add(scopeParameter);

        var idParameter = command.CreateParameter();
        idParameter.ParameterName = "id";
        idParameter.DbType = DbType.Int64;
        idParameter.Value = id;
        command.Parameters.Add(idParameter);
        await command.ExecuteScalarAsync(cancellationToken);
    }
}
