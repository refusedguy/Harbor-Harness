using System.Runtime.CompilerServices;
namespace Harbor.Ipc.Protocol;
/// <summary>
///     Adapter that exposes the RPC client's event channel as an
///     <see cref="IAsyncEnumerable{HarborEvent}" /> for
///     <see cref="IHarborClient.SubscribeToEventsAsync" />.
/// </summary>
/// <remarks>
///     Every enumeration owns its own bounded queue fed by one shared pump
///     reading the RPC client's event channel, so concurrent subscribers all
///     receive the full sequence instead of competing for one reader.
/// </remarks>
public sealed class EventSubscription
{
    private readonly IRpcClient _client;
    private readonly Lock _lock = new();
    private readonly List<Channel<EventFrame>> _subscribers = [];
    private Task? _pump;
    private bool _completed;
    private ulong? _lastSequence;

    /// <summary>Sequence of the newest event frame pumped from the wire, or null.</summary>
    public ulong? LastSequence
    {
        get
        {
            lock (_lock)
            {
                return _lastSequence;
            }
        }
    }

    /// <summary>
    ///     Construct an event subscription over the given RPC client.
    /// </summary>
    /// <param name="client">
    ///     The wire-level contract (#494). This type reads exactly one member —
    ///     <c>EventFrames</c> — so it never needed the concrete client.
    /// </param>
    public EventSubscription(IRpcClient client)
    {
        _client = client;
    }

    /// <summary>
    ///     Enumerate events from the client's event channel until
    ///     <paramref name="ct" /> is cancelled or the channel completes.
    /// </summary>
    public async IAsyncEnumerable<HarborEvent> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (HarborEvent evt in ReadAllCoreAsync(beforeReading: null, ct).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    /// <summary>
    ///     Enumerate events after running <paramref name="beforeReading" />
    ///     once the per-enumeration queue is already registered, so a wire
    ///     subscribe ack cannot race ahead of the subscriber queue.
    /// </summary>
    internal async IAsyncEnumerable<HarborEvent> ReadAllAsync(
        Func<CancellationToken, Task> beforeReading,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (HarborEvent evt in ReadAllCoreAsync(beforeReading, ct).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    private async IAsyncEnumerable<HarborEvent> ReadAllCoreAsync(
        Func<CancellationToken, Task>? beforeReading,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateBounded<EventFrame>(new BoundedChannelOptions(4096)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        lock (_lock)
        {
            if (_completed)
            {
                channel.Writer.TryComplete();
            }
            else
            {
                _subscribers.Add(channel);
                if (_pump is null)
                    _pump = Task.Run(PumpAsync, CancellationToken.None);
            }
        }

        try
        {
            if (beforeReading is not null)
            {
                await beforeReading(ct).ConfigureAwait(false);
            }

            await foreach (var frame in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return frame.Event;
            }
        }
        finally
        {
            lock (_lock)
            {
                _subscribers.Remove(channel);
            }
            channel.Writer.TryComplete();
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var frame in _client.EventFrames.ReadAllAsync().ConfigureAwait(false))
            {
                Channel<EventFrame>[] snapshot;
                lock (_lock)
                {
                    if (frame.Sequence > 0)
                    {
                        _lastSequence = frame.Sequence;
                    }

                    if (_subscribers.Count == 0) continue;
                    snapshot = [.. _subscribers];
                }

                foreach (Channel<EventFrame> subscriber in snapshot)
                {
                    subscriber.Writer.TryWrite(frame);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client disposal path.
        }
        catch (Exception ex)
        {
            // A failed event channel ends every active enumeration below.
            _ = ex.Message;
        }
        finally
        {
            Channel<EventFrame>[] snapshot;
            lock (_lock)
            {
                _completed = true;
                _pump = null;
                snapshot = [.. _subscribers];
                _subscribers.Clear();
            }

            foreach (Channel<EventFrame> subscriber in snapshot)
            {
                subscriber.Writer.TryComplete();
            }
        }
    }
}
