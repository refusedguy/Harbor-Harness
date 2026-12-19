using Harbor.App.Cli.Commands;
using Harbor.Ipc;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     CLI IPC shutdown mirrors startup: StopIpcAsync stops every registered
///     IHarborServer, not just the last one.
/// </summary>
[NotInParallel("process-env")]
public class CliInfrastructureIpcTests
{
    [Test]
    public async Task StopIpc_StopsAllRegisteredServers()
    {
        var first = new FakeServer("pipe://local");
        var second = new FakeServer("tcp://127.0.0.1:48710");
        var services = new ServiceCollection();
        services.AddSingleton<IHarborServer>(first);
        services.AddSingleton<IHarborServer>(second);
        await using ServiceProvider provider = services.BuildServiceProvider();

        using var env = new EnvScope("HARBOR_MODE");
        env.Set("HARBOR_MODE", "ipc-server");

        await CliInfrastructure.StopIpcAsync(provider, NullLogger.Instance);

        await Assert.That(first.StopCount).IsEqualTo(1);
        await Assert.That(second.StopCount).IsEqualTo(1);
    }

    private sealed class FakeServer(string endpoint) : IHarborServer
    {
        public int StopCount { get; private set; }
        public bool IsRunning { get; private set; }
        public string Endpoint => endpoint;

        public Task StartAsync(CancellationToken ct = default)
        {
            IsRunning = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            StopCount++;
            IsRunning = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
