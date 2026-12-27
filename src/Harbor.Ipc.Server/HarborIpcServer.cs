using Harbor.Abstractions.Permissions;

namespace Harbor.Ipc;
/// <summary>
///     Harbor IPC server. Hosts the <see cref="MessagePackRpcServer" />,
///     which exposes the in-process <c>IAgent</c> / <c>ISessionStore</c> /
///     <c>IProviderRegistry</c> / <c>IToolRegistry</c> / <c>IEventBus</c>
///     to out-of-process <see cref="IHarborClient" /> instances via
///     MessagePack-over-pipe (Windows) or MessagePack-over-Unix-domain-socket
///     (Linux/Mac).
/// </summary>
/// <remarks>
///     <para>
///         <b>Lifecycle:</b>
///     </para>
///     <list type="number">
///         <item>Construct with the host's <see cref="IServiceProvider" /> and a pipe name.</item>
///         <item><see cref="StartAsync" /> — bind transport, start RPC server, subscribe to event bus.</item>
///         <item>Serve clients (multiple concurrent, thread-safe).</item>
///         <item><see cref="StopAsync" /> — drain in-flight requests, close transport, dispose broadcaster.</item>
///     </list>
///     <para>
///         <b>Single-use:</b> one instance serves one start/stop lifetime. A
///         failed <see cref="StartAsync" /> (e.g. endpoint already in use)
///         resets state and may be retried, but after a successful start the
///         transport and broadcaster are disposed on stop; construct a new
///         <see cref="HarborIpcServer" /> to start again.
///     </para>
/// </remarks>
public sealed class HarborIpcServer : IHarborServer
{
    private readonly EventBroadcaster _broadcaster;
    private readonly IDisposable? _brokerOwnerSubscription;
    private readonly IDisposable? _brokerPublisherSubscription;
    private readonly InteractionBroker? _interactions;
    private readonly ILoggerFactory _loggerFactory;
    private readonly MessagePackRpcServer _rpc;
    private readonly IIpcServerTransport _transport;
    private readonly SessionLeaseRegistry _leases;
    private int _disposed;
    private int _running;
    private int _stopped;

    /// <summary>
    ///     Construct a server backed by the host's service provider over a
    ///     named pipe (Windows) / Unix domain socket (Linux/Mac).
    /// </summary>
    /// <param name="serviceProvider">
    ///     The host's DI container (must expose IAgent, ISessionStore, IProviderRegistry,
    ///     IToolRegistry, IEventBus, IAgentRegistry). Resolved ONCE here at
    ///     construction (#63: composition-time wiring — the dispatcher itself
    ///     takes all deps via ctor, never resolves per request).
    /// </param>
    /// <param name="pipeName">Pipe name (Windows) or socket file basename (Unix). Defaults to <c>harbor-ipc</c>.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <param name="psk">
    ///     Optional pre-shared key. Null keeps the local UDS listener ungated
    ///     (default); a non-null key gates EVERY connection behind
    ///     PskAuthRequest.
    /// </param>
    public HarborIpcServer(IServiceProvider serviceProvider, string pipeName = "harbor-ipc", ILoggerFactory? loggerFactory = null, string? psk = null)
        : this(serviceProvider, new ServerPipeTransport(
                pipeName,
                (loggerFactory ?? LoggerFactory.Create(b => b.AddSimpleConsole())).CreateLogger<ServerPipeTransport>()),
            loggerFactory, psk)
    {
    }

    /// <summary>
    ///     Construct a server over an arbitrary transport — used for the
    ///     TCP/tailscale daemon listeners, which are always PSK-gated.
    /// </summary>
    public HarborIpcServer(
        IServiceProvider serviceProvider,
        IIpcServerTransport transport,
        ILoggerFactory? loggerFactory = null,
        string? psk = null)
    {
        _loggerFactory = loggerFactory ?? LoggerFactory.Create(b => b.AddSimpleConsole());
        _transport = transport;
        _leases = new SessionLeaseRegistry();
        _broadcaster = new EventBroadcaster(
            serviceProvider.GetRequiredService<IEventBus>(),
            _loggerFactory.CreateLogger<EventBroadcaster>(),
            _leases);
        _interactions = serviceProvider.GetService<InteractionBroker>();
        if (_interactions is not null)
        {
            _brokerOwnerSubscription = _interactions.AttachOwnerResolver(sessionId => _leases.GetOwner(sessionId));
            _brokerPublisherSubscription = _interactions.Subscribe(
                (requested, ownerClientId, ct) => _broadcaster.PublishInteractionAsync(requested, ownerClientId, ct));
        }

        var handlers = RequestHandlerRegistry.CreateDefault(
            serviceProvider.GetRequiredService<IAgent>(),
            serviceProvider.GetRequiredService<IAgentRegistry>(),
            serviceProvider.GetRequiredService<ISessionStore>(),
            serviceProvider.GetRequiredService<IProviderRegistry>(),
            serviceProvider.GetRequiredService<IToolRegistry>(),
            _broadcaster,
            _leases,
            // Nullable: minimal/test hosts may not register the coordinator —
            // AbortAgentRequest falls back to direct cancel there.
            serviceProvider.GetService<IApprovalCoordinator>(),
            // Optional shared operations; a host without the registration gets
            // the minimal fallback built by CreateDefault.
            serviceProvider.GetService<HarborDaemonOperations>(),
            // Optional interaction broker; absent keeps replies fail-closed and
            // omits the interactions capability.
            _interactions);

        // #485: RequestDispatcher's constructor checks this table against the
        // reflection census of the HarborRequest union and refuses to start if
        // a member has no handler — so a request type added without one fails
        // HERE, at startup, instead of answering clients with the string
        // "Unknown request type: X" at runtime.
        var dispatcher = new RequestDispatcher(
            handlers,
            _leases,
            _loggerFactory.CreateLogger<RequestDispatcher>(),
            _interactions);

        _rpc = new MessagePackRpcServer(
            _transport, dispatcher, _broadcaster,
            _loggerFactory.CreateLogger<MessagePackRpcServer>(), psk);
    }

    /// <inheritdoc />
    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <inheritdoc />
    public string Endpoint => _transport.Endpoint;

    /// <summary>Completes when the first client subscribes to event streaming.</summary>
    public Task SubscriptionReady => _broadcaster.SubscriptionReady;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _stopped) != 0 || Volatile.Read(ref _disposed) != 0)
        {
            throw new InvalidOperationException(
                "HarborIpcServer is single-use per instance; construct a new server after StopAsync/DisposeAsync.");
        }

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            throw new InvalidOperationException("Server is already running");
        }

        try
        {
            await _rpc.RunAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Failed bind/start must leave the instance retryable.
            Volatile.Write(ref _running, 0);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _running, 0) != 1) return;
        try
        {
            _interactions?.FailAllInteractions();
            await _rpc.StopAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _stopped, 1);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await StopAsync().ConfigureAwait(false);
        _interactions?.FailAllInteractions();
        _brokerPublisherSubscription?.Dispose();
        _brokerOwnerSubscription?.Dispose();
    }
}
