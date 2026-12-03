namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DnsClient;
using MailKit;
using MailKit.Security;
using Microsoft.Extensions.Logging;

/// <summary>
///   Connects mail clients preferring IPv4. The server hosts have had unreliable IPv6 connectivity, where IPv6
///   connections hang until a timeout instead of failing quickly, so IPv6 is used only when no IPv4 address works.
///   The system DNS resolver has also been unreliable, so a public DNS server is used as a fallback.
/// </summary>
public static class MailHostConnector
{
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SystemResolveTimeout = TimeSpan.FromSeconds(10);

    private static readonly LookupClient FallbackDns = new(
        new LookupClientOptions(new NameServer(IPAddress.Parse("1.1.1.1")), new NameServer(IPAddress.Parse("1.0.0.1")))
        {
            Timeout = TimeSpan.FromSeconds(5),
            Retries = 1,
            UseCache = true,
        });

    public static async Task ConnectAsync(IMailService client, string host, int port, SecureSocketOptions options,
        ILogger? logger, CancellationToken cancellationToken)
    {
        var socket = await ConnectSocket(host, port, logger, cancellationToken);

        try
        {
            // MailKit takes ownership of the socket once connected
            await client.ConnectAsync(socket, host, port, options, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static async Task<Socket> ConnectSocket(string host, int port, ILogger? logger,
        CancellationToken cancellationToken)
    {
        var addresses = await ResolveHost(host, logger, cancellationToken);
        return await ConnectSocket(addresses, host, port, cancellationToken);
    }

    public static Task<IPAddress[]> ResolveHost(string host, ILogger? logger, CancellationToken cancellationToken)
    {
        return ResolveHost(host, token => Dns.GetHostAddressesAsync(host, token), ResolveWithFallbackDns,
            SystemResolveTimeout, logger, cancellationToken);
    }

    /// <summary>
    ///   Resolves a host with the system resolver, and if that fails, does not respond in time, or returns no usable
    ///   addresses, with the fallback resolver
    /// </summary>
    public static async Task<IPAddress[]> ResolveHost(string host,
        Func<CancellationToken, Task<IPAddress[]>> systemResolver,
        Func<string, CancellationToken, Task<IPAddress[]>> fallbackResolver, TimeSpan systemTimeout, ILogger? logger,
        CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
            return [literal];

        Exception? systemError;

        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(systemTimeout);

            try
            {
                // WaitAsync ensures the timeout applies even if the resolver does not observe cancellation
                var addresses = await systemResolver(timeout.Token).WaitAsync(systemTimeout, cancellationToken);
                if (addresses.Any(IsUsable))
                    return addresses;

                systemError = new SocketException((int)SocketError.NoData);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested &&
                                      e is SocketException or TimeoutException or OperationCanceledException)
            {
                systemError = e;
            }
        }

        logger?.LogWarning(systemError, "System DNS lookup for mail host {Host} failed, trying fallback DNS", host);

        try
        {
            var addresses = await fallbackResolver(host, cancellationToken);
            if (addresses.Any(IsUsable))
            {
                logger?.LogInformation("Fallback DNS resolved mail host {Host} to {Addresses}", host,
                    string.Join(", ", addresses.AsEnumerable()));
                return addresses;
            }

            logger?.LogWarning("Fallback DNS found no addresses for mail host {Host}", host);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(e, "Fallback DNS lookup for mail host {Host} failed", host);
        }

        throw new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>
    ///   Connects to the first reachable address, trying all IPv4 addresses before any IPv6 ones
    /// </summary>
    public static async Task<Socket> ConnectSocket(IPAddress[] addresses, string host, int port,
        CancellationToken cancellationToken)
    {
        // Stable sort that keeps the resolver's order within each address family
        var ordered = addresses.Where(IsUsable)
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToList();

        if (ordered.Count < 1)
            throw new SocketException((int)SocketError.HostNotFound);

        Exception? lastError = null;

        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

            using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeout.CancelAfter(AttemptTimeout);

            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), attemptTimeout.Token);
                return socket;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
                lastError = new TimeoutException($"Connecting to {host} ({address}) port {port} timed out after " +
                    $"{AttemptTimeout.TotalSeconds:0} seconds");
            }
            catch (SocketException e)
            {
                socket.Dispose();
                lastError = e;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastError!;
    }

    private static bool IsUsable(IPAddress address)
    {
        return address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6;
    }

    private static async Task<IPAddress[]> ResolveWithFallbackDns(string host, CancellationToken cancellationToken)
    {
        var result = new List<IPAddress>();

        // Query both families as either one can be missing. Errors are only fatal if nothing was found.
        Exception? error = null;
        foreach (var type in new[] { QueryType.A, QueryType.AAAA })
        {
            try
            {
                var response = await FallbackDns.QueryAsync(host, type, cancellationToken: cancellationToken);
                result.AddRange(response.Answers.ARecords().Select(record => record.Address));
                result.AddRange(response.Answers.AaaaRecords().Select(record => record.Address));
            }
            catch (DnsResponseException e)
            {
                error = e;
            }
        }

        if (result.Count < 1 && error != null)
            throw error;

        return result.ToArray();
    }
}
