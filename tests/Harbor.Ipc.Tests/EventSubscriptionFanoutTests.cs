using System.Threading.Channels;
using Harbor.Ipc.Protocol;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Client-side event fan-out: each enumeration on one EventSubscription
///     owns its own queue and receives the full frame sequence.
/// </summary>
public class EventSubscriptionFanoutTests
{
    [Test]
    [Timeout(30_000)]
    public async Task TwoConcurrentEnumerations_BothReceiveFullSequence(CancellationToken cancellationToken)
    {
        var rpc = new FakeRpcClient();
        var subscription = new EventSubscription(rpc);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<HarborEvent> first =
            subscription.ReadAllAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        IAsyncEnumerator<HarborEvent> second =
            subscription.ReadAllAsync(cts.Token).GetAsyncEnumerator(cts.Token);

        try
        {
            Task<bool> moveFirst = first.MoveNextAsync().AsTask();
            Task<bool> moveSecond = second.MoveNextAsync().AsTask();

            rpc.Push(new EventFrame(1, new HarborEvent.TurnStart(1)));
            rpc.Push(new EventFrame(2, new HarborEvent.TurnStart(2)));

            await Assert.That(await moveFirst).IsTrue();
            await Assert.That(await moveSecond).IsTrue();
            var firstOne = first.Current as HarborEvent.TurnStart;
            var secondOne = second.Current as HarborEvent.TurnStart;
            await Assert.That(firstOne).IsNotNull();
            await Assert.That(secondOne).IsNotNull();
            await Assert.That(firstOne!.Turn).IsEqualTo(1);
            await Assert.That(secondOne!.Turn).IsEqualTo(1);

            await Assert.That(await first.MoveNextAsync()).IsTrue();
            await Assert.That(await second.MoveNextAsync()).IsTrue();
            var firstTwo = first.Current as HarborEvent.TurnStart;
            var secondTwo = second.Current as HarborEvent.TurnStart;
            await Assert.That(firstTwo!.Turn).IsEqualTo(2);
            await Assert.That(secondTwo!.Turn).IsEqualTo(2);
        }
        finally
        {
            await first.DisposeAsync();
            await second.DisposeAsync();
            await rpc.DisposeAsync();
        }
    }

    private sealed class FakeRpcClient : IRpcClient
    {
        private readonly Channel<EventFrame> _frames = Channel.CreateUnbounded<EventFrame>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        public ChannelReader<EventFrame> EventFrames => _frames.Reader;

        public event EventHandler ConnectionLost = delegate { };

        public void Push(EventFrame frame) => _frames.Writer.TryWrite(frame);

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<HarborResponse> SendAsync(HarborRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            ConnectionLost.Invoke(this, EventArgs.Empty);
            _frames.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
