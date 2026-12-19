using Microsoft.Extensions.Hosting;

namespace Harbor.App.Avalonia.Tests;

/// <summary>
///     HC-44: the host has one owner and one awaited stop-then-dispose sequence.
///     No Avalonia UI is booted — this is the headless lifetime-ordering pin.
/// </summary>
public class HostShutdownTests
{
    [Test]
    public async Task StopHostAsync_AwaitsStopThenDisposesExactlyOnce()
    {
        var host = new RecordingHost();

        await App.StopHostAsync(host, TimeSpan.FromSeconds(1));

        await Assert.That(string.Join(",", host.Events)).IsEqualTo("stop:start,stop:end,dispose")
            .Because("disposal must run after StopAsync completes, never concurrently with it");
        await Assert.That(host.StopCalls).IsEqualTo(1);
        await Assert.That(host.DisposeCalls).IsEqualTo(1);
    }

    [Test]
    public async Task StopHostAsync_StopFault_StillDisposesExactlyOnce()
    {
        var host = new RecordingHost { FailStop = true };

        await App.StopHostAsync(host, TimeSpan.FromSeconds(1));

        await Assert.That(host.StopCalls).IsEqualTo(1);
        await Assert.That(host.DisposeCalls).IsEqualTo(1);
        await Assert.That(host.Events[^1]).IsEqualTo("dispose");
    }

    [Test]
    public async Task StopHostAsync_NullHost_IsNoOp()
    {
        await App.StopHostAsync(null, TimeSpan.FromSeconds(1));
    }

    private sealed class RecordingHost : IHost
    {
        private readonly List<string> _events = [];

        public bool FailStop { get; init; }

        public IReadOnlyList<string> Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public int StopCalls { get; private set; }

        public int DisposeCalls { get; private set; }

        public IServiceProvider Services { get; } = new EmptyServices();

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            lock (_events)
            {
                _events.Add("stop:start");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken).ConfigureAwait(false);

            lock (_events)
            {
                _events.Add(FailStop ? "stop:throw" : "stop:end");
            }

            if (FailStop)
            {
                throw new InvalidOperationException("stop failed");
            }
        }

        public void Dispose()
        {
            DisposeCalls++;
            lock (_events)
            {
                _events.Add("dispose");
            }
        }

        private sealed class EmptyServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
