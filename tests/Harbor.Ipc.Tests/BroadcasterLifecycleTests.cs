using System.Collections;
using System.Reflection;
using Harbor.Abstractions.Events;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Broadcaster registration and subscription lifecycle: re-registering a
///     stream stops the replaced writer, and a repeated Start leaves exactly one
///     live bus subscription.
/// </summary>
[NotInParallel("ipc")]
public class BroadcasterLifecycleTests
{
    [Test]
    public async Task ReRegister_SameStream_StopsReplacedWriter()
    {
        var bus = new CountingEventBus();
        await using var broadcaster = new EventBroadcaster(bus, NullLogger<EventBroadcaster>.Instance);
        using var stream = new MemoryStream();
        using var writeLock = new SemaphoreSlim(1, 1);

        await broadcaster.RegisterAsync(stream, writeLock, null, "client-1");

        IList clients = (IList)GetField(broadcaster, "_clients")!;
        object oldRegistration = clients[0]!;
        var oldWriterTask = (Task?)GetField(oldRegistration, "_writerTask");
        await Assert.That(oldWriterTask).IsNotNull();
        await Assert.That(oldWriterTask!.IsCompleted).IsFalse();

        await broadcaster.RegisterAsync(stream, writeLock, null, "client-1");

        await Assert.That(oldWriterTask.IsCompleted).IsTrue();
        await Assert.That((Task?)GetField(oldRegistration, "_writerTask")).IsNull();
        await Assert.That((CancellationTokenSource?)GetField(oldRegistration, "_writerCts")).IsNull();
        await Assert.That(clients.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(clients[0], oldRegistration)).IsFalse();

        await broadcaster.UnregisterAsync(stream);
    }

    [Test]
    public async Task DoubleStart_LeavesExactlyOneLiveBusSubscription()
    {
        var bus = new CountingEventBus();
        var broadcaster = new EventBroadcaster(bus, NullLogger<EventBroadcaster>.Instance);

        broadcaster.Start();
        broadcaster.Start();

        await Assert.That(bus.ActiveSubscriptions).IsEqualTo(1);
        await Assert.That(bus.DisposeCalls).IsEqualTo(1);
        await Assert.That(bus.SubscribeCalls).IsEqualTo(2);

        await broadcaster.DisposeAsync();
        await Assert.That(bus.ActiveSubscriptions).IsEqualTo(0);
    }

    private static object? GetField(object target, string name)
        => target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(target);

    private sealed class CountingEventBus : IEventBus
    {
        private int _active;
        private int _subscribeCalls;
        private int _disposeCalls;

        public int ActiveSubscriptions => Volatile.Read(ref _active);
        public int SubscribeCalls => Volatile.Read(ref _subscribeCalls);
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);

        public Task PublishAsync(AgentEvent @event, CancellationToken ct = default) => Task.CompletedTask;

        public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler)
        {
            Interlocked.Increment(ref _subscribeCalls);
            Interlocked.Increment(ref _active);
            return new Disposer(() =>
            {
                Interlocked.Increment(ref _disposeCalls);
                Interlocked.Decrement(ref _active);
            });
        }

        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
            where TEvent : AgentEvent
            => Subscribe((evt, ct) => evt is TEvent typed ? handler(typed, ct) : ValueTask.CompletedTask);

        public IReadOnlyList<AgentEvent> GetScrollback(int maxEvents) => [];

        private sealed class Disposer(Action dispose) : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0) dispose();
            }
        }
    }
}
