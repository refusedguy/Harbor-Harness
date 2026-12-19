using System.Threading.Channels;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Dialing through the reconnect decorator is serialized: concurrent
///     callers share exactly one cached generation, and a failed dial disposes
///     both the inner client and its transport.
/// </summary>
public class ReconnectDialTests
{
    [Test]
    [Timeout(30_000)]
    public async Task ConcurrentDials_ShareOneCachedGeneration(CancellationToken cancellationToken)
    {
        var connectGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int transportCalls = 0;
        int clientCalls = 0;
        var transports = new List<FakeTransport>();
        var clients = new List<FakeRpc>();
        var listLock = new Lock();

        var wrapper = new ReconnectableRpcClient(
            _ =>
            {
                Interlocked.Increment(ref transportCalls);
                var transport = new FakeTransport();
                lock (listLock) { transports.Add(transport); }
                return Task.FromResult<IIpcClientTransport>(transport);
            },
            _ =>
            {
                Interlocked.Increment(ref clientCalls);
                var client = new FakeRpc(connectGate, dialStarted);
                lock (listLock) { clients.Add(client); }
                return client;
            },
            NullLogger.Instance);

        try
        {
            Task<IRpcClient>[] dials = Enumerable.Range(0, 8)
                .Select(_ => wrapper.ConnectAsync(cancellationToken))
                .ToArray();

            await dialStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            await Assert.That(Volatile.Read(ref transportCalls)).IsEqualTo(1);
            await Assert.That(Volatile.Read(ref clientCalls)).IsEqualTo(1);

            connectGate.TrySetResult();
            IRpcClient[] results = await Task.WhenAll(dials).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

            for (int i = 1; i < results.Length; i++)
            {
                await Assert.That(ReferenceEquals(results[i], results[0])).IsTrue();
            }

            await Assert.That(Volatile.Read(ref transportCalls)).IsEqualTo(1);
            await Assert.That(Volatile.Read(ref clientCalls)).IsEqualTo(1);
            await Assert.That(clients[0].DisposeCount).IsEqualTo(0);
            await Assert.That(transports[0].DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await wrapper.DisposeAsync();
        }

        await Assert.That(clients[0].DisposeCount).IsEqualTo(1);
        await Assert.That(transports[0].DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task FailedDial_DisposesInnerClientAndTransport()
    {
        var transport = new FakeTransport();
        var client = new FakeRpc(connectGate: null, started: null)
        {
            ConnectFailure = new InvalidOperationException("dial failed")
        };
        var wrapper = new ReconnectableRpcClient(
            _ => Task.FromResult<IIpcClientTransport>(transport),
            _ => client,
            NullLogger.Instance);

        Exception? failure = null;
        try
        {
            await wrapper.ConnectAsync();
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsTypeOf<InvalidOperationException>();
        await Assert.That(client.DisposeCount).IsEqualTo(1);
        await Assert.That(transport.DisposeCount).IsEqualTo(1);

        await wrapper.DisposeAsync();
    }

    private sealed class FakeTransport : IIpcClientTransport
    {
        private int _disposeCount;

        public string Endpoint => "fake://dial-test";
        public bool IsBound => true;
        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public Task<Stream> ConnectAsync(CancellationToken ct = default) => Task.FromResult<Stream>(Stream.Null);
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeCount);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRpc(
        TaskCompletionSource? connectGate,
        TaskCompletionSource? started) : IRpcClient
    {
        private readonly Channel<EventFrame> _frames = Channel.CreateUnbounded<EventFrame>(
            new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
        private int _disposeCount;
        private int _connectCount;

        public Exception? ConnectFailure { get; set; }
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public int ConnectCount => Volatile.Read(ref _connectCount);

        public ChannelReader<EventFrame> EventFrames => _frames.Reader;
        public event EventHandler ConnectionLost = delegate { };

        public async Task ConnectAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _connectCount);
            started?.TrySetResult();
            if (connectGate is not null)
            {
                await connectGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            if (ConnectFailure is not null)
            {
                throw ConnectFailure;
            }
        }

        public Task<HarborResponse> SendAsync(HarborRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeCount);
            ConnectionLost.Invoke(this, EventArgs.Empty);
            _frames.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
