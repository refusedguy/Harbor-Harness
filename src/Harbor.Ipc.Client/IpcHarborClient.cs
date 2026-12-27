using System.Diagnostics;
using System.Runtime.CompilerServices;
using Harbor.Abstractions.Agents;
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
    private readonly MessagePackRpcClient _rpc;
    private readonly IIpcClientTransport _transport;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly Lock _stateLock = new();
    private int _connected;
    private int _activeEventSubscriptions;
    private int _disposed;
    private ConnectionStatus _connectionState = ConnectionStatus.Disconnected;
    private DaemonHandshakeInfo? _handshake;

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
    public ConnectionStatus ConnectionState
    {
        get
        {
            lock (_stateLock)
            {
                return _connectionState;
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged;

    /// <inheritdoc />
    public DaemonHandshakeInfo? Handshake
    {
        get
        {
            lock (_stateLock)
            {
                return _handshake;
            }
        }
    }

    /// <inheritdoc />
    public ulong? LastSequence => _eventSubscription.LastSequence;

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
            PublishConnectionState(ConnectionStatus.Connecting);
            try
            {
                await _rpc.ConnectAsync(ct).ConfigureAwait(false);
                HarborResponse handshakeResponse = await _rpc.SendAsync(new ConnectRequest(), ct).ConfigureAwait(false);
                if (handshakeResponse is ErrorResponse handshakeError)
                {
                    throw new IOException($"IPC connect handshake failed: {handshakeError.Message}");
                }

                if (handshakeResponse is OkResponse ok)
                {
                    DaemonHandshakeInfo? handshake = WireCodec.DeserializeDaemonHandshake(ok.Payload);
                    lock (_stateLock)
                    {
                        _handshake = handshake;
                    }
                }

                Volatile.Write(ref _connected, 1);
                PublishConnectionState(ConnectionStatus.Connected);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) debug?.SetTag("error", ex.Message);
                Volatile.Write(ref _connected, 0);
                lock (_stateLock)
                {
                    _handshake = null;
                }
                PublishConnectionState(ConnectionStatus.Disconnected);
                await ResetRpcConnectionAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <inheritdoc />
    public Task ConnectWithRetryAsync(CancellationToken ct = default) => ConnectAsync(ct);

    private void PublishConnectionState(ConnectionStatus status)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _connectionState != status;
            if (changed)
            {
                _connectionState = status;
            }
        }

        if (changed)
        {
            ConnectionStateChanged?.Invoke(this, new ConnectionStatusChangedEventArgs(status));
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
        try { _ = await _rpc.SendVoidAsync(new DisconnectRequest(), ct).ConfigureAwait(false); }
        catch (Exception ex) { IpcHarborClientLog.DisconnectHandshakeFailed(_logger, ex); }
        await ResetRpcConnectionAsync().ConfigureAwait(false);
        PublishConnectionState(ConnectionStatus.Disconnected);
    }

    private Task ResetRpcConnectionAsync() => _rpc.ResetConnectionAsync();

    // ── Agent ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
        _rpc.SendVoidAsync(new StartAgentRequest(sessionId, agentName), ct);

    /// <inheritdoc />
    public Task<Result> AbortAgentAsync(CancellationToken ct = default) =>
        _rpc.SendVoidAsync(new AbortAgentRequest(), ct);

    /// <inheritdoc />
    public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) =>
        _rpc.SendVoidAsync(new SendPromptRequest(prompt), ct);

    /// <inheritdoc />
    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId,
        string? agentName = null,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<SessionBinding>(
            new BindSessionRequest(sessionId, agentName),
            payload => WireCodec.DeserializeDomain<SessionBinding>(payload, ct),
            nullError: "Invalid session binding payload.",
            ct: ct);

    /// <inheritdoc />
    public async Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
    {
        Result bound = await BindSessionAsync(sessionId, null, ct).ConfigureAwait(false);
        if (bound.IsFailure)
        {
            return bound;
        }

        return await SendPromptAsync(prompt, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default) =>
        _rpc.SendVoidAsync(new SteerAgentRequest(sessionId, message), ct);

    /// <inheritdoc />
    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default) =>
        sessionId is null
            ? AbortAgentAsync(ct)
            : Task.FromResult(HarborClientErrors.UnsupportedResult("session-scoped abort"));

    // ── Sessions ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default) =>
        _rpc.SendTypedAsync<Session>(
            new CreateSessionRequest(dir, agent, provider, model),
            payload => WireCodec.DeserializeDomain<Session>(payload, ct),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<Session>>(
            new ListSessionsRequest(),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<Session>>(payload, ct)
                ?? Array.Empty<Session>(),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
        _rpc.SendTypedAsync<Session>(
            new GetSessionRequest(sessionId),
            payload => WireCodec.DeserializeDomain<Session>(payload, ct),
            ct: ct);

    /// <inheritdoc />
    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        _rpc.SendVoidAsync(new DeleteSessionRequest(sessionId), ct);

    /// <inheritdoc />
    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
    {
        byte[] payload = WireCodec.SerializeDomain(session, ct);
        return _rpc.SendVoidAsync(new UpdateSessionRequest(payload), ct);
    }

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<AgentMessage>>(
            new GetMessagesRequest(sessionId),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<AgentMessage>>(payload, ct)
                ?? Array.Empty<AgentMessage>(),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<SessionMessagePage>(
            new GetMessagesPageRequest(sessionId, limit, beforeMessageId),
            payload => SessionMessagePageCodec.Deserialize(payload, ct),
            nullError: "Invalid message page payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<SessionPage>> ListSessionsPageAsync(
        SessionListQuery query,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<SessionPage>(
            new ListSessionsPageRequest(query.Limit, query.Cursor, query.ProjectId),
            payload => SessionPageCodec.Deserialize(payload, ct),
            nullError: "Invalid session page payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<SessionStatsInfo>> GetSessionStatsAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<SessionStatsInfo>(
            new GetSessionStatsRequest(sessionId),
            payload => SessionStatsCodec.Deserialize(payload, ct),
            nullError: "Invalid session stats payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<SessionTreeResult>> GetSessionTreeAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<SessionTreeResult>(
            new GetSessionTreeRequest(sessionId),
            payload => SessionTreeCodec.Deserialize(payload, ct),
            nullError: "Invalid session tree payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<Session>> ForkSessionAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<Session>(
            new ForkSessionRequest(sessionId, messageId),
            payload => WireCodec.DeserializeDomain<Session>(payload, ct),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<int>> RewindSessionAsync(
        string sessionId,
        string messageId,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<int>(
            new RewindSessionRequest(sessionId, messageId),
            payload => WireCodec.DeserializeDomain<int>(payload, ct),
            nullError: "Invalid rewind result payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<Session>> RetitleSessionAsync(
        string sessionId,
        string title,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<Session>(
            new RetitleSessionRequest(sessionId, title),
            payload => WireCodec.DeserializeDomain<Session>(payload, ct),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<Session>>> SearchSessionsAsync(
        string query,
        int limit = 50,
        string? projectId = null,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<Session>>(
            new SearchSessionsRequest(query, limit, projectId),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<Session>>(payload, ct)
                ?? Array.Empty<Session>(),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<SessionTranscriptResult>> GetTranscriptAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<SessionTranscriptResult>(
            new GetTranscriptRequest(sessionId),
            payload => SessionTranscriptCodec.Deserialize(payload, ct),
            nullError: "Invalid session transcript payload.",
            ct: ct);

    // ── Providers ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<AgentDefinition>>(
            new ListAgentsRequest(),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<AgentDefinition>>(payload, ct)
                ?? Array.Empty<AgentDefinition>(),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<ProviderId>>(
            new ListProvidersRequest(),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<ProviderId>>(payload, ct)
                ?? Array.Empty<ProviderId>(),
            ct: ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null, CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<ModelInfo>>(
            new ListModelsRequest(providerId),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<ModelInfo>>(payload, ct)
                ?? Array.Empty<ModelInfo>(),
            ct: ct);

    // ── Tools ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        _rpc.SendTypedAsync<IReadOnlyList<ToolDescriptor>>(
            new ListToolsRequest(),
            payload => WireCodec.DeserializeDomain<IReadOnlyList<ToolDescriptor>>(payload, ct)
                ?? Array.Empty<ToolDescriptor>(),
            ct: ct);

    // ── Interaction / settings / panel data ────────────────────────────────

    /// <inheritdoc />
    public Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<InteractionReplyResult>(
            new RespondApprovalRequest(
                reply.SessionId,
                reply.ApprovalId,
                reply.InvocationId,
                reply.Generation,
                reply.Approved,
                reply.PersistDecision),
            payload => WireCodec.DeserializeDomain<InteractionReplyResult>(payload, ct),
            nullError: "Invalid interaction reply payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply,
        CancellationToken ct = default)
    {
        byte[] replyBytes = QuestionReplyCodec.Serialize(reply, ct);
        return _rpc.SendTypedAsync<InteractionReplyResult>(
            new RespondQuestionRequest(reply.SessionId, reply.RequestId, replyBytes),
            payload => WireCodec.DeserializeDomain<InteractionReplyResult>(payload, ct),
            nullError: "Invalid interaction reply payload.",
            ct: ct);
    }

    /// <inheritdoc />
    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default) =>
        _rpc.SendTypedAsync<HarborSettings>(
            new GetSettingsRequest(),
            payload => WireCodec.DeserializeDomain<HarborSettings>(payload, ct),
            nullError: "Invalid settings payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<HarborSettings>(
            new UpdateSettingsRequest(
                patch.DefaultProvider,
                patch.DefaultModel,
                patch.DefaultAgent,
                patch.OnboardingCompleted,
                patch.StorageBackend,
                patch.EnabledPlugins is null ? null : System.Linq.Enumerable.ToArray(patch.EnabledPlugins),
                patch.EnabledSkills is null ? null : System.Linq.Enumerable.ToArray(patch.EnabledSkills),
                patch.PermissionsJson),
            payload => WireCodec.DeserializeDomain<HarborSettings>(payload, ct),
            nullError: "Invalid settings payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default) =>
        _rpc.SendTypedAsync<AuthStatusSnapshot>(
            new GetAuthStatusRequest(),
            payload => AuthStatusCodec.Deserialize(payload, ct),
            nullError: "Invalid auth status payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId,
        string apiKey,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<ProviderAuthStatusInfo>(
            new SetProviderApiKeyRequest(providerId, apiKey),
            payload => WireCodec.DeserializeDomain<ProviderAuthStatusInfo>(payload, ct),
            nullError: "Invalid provider auth status payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<ProviderAuthStatusInfo>(
            new ClearProviderApiKeyRequest(providerId),
            payload => WireCodec.DeserializeDomain<ProviderAuthStatusInfo>(payload, ct),
            nullError: "Invalid provider auth status payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<ProviderTestResult>(
            new TestProviderRequest(providerId),
            payload => WireCodec.DeserializeDomain<ProviderTestResult>(payload, ct),
            nullError: "Invalid provider test payload.",
            ct: ct);

    /// <inheritdoc />
    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default) =>
        _rpc.SendTypedAsync<PanelDataResult>(
            new GetPanelDataRequest(
                (int)query.Kind,
                query.SessionId,
                query.Path,
                query.Cursor,
                query.Limit,
                query.ArgsJson),
            payload => WireCodec.DeserializeDomain<PanelDataResult>(payload, ct),
            nullError: "Invalid panel data payload.",
            ct: ct);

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
                    Result ack = await _rpc
                        .SendVoidAsync(new SubscribeToEventsRequest(sinceSequence), token)
                        .ConfigureAwait(false);
                    if (ack.IsFailure)
                    {
                        IpcHarborClientLog.EventSubscriptionRejected(_logger, ack.Error);
                        throw new InvalidOperationException($"Event subscription rejected: {ack.Error}");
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
        Volatile.Write(ref _connected, 0);
        PublishConnectionState(ConnectionStatus.Disconnected);
        await _rpc.DisposeAsync().ConfigureAwait(false);
        _connectLock.Dispose();
    }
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
