using System.Diagnostics;
using System.IO.Pipelines;

namespace Harbor.Ipc.Protocol;
/// <summary>
///     MessagePack RPC client. Sends <see cref="HarborRequest" />s over a
///     <see cref="ClientPipeTransport" /> stream and awaits the matching
///     <see cref="HarborResponse" /> (matched by <see cref="HarborResponse.RequestId" />).
///     Out-of-band <see cref="EventEnvelope" /> frames are demultiplexed
///     into a per-client event channel.
/// </summary>
/// <remarks>
///     <para>
///         <b>Pipeline:</b> a single read loop drains the stream and routes
///         each incoming frame. <see cref="OkResponse" /> /
///         <see cref="ErrorResponse" /> complete the pending request's
///         <see cref="TaskCompletionSource{HarborResponse}" />;
///         <see cref="EventEnvelope" /> frames are pushed to the event
///         channel for the <see cref="EventSubscription" /> to enumerate.
///     </para>
///     <para>
///         <b>Framing (perf sprint):</b> the read loop owns ONE persistent
///         <see cref="PipeReader" /> per connection — required because
///         responses and event envelopes interleave on the same stream, so
///         bytes over-read past the current frame must stay buffered for the
///         next frame. A per-call transient reader would discard them.
///     </para>
///     <para>
///         <b>Concurrency:</b> a single writer serializes request frames
///         through a <see cref="SemaphoreSlim" />; multiple awaiters can be
///         in-flight at once, each waiting on its own TCS.
///     </para>
/// </remarks>
public sealed class MessagePackRpcClient : IRpcClient
{
    private static readonly ActivitySource DebugSource = new("Harbor.Debug");
    private static readonly bool DebugOptIn =
        Environment.GetEnvironmentVariable("HARBOR_DEBUG")?.ToLowerInvariant() is "1" or "true" or "yes" or "on";
    private readonly CancellationTokenSource _cts = new();
    private readonly Channel<EventFrame> _frameChannel =
        Channel.CreateBounded<EventFrame>(new BoundedChannelOptions(4096)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    private readonly ILogger _logger;
    private readonly string? _psk;

    private readonly Dictionary<Guid, TaskCompletionSource<HarborResponse>> _pending = new();
    private readonly Lock _pendingLock = new();
    private readonly IIpcClientTransport _transport;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _disposed;
    private Task? _readLoopTask;
    private CancellationTokenSource? _connectionCts;
    private Stream? _stream;
    private PipeReader? _reader;

    /// <summary>
    ///     Construct an RPC client over the given transport.
    /// </summary>
    /// <param name="transport">Transport to dial through.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="psk">
    ///     Optional pre-shared key: sent as a <see cref="PskAuthRequest" />
    ///     immediately after the stream opens. Required against PSK-gated
    ///     (TCP/tailscale) listeners; ignored by ungated ones.
    /// </param>
    public MessagePackRpcClient(IIpcClientTransport transport, ILogger logger, string? psk = null)
    {
        _transport = transport;
        _logger = logger;
        _psk = psk;
    }

    /// <inheritdoc />
    public ChannelReader<EventFrame> EventFrames => _frameChannel.Reader;

    /// <inheritdoc />
    public event EventHandler ConnectionLost = delegate { };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _cts.Cancel();
        _frameChannel.Writer.TryComplete();

        Task? readLoop = _readLoopTask;
        if (readLoop is not null)
        {
            try { await readLoop.ConfigureAwait(false); }
            catch (OperationCanceledException)
            { /* expected on shutdown */
            }
            catch (Exception ex) { MessagePackRpcClientLog.ReadLoopEndedWithError(_logger, ex); }
        }

        CancellationTokenSource? connectionCts = _connectionCts;
        _connectionCts = null;
        connectionCts?.Dispose();

        // Cancel any pending request TCSs so their awaiters don't hang.
        lock (_pendingLock)
        {
            foreach (var tcs in _pending.Values)
            {
                tcs.TrySetCanceled();
            }
            _pending.Clear();
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
        _connectLock.Dispose();
        _writeLock.Dispose();
    }

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_stream is not null) return;

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_stream is not null) return;

            // Let any dying read loop finish its cleanup (and transport
            // disconnect) before this generation dials a fresh stream.
            Task? previousLoop = _readLoopTask;
            if (previousLoop is not null)
            {
                try { await previousLoop.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { MessagePackRpcClientLog.ReadLoopEndedWithError(_logger, ex); }
                _readLoopTask = null;
            }

            if (_connectionCts is not null)
            {
                _connectionCts.Dispose();
                _connectionCts = null;
            }

            Stream stream = await _transport.ConnectAsync(ct).ConfigureAwait(false);
            var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _connectionCts = connectionCts;
            _stream = stream;
            PipeReader reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
            _reader = reader;
            _readLoopTask = ReadLoopAsync(reader, stream, connectionCts.Token);

            if (_psk is not null)
            {
                try
                {
                    HarborResponse authResponse = await SendAsync(new PskAuthRequest(_psk), ct).ConfigureAwait(false);
                    if (authResponse is ErrorResponse authError)
                    {
                        throw new IOException($"PSK authentication failed: {authError.Message}");
                    }

                    if (authResponse is not OkResponse)
                    {
                        throw new IOException(
                            $"PSK authentication failed: unexpected response {authResponse.GetType().Name}");
                    }
                }
                catch
                {
                    // Auth failed: tear down stream + read loop synchronously so
                    // a retry re-dials and re-authenticates instead of reusing
                    // a live socket that never passed the gate.
                    await TearDownConnectionAsync(connectionCts).ConfigureAwait(false);
                    throw;
                }
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <summary>Tear down the current connection (used on handshake failure/disconnect).</summary>
    internal async Task ResetConnectionAsync()
    {
        CancellationTokenSource? connectionCts = _connectionCts;
        if (connectionCts is not null)
        {
            await TearDownConnectionAsync(connectionCts).ConfigureAwait(false);
            return;
        }

        try { await _transport.DisconnectAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { MessagePackRpcClientLog.SuppressTransportDisconnect(_logger, ex); }
    }

    private async Task TearDownConnectionAsync(CancellationTokenSource connectionCts)
    {
        try { await connectionCts.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { }

        Task? readLoop = _readLoopTask;
        if (readLoop is not null)
        {
            try { await readLoop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { MessagePackRpcClientLog.ReadLoopEndedWithError(_logger, ex); }
        }

        if (ReferenceEquals(_connectionCts, connectionCts))
        {
            _connectionCts = null;
            _readLoopTask = null;
        }

        _stream = null;
        _reader = null;
        connectionCts.Dispose();
    }

    /// <inheritdoc />
    public async Task<HarborResponse> SendAsync(HarborRequest request, CancellationToken ct = default)
    {
        using Activity? debug = StartIpcDebug(request.GetType().Name);
        try
        {
            if (_stream is null)
                throw new InvalidOperationException("Client is not connected. Call ConnectAsync first.");

            var tcs = new TaskCompletionSource<HarborResponse>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pendingLock)
            {
                _pending[request.RequestId] = tcs;
            }

            bool written = false;
            try
            {
                await _writeLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await WireCodec.WriteRequestAsync(_stream, request, ct).ConfigureAwait(false);
                    written = true;
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            catch
            {
                if (!written)
                {
                    // The request never made it to the wire — remove the TCS NOW,
                    // otherwise it leaks in _pending forever (ipc-deep §2).
                    lock (_pendingLock) { _pending.Remove(request.RequestId); }
                }

                throw;
            }

            // Unregister the TCS on cancellation so the read loop doesn't try
            // to complete a dead TCS later.
            using var registration = ct.Register(() =>
            {
                lock (_pendingLock) { _pending.Remove(request.RequestId); }
                tcs.TrySetCanceled(ct);
            });

            HarborResponse response = await tcs.Task.ConfigureAwait(false);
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

    private static Activity? StartIpcDebug(string requestType)
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return null;
        Activity? activity = DebugSource.StartActivity("ipc");
        if (activity is null) return null;
        activity.SetTag("session.id", "default");
        activity.SetTag("ipc.op", "request");
        activity.SetTag("ipc.side", "client");
        activity.SetTag("ipc.request_type", requestType);
        return activity;
    }

    // ── Read loop ──────────────────────────────────────────────────────────

    private async Task ReadLoopAsync(PipeReader reader, Stream stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ReferenceEquals(_stream, stream))
        {
            HarborResponse? response;
            try
            {
                response = await WireCodec.ReadResponseAsync(reader, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (EndOfStreamException) { break; }
            catch (Exception ex)
            {
                MessagePackRpcClientLog.ReadFailed(_logger, ex);
                break;
            }

            if (response is null) break;

            if (response is EventEnvelope envelope)
            {
                HandleEventEnvelope(envelope);
                continue;
            }

            // Regular response — complete the matching TCS.
            TaskCompletionSource<HarborResponse>? tcs = null;
            lock (_pendingLock)
            {
                if (_pending.TryGetValue(response.RequestId, out tcs))
                {
                    _pending.Remove(response.RequestId);
                }
            }

            tcs?.TrySetResult(response);
        }

        // Stream ended — fail all pending requests so callers don't hang,
        // reset dial state so ConnectAsync can re-open a fresh connection,
        // and signal reconnecting callers (ipc-deep §2: "_stream is not null"
        // used to make every later call write into a dead pipe forever).
        lock (_pendingLock)
        {
            foreach (var tcs in _pending.Values)
            {
                tcs.TrySetException(new IOException("Server closed the connection"));
            }
            _pending.Clear();
        }

        if (ReferenceEquals(_reader, reader))
        {
            // Release the persistent reader's pooled buffers (leaveOpen — the
            // transport owns the stream's lifetime).
            await reader.CompleteAsync().ConfigureAwait(false);
            _reader = null;
        }

        if (ReferenceEquals(_stream, stream))
        {
            _stream = null;
        }

        try { await _transport.DisconnectAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { MessagePackRpcClientLog.SuppressTransportDisconnect(_logger, ex); }

        if (Volatile.Read(ref _disposed) == 0)
        {
            ConnectionLost.Invoke(this, EventArgs.Empty);
        }
    }

    private void HandleEventEnvelope(EventEnvelope envelope)
    {
        if (envelope.EventBytes is null) return;

        try
        {
            HarborEventData? data = WireCodec.DeserializeEventData(envelope.EventBytes);
            if (data is null) return;
            var evt = HarborEventMapping.FromData(data);
            // Honestly bounded (A4): DropOldest keeps memory flat when a UI
            // consumer stalls — the old "channel full" branch was dead code
            // over an unbounded channel.
            _frameChannel.Writer.TryWrite(new EventFrame(envelope.Sequence, evt));
        }
        catch (Exception ex)
        {
            MessagePackRpcClientLog.FailedToDeserializeEventEnvelope(_logger, ex);
        }
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="MessagePackRpcClient" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class MessagePackRpcClientLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Read loop ended with error during dispose")]
    public static partial void ReadLoopEndedWithError(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Read failed; closing client")]
    public static partial void ReadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Suppress transport disconnect after read-loop death")]
    public static partial void SuppressTransportDisconnect(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Failed to deserialize event envelope")]
    public static partial void FailedToDeserializeEventEnvelope(ILogger logger, Exception ex);
}
