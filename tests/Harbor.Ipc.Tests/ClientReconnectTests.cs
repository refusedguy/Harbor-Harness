using Harbor.Ipc.Client;
using Harbor.Ipc.Server;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>
///     <see cref="IpcHarborClient" /> reconnect after a daemon restart: a dropped
///     transport leaves the client not connected, and the next
///     <see cref="IpcHarborClient.ConnectAsync" /> dials again instead of
///     returning early on stale state.
/// </summary>
[NotInParallel("ipc")]
public class ClientReconnectTests
{
    [Test]
    [Timeout(30_000)]
    public async Task ConnectAsync_AfterServerRestart_ReconnectsAndServesRequests(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-client-restart");

        await using var first = new HarborIpcServer(sp, pipe, loggerFactory);
        await first.StartAsync(cancellationToken);
        await using var client = new IpcHarborClient(pipe, loggerFactory.CreateLogger<IpcHarborClient>());
        await client.ConnectAsync(cancellationToken);

        var created = await client.CreateSessionAsync("/tmp/test", "code", "ollama", "test-model", cancellationToken);
        await Assert.That(created.IsSuccess).IsTrue();

        await first.StopAsync(cancellationToken);
        await AsyncWaits.WaitForAsync(
            () => !client.IsConnected,
            "client notices the dropped connection",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(10));

        await using var second = new HarborIpcServer(sp, pipe, loggerFactory);
        await second.StartAsync(cancellationToken);
        try
        {
            await client.ConnectAsync(cancellationToken);
            await Assert.That(client.IsConnected).IsTrue();

            var listed = await client.ListSessionsAsync(cancellationToken);
            await Assert.That(listed.IsSuccess).IsTrue();
        }
        finally
        {
            await second.StopAsync(cancellationToken);
        }
    }
}
