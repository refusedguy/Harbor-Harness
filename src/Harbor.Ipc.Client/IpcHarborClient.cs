using System.Diagnostics;
using System.Runtime.CompilerServices;
using Harbor.Abstractions.Sessions;
namespace Harbor.Ipc;
/// <summary>
///     Out-of-process <see cref="IHarborClient" /> implementation. Talks to
///     a remote <c>HarborIpcServer</c> via MessagePack-over-pipe (Windows)
///     or MessagePack-over-Unix-domain-socket (Linux/Mac).
/// </summary>
/// <remarks>
///     <para>
///         This is the implementation used when <c>HARBOR_MODE=ipc-client</c>.
///         The UI layer gets the exact same <see cref="IHarborClient" />
///         surface as the in-process variant — switching modes is a
///         one-line DI change.
///     </para>
///     <para>
///         <b>Architecture:</b> this client never instantiates
///         <c>IAgent</c>, <c>ISessionStore</c>, <c>IProviderRegistry</c>,
///         <c>IToolRegistry</c>, or <c>IEventBus</c>. It only knows the wire
///         protocol. That means a UI process can be ~5 MB instead of
///         ~150 MB — the entire Harbor.Application / Harbor.Registries /
///         Harbor.Tools.Builtin / Harbor.Providers.* graph stays in the
///         server process.
///     </para>
/// </remarks>
public sealed class IpcHarborClient : IHarborClient
{
    private static readonly ActivitySource DebugSource = new("Harbor.Debug");
    private static readonly bool DebugOptIn =
        Environment.GetEnvironmentVariable("HARBOR_DEBUG")?.ToLowerInvariant() is "1" or "true" or "yes" or "on";
    private readonly EventSubscription _eventSubscription;
    private readonly ILogger<IpcHarborClient> _logger;
    private readonly IRpcClient _rpc;
    private readonly IIpcClientTransport _transport;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private int _connected;
    private int _activeEventSubscriptions;
    private int _disposed;

    /// <summary>
    ///     Construct an IPC client targeting the given pipe / socket.
    /// </summary>
    /// <param name="pipeName">Pipe name (Windows) or socket basename (Unix).</param>
    /// <param name="logger">Logger.</param>
    public IpcHarborClient(string pipeName, ILogger<IpcHarborClient> logger)
    {
        _logger = logger;
        _transport = new ClientPipeTransport(pipeName, logger);
        _rpc = new MessagePackRpcClient(_transport, logger);
        _eventSubscription = new EventSubscription(_rpc);
    }

    /// <summary>
    ///     Construct an IPC client with a pre-built transport (advanced — for tests).
    /// </summary>
    public IpcHarborClient(ClientPipeTransport transport, ILogger<IpcHarborClient> logger)
        : this(transport, logger, psk: null)
    {
    }

    /// <summary>
    ///     Construct an IPC client over any dialable transport with an
    ///     optional PSK (required against TCP/tailscale daemons).
    /// </summary>
    public IpcHarborClient(IIpcClientTransport transport, ILogger<IpcHarborClient> logger, string? psk)
    {
        _logger = logger;
        _transport = transport;
        _rpc = new MessagePackRpcClient(_transport, logger, psk);
        _eventSubscription = new EventSubscription(_rpc);
    }

    /// <summary>
    ///     Construct an IPC client targeting a networked daemon (host:port)
    ///     and authenticating with the given PSK immediately after dialing.
    /// </summary>
    public IpcHarborClient(string host, int port, ILogger<IpcHarborClient> logger, string? psk)
        : this(new TcpClientTransport(host, port,
                  (ILogger)logger ?? throw new ArgumentNullException(nameof(logger))),
              logger, psk)
    {
    }

    /// <inheritdoc />
    public bool IsConnected => Volatile.Read(ref _connected) == 1 && _transport.IsBound;

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        using Activity? debug = StartReconnectDebug();
        try
        {
            if (IsConnected) return;
            // A dropped transport leaves _connected set until the next dial.
            // Reset it so a reconnect after a daemon restart is not a no-op.
            Volatile.Write(ref _connected, 0);
            try
            {
                await _rpc.ConnectAsync(ct).ConfigureAwait(false);
                // Send a ConnectRequest handshake so the server can confirm protocol version.
                HarborResponse handshake = await _rpc.SendAsync(new ConnectRequest(), ct).ConfigureAwait(false);
                if (handshake is not OkResponse)
                {
                    string detail = handshake is ErrorResponse err
                        ? err.Message
                        : $"unexpected response {handshake.GetType().Name}";
                    throw new IOException($"IPC connect handshake failed: {detail}");
                }

                Volatile.Write(ref _connected, 1);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) debug?.SetTag("error", ex.Message);
                Volatile.Write(ref _connected, 0);
                await ResetRpcConnectionAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private static Activity? StartReconnectDebug()
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return null;
        Activity? activity = DebugSource.StartActivity("ipc");
        if (activity is null) return null;
        activity.SetTag("session.id", "default");
        activity.SetTag("ipc.op", "reconnect");
        activity.SetTag("ipc.side", "client");
        activity.SetTag("ipc.request_type", nameof(ConnectRequest));
        return activity;
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _connected, 0) == 0) return;
        try { await _rpc.SendAsync(new DisconnectRequest(), ct).ConfigureAwait(false); }
        catch (Exception ex) { IpcHarborClientLog.DisconnectHandshakeFailed(_logger, ex); }
        await ResetRpcConnectionAsync().ConfigureAwait(false);
    }

    private async Task ResetRpcConnectionAsync()
    {
        if (_rpc is MessagePackRpcClient concrete)
        {
            await concrete.ResetConnectionAsync().ConfigureAwait(false);
            return;
        }

        await _transport.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
    }

    // ── Agent ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new StartAgentRequest(sessionId, agentName), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure(err.Message)
            : Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result> AbortAgentAsync(CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new AbortAgentRequest(), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure(err.Message)
            : Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new SendPromptRequest(prompt), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure(err.Message)
            : Result.Success();
    }

    // ── Sessions ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new CreateSessionRequest(dir, agent, provider, model), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<Session>(err.Message)
            : Result.Success(WireCodec.DeserializeDomain<Session>(resp.AsOk().Payload, ct)!);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new ListSessionsRequest(), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<IReadOnlyList<Session>>(err.Message)
            : Result.Success(
                WireCodec.DeserializeDomain<IReadOnlyList<Session>>(resp.AsOk().Payload, ct)
                ?? Array.Empty<Session>());
    }

    /// <inheritdoc />
    public async Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new GetSessionRequest(sessionId), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<Session>(err.Message)
            : Result.Success(WireCodec.DeserializeDomain<Session>(resp.AsOk().Payload, ct)!);
    }

    /// <inheritdoc />
    public async Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new DeleteSessionRequest(sessionId), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure(err.Message)
            : Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
    {
        byte[] payload = WireCodec.SerializeDomain(session, ct);
        var resp = await _rpc.SendAsync(new UpdateSessionRequest(payload), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure(err.Message)
            : Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new GetMessagesRequest(sessionId), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<IReadOnlyList<AgentMessage>>(err.Message)
            : Result.Success(
                WireCodec.DeserializeDomain<IReadOnlyList<AgentMessage>>(resp.AsOk().Payload, ct)
                ?? Array.Empty<AgentMessage>());
    }

    /// <inheritdoc />
    public async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default)
    {
        var resp = await _rpc
            .SendAsync(new GetMessagesPageRequest(sessionId, limit, beforeMessageId), ct)
            .ConfigureAwait(false);
        if (resp is ErrorResponse err)
        {
            return Result.Failure<SessionMessagePage>(err.Message);
        }

        SessionMessagePage? page = SessionMessagePageCodec.Deserialize(resp.AsOk().Payload, ct);
        return page is null
            ? Result.Failure<SessionMessagePage>("Invalid message page payload.")
            : Result.Success(page);
    }

    // ── Providers ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new ListProvidersRequest(), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<IReadOnlyList<ProviderId>>(err.Message)
            : Result.Success(
                WireCodec.DeserializeDomain<IReadOnlyList<ProviderId>>(resp.AsOk().Payload, ct)
                ?? Array.Empty<ProviderId>());
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null, CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new ListModelsRequest(providerId), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<IReadOnlyList<ModelInfo>>(err.Message)
            : Result.Success(
                WireCodec.DeserializeDomain<IReadOnlyList<ModelInfo>>(resp.AsOk().Payload, ct)
                ?? Array.Empty<ModelInfo>());
    }

    // ── Tools ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default)
    {
        var resp = await _rpc.SendAsync(new ListToolsRequest(), ct).ConfigureAwait(false);
        return resp is ErrorResponse err
            ? Result.Failure<IReadOnlyList<ToolDescriptor>>(err.Message)
            : Result.Success(
                WireCodec.DeserializeDomain<IReadOnlyList<ToolDescriptor>>(resp.AsOk().Payload, ct)
                ?? Array.Empty<ToolDescriptor>());
    }

    // ── Streaming events ───────────────────────────────────────────────────

    /// <inheritdoc />
    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default, ulong? sinceSequence = null)
    {
        // Only the first concurrent local subscriber asks the server to
        // subscribe this connection; the rest fan out from the same wire
        // subscription. This avoids re-registering the same stream (which
        // would stop the active writer) while still sending a fresh subscribe
        // for a later, sequential enumeration.
        bool sendSubscribe = Interlocked.Increment(ref _activeEventSubscriptions) == 1;
        try
        {
            // Register the local fan-out queue first, then tell the server to
            // start pushing events for this client (replaying anything missed
            // after sinceSequence via the server replay ring).
            await foreach (var evt in _eventSubscription.ReadAllAsync(
                async token =>
                {
                    if (!sendSubscribe) return;
                    HarborResponse resp = await _rpc
                        .SendAsync(new SubscribeToEventsRequest(sinceSequence), token)
                        .ConfigureAwait(false);
                    if (resp is ErrorResponse err)
                    {
                        IpcHarborClientLog.EventSubscriptionRejected(_logger, err.Message);
                        throw new InvalidOperationException($"Event subscription rejected: {err.Message}");
                    }
                },
                ct).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeEventSubscriptions);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _rpc.DisposeAsync().ConfigureAwait(false);
        _connectLock.Dispose();
    }
}

/// <summary>
///     Helpers for casting <see cref="HarborResponse" /> to its concrete
///     <see cref="OkResponse" /> shape. Throws if the response is an error —
///     callers should check via <c>is ErrorResponse</c> first.
/// </summary>
internal static class HarborResponseExtensions
{
    /// <summary>Cast to <see cref="OkResponse" />, throwing if it's not.</summary>
    public static OkResponse AsOk(this HarborResponse response)
        => response as OkResponse
           ?? throw new InvalidOperationException(
               $"Expected OkResponse, got {response.GetType().Name}");
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="IpcHarborClient" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class IpcHarborClientLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Disconnect handshake failed")]
    public static partial void DisconnectHandshakeFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Event subscription rejected: {Error}")]
    public static partial void EventSubscriptionRejected(ILogger logger, string error);
}
