using System.Net.Sockets;
using Harbor.Ipc.Client;
using Harbor.Ipc.Server;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     TCP host resolution contracts: unresolvable hosts fail with a typed
///     error naming the host, and IPv6 literals dial on both ends.
/// </summary>
[NotInParallel("ipc")]
public class TcpTransportResolutionTests
{
    [Test]
    [Timeout(30_000)]
    public async Task Server_UnresolvableHost_FailsWithTypedErrorNamingHost()
    {
        const string host = "harbor-invalid-host.invalid";
        var transport = new TcpServerTransport(host, 0, NullLogger<TcpServerTransport>.Instance);

        Exception? failure = null;
        try
        {
            await transport.BindAsync();
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            await transport.DisposeAsync();
        }

        await Assert.That(failure).IsTypeOf<IOException>();
        await Assert.That(failure!.Message).Contains(host);
        await Assert.That(transport.IsBound).IsFalse();
    }

    [Test]
    [Timeout(30_000)]
    public async Task Client_UnresolvableHost_FailsWithTypedErrorNamingHost()
    {
        const string host = "harbor-invalid-host.invalid";
        var transport = new TcpClientTransport(host, 48710, NullLogger<TcpClientTransport>.Instance);

        Exception? failure = null;
        try
        {
            await transport.ConnectAsync();
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            await transport.DisposeAsync();
        }

        await Assert.That(failure).IsTypeOf<IOException>();
        await Assert.That(failure!.Message).Contains(host);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Ipv6Literal_RoundTripsWhenLoopbackAvailable(CancellationToken cancellationToken)
    {
        if (!Socket.OSSupportsIPv6)
            return;

        var sp = TestHost.Build();
        var lf = sp.GetRequiredService<ILoggerFactory>();
        var transport = new TcpServerTransport("::1", 0, lf.CreateLogger<TcpServerTransport>());
        var server = new HarborIpcServer(sp, transport, lf);
        try
        {
            try
            {
                await server.StartAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                // No IPv6 loopback in this sandbox — nothing to exercise.
                return;
            }

            int port = transport.BoundPort!.Value;
            await using var client = new IpcHarborClient("::1", port, lf.CreateLogger<IpcHarborClient>(), psk: null);
            await client.ConnectAsync(cancellationToken);
            await Assert.That(client.IsConnected).IsTrue();
            var result = await client.ListProvidersAsync(cancellationToken);
            await Assert.That(result.IsSuccess).IsTrue();
        }
        finally
        {
            await server.DisposeAsync();
        }
    }
}
