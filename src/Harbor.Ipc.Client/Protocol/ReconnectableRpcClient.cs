using System.Diagnostics;
using System.Runtime.CompilerServices;
using Harbor.Abstractions.Resilience;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Self-healing RPC client (sprint 6 A1): wraps dialing, an
///     <see cref="IRpcClient"/>, and a reconnecting event stream.
/// </summary>
/// <remarks>
///     <para>
///         <b>Why the inner client is injected (#494).</b> This type is a
///         DECORATOR, so its entire value is being substitutable for the thing
///         it wraps — and it could not be, because every one of its signatures
///         named the concrete <see cref="MessagePackRpcClient"/>: the
///         <c>_current</c> field, <c>ConnectAsync</c>'s
///         <c>Task&lt;MessagePackRpcClient&gt;</c> return, <c>DialAsync</c>'s
///         <c>Task&lt;(MessagePackRpcClient, …)&gt;</c> tuple,
///         <c>RegisterLost</c> and the nested <c>LostSubscription</c>. The price
///         was testability: the backoff ladder, subscribe-before-snapshot
///         ordering and sequence fencing were reachable only over a real
///         MessagePack pipe.
///     </para>
///     <para>
///         <see cref="IHarborClient" /> cannot be the contract here — it yields
///         <see cref="HarborEvent"/>, which has no sequence, and the reconnect
///         protocol is a sequence protocol. See <see cref="IRpcClient"/> for the
///         full argument. <c>clientFactory</c> is therefore injected rather than
///         <c>new</c>-ed here, which is what makes the state machine drivable
///         from a fake.
///     </para>
/// </remarks>
/// <remarks>
///     <para>
///         <b>Reconnect protocol</b> (reference: t3code ws.ts): exponential
///         backoff 0.5 s → 30 s cap with ±20 % jitter; on every redial the
///         client re-subscribes FIRST, presenting its last processed
///         <see cref="EventEnvelope.Sequence"/>; the server then replays the
///         missed range in order (<see cref="EventBroadcaster.MaxReplayEnvelopes"/>)
///         or answers <c>ResyncRequired</c>. The ladder's formula lives in
///         <see cref="TransientFailurePolicy" />. This class supplies only its
///         boundaries and the jitter flag (#2600), so reconnect tuning has one
///         owner.
///     </para>
///     <para>
///         <b>Subscribe-before-snapshot:</b> when a (re)sync is needed the
///         subscription is established BEFORE the consumer's snapshot loader
///         runs, so events fired during the snapshot fetch sit in the server
///         queue — zero loss window. Frames at or below the ack's
///         <c>ServerSequence</c> are dropped as snapshot-covered; the client
///         resumes normal sequence-dedup from there.
///     </para>
/// </remarks>
public sealed class ReconnectableRpcClient : IAsyncDisposable
{
    // Boundaries for the shared backoff ladder. The formula, the shift clamp and
    // the jitter factor live in TransientFailurePolicy; the reconnect path only
    // supplies its own 0.5 s → 30 s shape (#2600).
    private static readonly ActivitySource DebugSource = new("Harbor.Debug");
    private static readonly bool DebugOptIn =
        Environment.GetEnvironmentVariable("HARBOR_DEBUG")?.ToLowerInvariant() is "1" or "true" or "yes" or "on";
    private static readonly TimeSpan ReconnectBaseDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReconnectMaxDelay = TimeSpan.FromMilliseconds(30_000);

    private readonly object _lock = new();
    private readonly SemaphoreSlim _dialGate = new(1, 1);
    private readonly Func<CancellationToken, Task<IIpcClientTransport>> _transportFactory;
    private readonly Func<IIpcClientTransport, IRpcClient> _clientFactory;
    private readonly ILogger _logger;
    private int _disposed;

    private IRpcClient? _current;
    private IIpcClientTransport? _currentTransport;
    private ulong _lastSeen;
    private bool _hasSeen;
    private int _attempt;

    /// <summary>Raised every time a new underlying connection is up (tests/diagnostics).</summary>
    public event EventHandler? Connected = delegate { };

    /// <summary>
    ///     Construct a reconnecting client over a pair of injected factories.
    /// </summary>
    /// <param name="transportFactory">Dials a fresh transport per attempt.</param>
    /// <param name="clientFactory">
    ///     Wraps a transport in an RPC client. This is the seam: production
    ///     passes <c>t =&gt; new MessagePackRpcClient(t, logger, psk)</c>, a test
    ///     passes a fake and drives the whole reconnect state machine without a
    ///     pipe (#494).
    /// </param>
    /// <param name="logger">Logger.</param>
    public ReconnectableRpcClient(
        Func<CancellationToken, Task<IIpcClientTransport>> transportFactory,
        Func<IIpcClientTransport, IRpcClient> clientFactory,
        ILogger logger)
    {
        _transportFactory = transportFactory;
        _clientFactory = clientFactory;
        _logger = logger;
    }

    /// <summary>
    ///     The production factory: a real <see cref="MessagePackRpcClient"/>
    ///     over each transport. Lives here, not in the dial loop, so the loop
    ///     never names the implementation.
    /// </summary>
    public static Func<IIpcClientTransport, IRpcClient> DefaultClientFactory(
        ILogger logger, string? psk = null)
        => transport => new MessagePackRpcClient(transport, logger, psk);

    /// <summary>
    ///     Backoff for the Nth consecutive failed attempt (1-based), with jitter.
    ///     Delegates to <see cref="TransientFailurePolicy" />
    ///     so the reconnect ladder is the same formula the MCP transports use;
    ///     only the boundaries differ.
    /// </summary>
    public TimeSpan NextBackoffDelay()
    {
        lock (_lock)
        {
            int failedAttempt = _attempt + 1;
            _attempt++;
            return TransientFailurePolicy.BackoffDelay(
                failedAttempt, ReconnectBaseDelay, ReconnectMaxDelay, jitter: true);
        }
    }

    /// <summary>Reset the backoff ladder after a successful exchange.</summary>
    private void NoteSuccess()
    {
        lock (_lock) { _attempt = 0; }
    }

    /// <summary>Dial once and expose the inner client for request/response calls.</summary>
    public async Task<IRpcClient> ConnectAsync(CancellationToken ct = default)
    {
        var (inner, _) = await DialAsync(ct).ConfigureAwait(false);
        return inner;
    }

    /// <summary>Send a request over the current connection (dialing if needed).</summary>
    public async Task<HarborResponse> SendAsync(HarborRequest request, CancellationToken ct = default)
    {
        using Activity? debug = StartIpcDebug("request", request.GetType().Name);
        try
        {
            var (inner, _) = await DialAsync(ct).ConfigureAwait(false);
            HarborResponse response = await inner.SendAsync(request, ct).ConfigureAwait(false);
            if (debug is not null)
            {
                debug.SetTag("ipc.response_type", response.GetType().Name);
                if (response is ErrorResponse error) debug.SetTag("error", error.Message);
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            debug?.SetTag("error", ex.Message);
            throw;
        }
    }

    /// <summary>
    ///     The reconnecting event stream. Enumerated frames are exactly-once
    ///     per server sequence (duplicates dropped), ordered, and survive
    ///     arbitrary connection loss. <paramref name="loadSnapshotAsync"/>
    ///     is invoked only after a subscription exists AND the server asked
    ///     for a resync (or on first subscribe).
    /// </summary>
    public async IAsyncEnumerable<EventFrame> SubscribeWithReconnectAsync(
        Func<CancellationToken, Task> loadSnapshotAsync,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ulong resyncBaseline = 0;
        bool holdingResyncBaseline = false;

        while (!ct.IsCancellationRequested)
        {
            IRpcClient inner;
            try
            {
                (inner, _) = await DialAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await DelayBackoffAsync(ct).ConfigureAwait(false);
                continue;
            }

            SubscribeToEventsRequest subscribeRequest = _hasSeen
                ? new SubscribeToEventsRequest(_lastSeen)
                : new SubscribeToEventsRequest();

            HarborResponse response;
            try
            {
                response = await inner.SendAsync(subscribeRequest, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ReconnectableRpcClientLog.SubscribeFailed(_logger, ex);
                await DropConnectionAsync().ConfigureAwait(false);
                await DelayBackoffAsync(ct).ConfigureAwait(false);
                continue;
            }

            NoteSuccess();
            if (response is not OkResponse ok || ok.Payload is null)
            {
                // Protocol-level refusal (PSK gate, unknown request…) — not
                // transient; fail loudly instead of spinning.
                string message = response is ErrorResponse err ? err.Message : "empty subscribe ack";
                throw new InvalidOperationException($"Event subscription rejected: {message}");
            }

            var ack = WireCodec.DeserializeDomain<SubscriptionAck>(ok.Payload, ct)!;

            // Subscribe is ALREADY established here: anything published during
            // the snapshot fetch is buffered server-side / queued in-band —
            // zero loss window (subscribe-before-snapshot, TZ A1).
            //
            // Baseline hold afterwards drops frames ≤ ServerSequence: they are
            // covered by the freshly loaded snapshot, so re-applying them
            // would duplicate state.
            if (!_hasSeen || ack.ResyncRequired)
            {
                await loadSnapshotAsync(ct).ConfigureAwait(false);
                resyncBaseline = ack.ServerSequence;
                holdingResyncBaseline = true;
                // Reset the cursor from the ack: on a server restart the new
                // sequence starts at zero (or at the ack's current sequence on
                // an oversized gap), and keeping the stale cursor would drop
                // every post-restart frame as a duplicate.
                _lastSeen = ack.ServerSequence;
                _hasSeen = true;
            }

            // Pump until the connection dies, then loop around and re-subscribe.
            // (No yield inside try/catch — C# iterators forbid it — so reads go
            // through a failure-reporting helper instead.)
            bool died = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var lost = RegisterLost(inner, () => linked.Cancel());
            try
            {
                while (!linked.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    (bool frameOk, bool connDied, EventFrame frame) =
                        await ReadOneFrameAsync(inner.EventFrames, linked.Token).ConfigureAwait(false);
                    if (!frameOk)
                    {
                        died = connDied;
                        if (died) break;
                        continue;
                    }

                    if (holdingResyncBaseline)
                    {
                        if (frame.Sequence <= resyncBaseline) continue; // covered by the snapshot
                        holdingResyncBaseline = false;
                    }
                    else if (_hasSeen && frame.Sequence <= _lastSeen)
                    {
                        continue; // duplicate (dedup by monotonic sequence)
                    }

                    _lastSeen = frame.Sequence;
                    _hasSeen = true;
                    yield return frame;
                }
            }
            finally
            {
                lost.Dispose();
            }

            if (ct.IsCancellationRequested) break;
            if (died)
            {
                await DropConnectionAsync().ConfigureAwait(false);
                await DelayBackoffAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await DropConnectionAsync().ConfigureAwait(false);
        _dialGate.Dispose();
    }

    // ── Plumbing ───────────────────────────────────────────────────────────

    /// <summary>Read one frame; reports connection death instead of throwing.</summary>
    private static async Task<(bool Ok, bool ConnectionDied, EventFrame Frame)> ReadOneFrameAsync(
        ChannelReader<EventFrame> reader, CancellationToken ct)
    {
        try
        {
            EventFrame frame = await reader.ReadAsync(ct).ConfigureAwait(false);
            return (true, false, frame);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, true, default);
        }
        catch (Exception)
        {
            return (false, true, default);
        }
    }

    private async Task<(IRpcClient Inner, IIpcClientTransport Transport)> DialAsync(CancellationToken ct)
    {
        await _dialGate.WaitAsync(ct).ConfigureAwait(false);
        IRpcClient inner = null!;
        IIpcClientTransport transport = null!;
        bool fresh = false;
        try
        {
            lock (_lock)
            {
                if (_current is not null && _currentTransport is not null)
                {
                    return (_current, _currentTransport);
                }
            }

            transport = await _transportFactory(ct).ConfigureAwait(false);
            inner = _clientFactory(transport);
            try
            {
                await inner.ConnectAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                try { await inner.DisposeAsync().ConfigureAwait(false); }
                finally { await transport.DisposeAsync().ConfigureAwait(false); }
                throw;
            }

            lock (_lock)
            {
                _current = inner;
                _currentTransport = transport;
            }

            fresh = true;
        }
        finally
        {
            _dialGate.Release();
        }

        if (fresh)
        {
            Connected?.Invoke(this, EventArgs.Empty);
        }

        return (inner, transport);
    }

    private async Task DropConnectionAsync()
    {
        IRpcClient? inner;
        IIpcClientTransport? transport;
        lock (_lock)
        {
            inner = _current;
            transport = _currentTransport;
            _current = null;
            _currentTransport = null;
        }

        if (inner is not null) await inner.DisposeAsync().ConfigureAwait(false);
        if (transport is not null) await transport.DisposeAsync().ConfigureAwait(false);
    }

    private async Task DelayBackoffAsync(CancellationToken ct)
    {
        TimeSpan delay = NextBackoffDelay();
        if (DebugOptIn && DebugSource.HasListeners())
        {
            using Activity? activity = StartIpcDebug("reconnect", requestType: null, sessionId: "default");
            activity?.SetTag("ipc.attempt", _attempt);
            activity?.SetTag("ipc.delay_ms", delay.TotalMilliseconds);
        }

        ReconnectableRpcClientLog.ReconnectingIn(_logger, delay.TotalMilliseconds);
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException oce)
        {
            // Shutdown while waiting — the caller's loop checks ct next.
            _ = oce;
        }
    }

    /// <summary>Test hook: sever the current underlying connection (network-cut simulation).</summary>
    public async Task CutCurrentConnectionForTestAsync()
    {
        // Disposes the inner client and transport AND clears the cached
        // generation, so the next DialAsync opens a genuinely fresh socket.
        // The disposed inner's read loop dies → the pump treats this
        // generation as dead → backoff → re-dial → re-subscribe.
        await DropConnectionAsync().ConfigureAwait(false);
    }

    private static Activity? StartIpcDebug(string op, string? requestType, string sessionId = "default")
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return null;
        Activity? activity = DebugSource.StartActivity("ipc");
        if (activity is null) return null;
        activity.SetTag("session.id", sessionId);
        activity.SetTag("ipc.op", op);
        activity.SetTag("ipc.side", "client");
        if (requestType is not null) activity.SetTag("ipc.request_type", requestType);
        return activity;
    }

    private static IDisposable RegisterLost(IRpcClient inner, Action onLost)
        => new LostSubscription(inner, onLost);

    private sealed class LostSubscription : IDisposable
    {
        private readonly IRpcClient _inner;
        private readonly Action _onLost;

        public LostSubscription(IRpcClient inner, Action onLost)
        {
            _inner = inner;
            _onLost = onLost;
            _inner.ConnectionLost += Handler;
        }

        private void Handler(object? sender, EventArgs e) => _onLost();

        public void Dispose() => _inner.ConnectionLost -= Handler;
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="ReconnectableRpcClient" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ReconnectableRpcClientLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Subscribe failed; reconnecting")]
    public static partial void SubscribeFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Reconnecting in {Delay}ms")]
    public static partial void ReconnectingIn(ILogger logger, double delay);
}
