namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Server.Services.Mailboxes;
using Xunit;

public class MailHostConnectorTests
{
    private static readonly IPAddress[] HaveIPv6First = [IPAddress.IPv6Loopback, IPAddress.Loopback];
    private static readonly IPAddress[] SystemResult = [IPAddress.Parse("192.0.2.1")];
    private static readonly IPAddress[] FallbackResult = [IPAddress.Parse("198.51.100.1")];
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task ConnectSocket_PrefersIPv4WhenBothFamiliesListen()
    {
        if (!Socket.OSSupportsIPv6)
            return;

        using var ipv4 = new TcpListener(IPAddress.Loopback, 0);
        ipv4.Start();
        var port = ((IPEndPoint)ipv4.LocalEndpoint).Port;

        using var ipv6 = new TcpListener(IPAddress.IPv6Loopback, port);
        ipv6.Start();

        using var socket = await MailHostConnector.ConnectSocket(HaveIPv6First, "test", port, CancellationToken.None);

        Assert.Equal(AddressFamily.InterNetwork, socket.RemoteEndPoint!.AddressFamily);
    }

    [Fact]
    public async Task ConnectSocket_FallsBackToIPv6WhenIPv4Fails()
    {
        if (!Socket.OSSupportsIPv6)
            return;

        using var ipv6 = new TcpListener(IPAddress.IPv6Loopback, 0);
        ipv6.Start();
        var port = ((IPEndPoint)ipv6.LocalEndpoint).Port;

        using var socket = await MailHostConnector.ConnectSocket(HaveIPv6First, "test", port, CancellationToken.None);

        Assert.Equal(AddressFamily.InterNetworkV6, socket.RemoteEndPoint!.AddressFamily);
    }

    [Fact]
    public async Task ConnectSocket_ThrowsWhenNothingListens()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        await Assert.ThrowsAsync<SocketException>(() =>
            MailHostConnector.ConnectSocket("127.0.0.1", port, null, CancellationToken.None));
    }

    [Fact]
    public async Task ResolveHost_UsesSystemResolverWhenItWorks()
    {
        var fallbackUsed = false;

        var result = await MailHostConnector.ResolveHost("mail.example.com", _ => Task.FromResult(SystemResult),
            (_, _) =>
            {
                fallbackUsed = true;
                return Task.FromResult(FallbackResult);
            }, ShortTimeout, null, CancellationToken.None);

        Assert.Equal(SystemResult, result);
        Assert.False(fallbackUsed);
    }

    [Fact]
    public async Task ResolveHost_FallsBackWhenSystemResolverFails()
    {
        var result = await MailHostConnector.ResolveHost("mail.example.com",
            _ => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.TryAgain)),
            (_, _) => Task.FromResult(FallbackResult), ShortTimeout, null, CancellationToken.None);

        Assert.Equal(FallbackResult, result);
    }

    [Fact]
    public async Task ResolveHost_FallsBackWhenSystemResolverReturnsNothing()
    {
        var result = await MailHostConnector.ResolveHost("mail.example.com", _ => Task.FromResult<IPAddress[]>([]),
            (_, _) => Task.FromResult(FallbackResult), ShortTimeout, null, CancellationToken.None);

        Assert.Equal(FallbackResult, result);
    }

    [Fact]
    public async Task ResolveHost_FallsBackWhenSystemResolverHangs()
    {
        // A resolver that ignores cancellation must still be abandoned after the timeout
        var never = new TaskCompletionSource<IPAddress[]>();

        var result = await MailHostConnector.ResolveHost("mail.example.com", _ => never.Task,
            (_, _) => Task.FromResult(FallbackResult), ShortTimeout, null, CancellationToken.None);

        Assert.Equal(FallbackResult, result);
    }

    [Fact]
    public async Task ResolveHost_ThrowsHostNotFoundWhenBothResolversFail()
    {
        var error = await Assert.ThrowsAsync<SocketException>(() => MailHostConnector.ResolveHost("mail.example.com",
            _ => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.TryAgain)),
            (_, _) => Task.FromException<IPAddress[]>(new TimeoutException()), ShortTimeout, null,
            CancellationToken.None));

        Assert.Equal(SocketError.HostNotFound, error.SocketErrorCode);
    }

    [Fact]
    public async Task ResolveHost_SkipsLookupForAddressLiterals()
    {
        var result = await MailHostConnector.ResolveHost("192.0.2.5",
            _ => throw new InvalidOperationException("Should not resolve"),
            (_, _) => throw new InvalidOperationException("Should not resolve"), ShortTimeout, null,
            CancellationToken.None);

        Assert.Equal([IPAddress.Parse("192.0.2.5")], result);
    }
}
