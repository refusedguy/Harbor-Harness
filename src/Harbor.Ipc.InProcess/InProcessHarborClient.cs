using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc.Operations;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging;
namespace Harbor.Ipc.InProcess;
/// <summary>
///     Default <see cref="IHarborClient" /> implementation. Calls
///     <see cref="IAgent" />, <see cref="ISessionStore" />,
///     <see cref="IProviderRegistry" />, <see cref="IToolRegistry" /> and
///     <see cref="IEventBus" /> directly — no serialization, no network.
/// </summary>
/// <remarks>
///     <para>
///         This is the implementation used when <c>HARBOR_MODE=inprocess</c>
///         (the default). The UI layer gets the exact same
///         <see cref="IHarborClient" /> surface as the IPC variant, so
///         switching modes is a one-line DI change.
///     </para>
///     <para>
///         <b>Event bridging:</b> <see cref="SubscribeToEventsAsync" />
///         subscribes to <see cref="IEventBus" /> and projects the rich
///         <see cref="AgentEvent" /> hierarchy down to the wire-stable
///         <see cref="HarborEvent" /> union via an internal channel, using the
///         shared <see cref="AgentEventProjector" /> — the same table the IPC
///         broadcaster uses, so both modes deliver an identical stream (#495).
///     </para>
///     <para>
///         <b>Thread safety:</b> the underlying <see cref="IAgent" /> is
///         single-flight (<c>PromptAsync</c> returns failure if a run is
///         already in flight). All other methods delegate to thread-safe
///         registries.
///     </para>
/// </remarks>
public sealed class InProcessHarborClient : IHarborClient
{
    private readonly IAgent _agent;
    private readonly IAgentRegistry _agents;
    private readonly IApprovalCoordinator? _coordinator;
    private readonly InteractionBroker? _broker;
    private readonly IDisposable? _brokerSubscription;
    private readonly IEventBus _eventBus;
    private readonly CancellationTokenSource _eventBusCts = new();
    private readonly IDisposable _eventBusSubscription;
    private readonly Lock _subscribersLock = new();
    private readonly List<Channel<HarborEvent>> _subscribers = [];
    private readonly ILogger<InProcessHarborClient> _logger;
    private readonly HarborDaemonOperations _operations;
    private readonly IProviderRegistry _providers;
    private readonly ISessionStore _sessionStore;
    private readonly IToolRegistry _tools;

    // #495: active session + session-scoped turn tracking, owned by the ONE
    // shared AgentEvent → HarborEvent projector (Harbor.Ipc.Abstractions).
    // Parallel agent runs each keep their own turn index, so an emitted TurnEnd
    // can never carry another run's turn.
    private readonly ProjectionState _projection = new();
    private long _unmappedEventCount;
    private int _disposed;
    private TaskCompletionSource<bool>? _subscriptionReady;

    /// <summary>
    ///     Construct an in-process client wired to the supplied services.
    /// </summary>
    /// <param name="agent">The agent (single-flight runner).</param>
    /// <param name="agents">The agent registry (lookup by name).</param>
    /// <param name="sessionStore">The session store (CRUD + messages).</param>
    /// <param name="providers">The provider registry.</param>
    /// <param name="tools">The tool registry.</param>
    /// <param name="eventBus">The event bus (source of streaming events).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="coordinator">#49 PR1 approval/cancellation coordinator (null in tests).</param>
    /// <param name="operations">
    ///     Shared daemon operations. Nullable: a direct construction without it
    ///     builds a minimal instance over the core services, so session/run
    ///     operations work and absent optional services report UNSUPPORTED.
    /// </param>
    /// <param name="broker">
    ///     Shared interaction broker. Nullable: a host without one keeps
    ///     approvals/questions explicitly fail-closed.
    /// </param>
    public InProcessHarborClient(
        IAgent agent,
        IAgentRegistry agents,
        ISessionStore sessionStore,
        IProviderRegistry providers,
        IToolRegistry tools,
        IEventBus eventBus,
        ILogger<InProcessHarborClient> logger,
        IApprovalCoordinator? coordinator = null,
        HarborDaemonOperations? operations = null,
        InteractionBroker? broker = null)
    {
        _agent = agent;
        _agents = agents;
        _sessionStore = sessionStore;
        _providers = providers;
        _tools = tools;
        _eventBus = eventBus;
        _logger = logger;
        _coordinator = coordinator;
        _broker = broker;
        _operations = operations ?? HarborDaemonOperations.CreateMinimal(
            agent,
            agents,
            sessionStore,
            providers,
            coordinator);

        _eventBusSubscription = _eventBus.Subscribe(OnEventBusEventAsync);
        _brokerSubscription = broker?.Subscribe(OnInteractionRequestedAsync);
    }

    /// <inheritdoc />
    public bool IsConnected => Volatile.Read(ref _disposed) == 0;

    /// <inheritdoc />
    public ConnectionStatus ConnectionState =>
        Volatile.Read(ref _disposed) == 0 ? ConnectionStatus.Connected : ConnectionStatus.Disconnected;

    /// <inheritdoc />
    public event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public DaemonHandshakeInfo? Handshake => null;

    /// <inheritdoc />
    public ulong? LastSequence => null;

    /// <inheritdoc />
    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ConnectWithRetryAsync(CancellationToken ct = default) => ConnectAsync(ct);

    /// <inheritdoc />
    public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Completes when the event subscription has started receiving events.</summary>
    public Task SubscriptionReady
    {
        get
        {
            if (_subscriptionReady is null)
            {
                Interlocked.CompareExchange(ref _subscriptionReady,
                    new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously), null);
            }
            return _subscriptionReady.Task;
        }
    }

    // ── Agent ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
    {
        // ROP boundary #101: shared TryCreate → GetAgent preamble (same as RequestDispatcher).
        var agentDefResult = _agents.ResolveAgent(agentName);
        if (agentDefResult.IsFailure)
            return agentDefResult.ConvertFailure();

        var sessionResult = await _sessionStore.GetAsync(sessionId, ct).ConfigureAwait(false);
        if (sessionResult.IsFailure)
            return sessionResult.ConvertFailure();

        var session = sessionResult.Value;
        var boundAgent = agentDefResult.Value with
        {
            Model = session.Model,
            ProviderId = session.ProviderId
        };
        _agent.Initialize(session, boundAgent);
        InProcessHarborClientLog.AgentStarted(_logger, sessionId, agentName);
        return Result.Success();
    }

    /// <inheritdoc />
    public Task<Result> AbortAgentAsync(CancellationToken ct = default)
    {
        // #49 PR1: single cancellation ingress (null = direct construction in
        // tests without the coordinator; production hosts always pass it).
        if (_coordinator is not null)
        {
            _coordinator.RequestCancel(_agent);
        }
        else
        {
            _agent.RequestAbort();
        }

        return Task.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public async Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) => await _agent.PromptAsync(prompt, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId,
        string? agentName = null,
        CancellationToken ct = default) =>
        _operations.BindSessionAsync(sessionId, agentName, ct);

    /// <inheritdoc />
    public async Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
    {
        Result bound = await BindSessionAsync(sessionId, null, ct).ConfigureAwait(false);
        if (bound.IsFailure) return bound;
        return await SendPromptAsync(prompt, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default) =>
        _operations.SteerAsync(sessionId, message, ct);

    /// <inheritdoc />
    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default) =>
        _operations.AbortAsync(sessionId, ct);

    // ── Sessions ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default) => await _sessionStore.CreateAsync(dir, agent, provider, model, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) => await _sessionStore.ListAsync(null, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) => await _sessionStore.GetAsync(sessionId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) => await _sessionStore.DeleteAsync(sessionId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) => await _sessionStore.UpdateAsync(session, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default) => await _sessionStore.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default)
    {
        if (_sessionStore is IPagedSessionStore paged)
        {
            return await paged
                .GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct)
                .ConfigureAwait(false);
        }

        Result<IReadOnlyList<AgentMessage>> all = await _sessionStore
            .GetMessagesAsync(sessionId, ct)
            .ConfigureAwait(false);
        return all.Bind(messages => MessagePageSlicer.Slice(messages, limit, beforeMessageId));
    }

    /// <inheritdoc />
    public Task<Result<SessionPage>> ListSessionsPageAsync(
        SessionListQuery query,
        CancellationToken ct = default) =>
        _operations.ListSessionsPageAsync(query, ct);

    /// <inheritdoc />
    public Task<Result<SessionStatsInfo>> GetSessionStatsAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _operations.GetSessionStatsAsync(sessionId, ct);

    /// <inheritdoc />
    public Task<Result<SessionTreeResult>> GetSessionTreeAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _operations.GetSessionTreeAsync(sessionId, ct);

    /// <inheritdoc />
    public Task<Result<Session>> ForkSessionAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken ct = default) =>
        _operations.ForkSessionAsync(sessionId, messageId, ct);

    /// <inheritdoc />
    public Task<Result<int>> RewindSessionAsync(
        string sessionId,
        string messageId,
        CancellationToken ct = default) =>
        _operations.RewindSessionAsync(sessionId, messageId, ct);

    /// <inheritdoc />
    public Task<Result<Session>> RetitleSessionAsync(
        string sessionId,
        string title,
        CancellationToken ct = default) =>
        _operations.RetitleSessionAsync(sessionId, title, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<Session>>> SearchSessionsAsync(
        string query,
        int limit = 50,
        string? projectId = null,
        CancellationToken ct = default) =>
        _operations.SearchSessionsAsync(query, limit, projectId, ct);

    /// <inheritdoc />
    public Task<Result<SessionTranscriptResult>> GetTranscriptAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _operations.GetTranscriptAsync(sessionId, ct);

    // ── Providers ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default)
    {
        var agents = _agents.GetAllAgents();
        return Task.FromResult(Result.Success(agents));
    }

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default)
    {
        var ids = _providers.GetRegisteredProviderIds();
        return Task.FromResult(Result.Success(ids));
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(providerId))
        {
            return await _providers.GetAllModelsAsync(ct).ConfigureAwait(false);
        }

        // ROP boundary #101: shared TryCreate → GetClient preamble (same as RequestDispatcher).
        // #1558: the guard + `.Value` pair is one `Bind` link. The registry's
        // own error travels unchanged and the catalog read only happens for a
        // client that resolved. The continuation returns the TASK, not the
        // awaited value: `ConfiguredTaskAwaitable<T>` is not a `Task<T>`, so a
        // `.ConfigureAwait(false)` inside the lambda would not bind.
        return await _providers.ResolveClient(providerId)
            .Bind(client => client.GetModelsAsync(ct))
            .ConfigureAwait(false);
    }

    // ── Tools ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default)
    {
        var tools = _tools.GetAllTools();
        return Task.FromResult(Result.Success(tools));
    }

    // ── Interaction / settings / panel data ────────────────────────────────

    /// <inheritdoc />
    public Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply,
        CancellationToken ct = default) =>
        _broker is null
            ? HarborClientErrors.UnsupportedAsync<InteractionReplyResult>(nameof(RespondApprovalAsync))
            : _broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId, ct);

    /// <inheritdoc />
    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply,
        CancellationToken ct = default) =>
        _broker is null
            ? HarborClientErrors.UnsupportedAsync<InteractionReplyResult>(nameof(RespondQuestionAsync))
            : _broker.ReplyQuestionAsync(reply, InteractionBroker.LocalOwnerId, ct);

    /// <inheritdoc />
    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default) =>
        _operations.GetSettingsAsync(ct);

    /// <inheritdoc />
    public Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch,
        CancellationToken ct = default) =>
        _operations.UpdateSettingsAsync(patch, ct);

    /// <inheritdoc />
    public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default) =>
        _operations.GetAuthStatusAsync(ct);

    /// <inheritdoc />
    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId,
        string apiKey,
        CancellationToken ct = default) =>
        _operations.SetProviderApiKeyAsync(providerId, apiKey, ct);

    /// <inheritdoc />
    public Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId,
        CancellationToken ct = default) =>
        _operations.ClearProviderApiKeyAsync(providerId, ct);

    /// <inheritdoc />
    public Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId,
        CancellationToken ct = default) =>
        _operations.TestProviderAsync(providerId, ct);

    /// <inheritdoc />
    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default) =>
        _operations.QueryPanelDataAsync(query, ct);

    // ── Streaming events ───────────────────────────────────────────────────

    /// <inheritdoc />
    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default, ulong? sinceSequence = null)
    {
        // In-process bridging is live-only: the channel holds no history, so
        // sinceSequence (an IPC replay-ring cursor) is accepted for interface
        // parity and ignored here.

        // Each enumeration gets its own bounded queue fed by the shared bus
        // projection, so concurrent subscribers all observe the full stream
        // instead of competing for one channel.
        var channel = Channel.CreateBounded<HarborEvent>(new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        lock (_subscribersLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                channel.Writer.TryComplete();
            }
            else
            {
                _subscribers.Add(channel);
            }
        }

        // Ensure the TCS is created so callers awaiting SubscriptionReady
        // don't race with this method.
        var _ = SubscriptionReady;
        _subscriptionReady?.TrySetResult(true);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _eventBusCts.Token);
        try
        {
            await foreach (var evt in channel.Reader.ReadAllAsync(linked.Token).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
        finally
        {
            lock (_subscribersLock)
            {
                _subscribers.Remove(channel);
            }
            channel.Writer.TryComplete();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _brokerSubscription?.Dispose();
        _broker?.FailInteractionsForOwner(InteractionBroker.LocalOwnerId);
        _eventBusSubscription?.Dispose();
        _eventBusCts.Cancel();
        _eventBusCts.Dispose();

        Channel<HarborEvent>[] channels;
        lock (_subscribersLock)
        {
            channels = [.. _subscribers];
            _subscribers.Clear();
        }

        foreach (Channel<HarborEvent> channel in channels)
        {
            channel.Writer.TryComplete();
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    // ── Internal: AgentEvent → HarborEvent projection ──────────────────────
    //
    // #495: there is NO local projection left. The table lives in
    // AgentEventProjector (Harbor.Ipc.Abstractions) and is shared with the IPC
    // EventBroadcaster, so a new event case cannot be added here and forgotten
    // there. What stays host-local is `_projection` (the state the table reads)
    // and the loud failure path below.

    private ValueTask<bool> OnInteractionRequestedAsync(
        HarborEvent.InteractionRequested requested,
        string ownerClientId,
        CancellationToken ct)
    {
        if (!string.Equals(ownerClientId, InteractionBroker.LocalOwnerId, StringComparison.Ordinal))
        {
            return ValueTask.FromResult(false);
        }

        Channel<HarborEvent>[] subscribers;
        lock (_subscribersLock)
        {
            if (_subscribers.Count == 0)
            {
                return ValueTask.FromResult(false);
            }

            subscribers = [.. _subscribers];
        }

        bool delivered = false;
        for (int i = 0; i < subscribers.Length; i++)
        {
            if (subscribers[i].Writer.TryWrite(requested))
            {
                delivered = true;
            }
        }

        return ValueTask.FromResult(delivered);
    }

    private ValueTask OnEventBusEventAsync(AgentEvent evt, CancellationToken ct)
    {
        var projection = AgentEventProjector.Project(evt, _projection);
        if (projection.Outcome == EventProjectionOutcome.Unmapped)
        {
            ReportUnmappedEvent(evt);
            return ValueTask.CompletedTask;
        }

        if (projection.Event is not { } projected) return ValueTask.CompletedTask;

        Channel<HarborEvent>[] subscribers;
        lock (_subscribersLock)
        {
            if (_subscribers.Count == 0) return ValueTask.CompletedTask;
            subscribers = [.. _subscribers];
        }

        foreach (Channel<HarborEvent> subscriber in subscribers)
        {
            subscriber.Writer.TryWrite(projected);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    ///     Number of bus events the shared projector reported as
    ///     <see cref="EventProjectionOutcome.Unmapped" />. Always 0 in a healthy
    ///     build — the coverage test fails if a new <c>AgentEvent</c> subtype has no
    ///     case — and exposed so a host can be asserted on it in production too.
    /// </summary>
    public long UnmappedEventCount => Interlocked.Read(ref _unmappedEventCount);

    /// <summary>
    ///     #495: an event type the shared projector does not know. Logged at Error
    ///     and counted, so a new <c>AgentEvent</c> subtype can never vanish from the
    ///     stream without a trace.
    /// </summary>
    private void ReportUnmappedEvent(AgentEvent evt)
    {
        Interlocked.Increment(ref _unmappedEventCount);
        InProcessHarborClientLog.UnmappedEvent(_logger, evt.GetType().FullName);
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="InProcessHarborClient" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class InProcessHarborClientLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Agent started: session={SessionId} agent={Agent}")]
    public static partial void AgentStarted(ILogger logger, string sessionId, string agent);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "No AgentEvent -> HarborEvent mapping for {EventType}; event NOT delivered. Add a case to AgentEventProjector (Harbor.Ipc.Abstractions).")]
    public static partial void UnmappedEvent(ILogger logger, string? eventType);
}
