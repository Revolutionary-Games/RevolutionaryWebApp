namespace RevolutionaryWebApp.Server.Services;

using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Models;

/// <summary>
///   Limits how many realtime notification (SignalR) connections a single user or anonymous IP address can have open
///   at once
/// </summary>
public interface IHubConnectionLimiter
{
    public const string LimitReachedMessage = "Too many open connections. Close some tabs and try again.";

    /// <summary>
    ///   Tries to reserve a connection slot
    /// </summary>
    /// <param name="connectionId">Unique ID of the connection</param>
    /// <param name="user">
    ///   The logged-in user. When set, the limit is per user, otherwise it is per IP address.
    /// </param>
    /// <param name="address">The remote address of the connection</param>
    /// <returns>True when the connection is allowed, false when the limit is reached</returns>
    public Task<bool> TryAcquire(string connectionId, User? user, IPAddress? address);

    /// <summary>
    ///   Releases a slot reserved by <see cref="TryAcquire"/>. Does nothing if the connection has no slot.
    /// </summary>
    public Task Release(string connectionId);

    /// <summary>
    ///   Extends the lifetime of the slots held by connections on this server. Slots held by a server that stops
    ///   without releasing them expire on their own after a while.
    /// </summary>
    public Task RefreshLeases(CancellationToken cancellationToken);
}
