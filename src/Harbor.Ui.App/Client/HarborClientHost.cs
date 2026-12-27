using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Renderer-neutral client host: owns the <see cref="IHarborClient" /> role
///     facade, connection lifecycle, one event subscription/resume cursor and
///     the controllers that project daemon events into
///     <see cref="HarborUiStore" /> and the renderer-facing event bus.
/// </summary>
/// <remarks>
///     Local <c>InProcessHarborClient</c> and remote
///     <c>IpcHarborClient</c>/<c>ReconnectingHarborClient</c> are wired through
///     the same host. The host implements <see cref="IEventBus" /> as the
///     renderer bridge; <see cref="PublishAsync" /> is a no-op because the bus is
///     fed solely by the client event stream.
/// </remarks>
public sealed class HarborClientHost : IEventBus, IDisposable, IAsyncDisposable
{
    private readonly IHarborClient _client;
    private readonly ILogger? _logger;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _lock = new();
    private readonly List<Func<AgentEvent, CancellationToken, ValueTask>> _subscribers = [];
    private readonly EventProjector _projector;
    private Task? _pump;
    private ulong? _sinceSequence;
    private bool _disposed;

    /// <summary>Construct the host over a client facade and optional store.</summary>
    public HarborClientHost(
        IHarborClient client,
        HarborUiStore? store = null,
        ILoggerFactory? loggerFactory = null,
        ulong? sinceSequence = null,
        Func<string, Maybe<IReadOnlyList<AgentMessage>>>? cachedHistory = null,
        Func<long>? historyGeneration = null,
        Func<string, CancellationToken, Task<IReadOnlyList<AgentMessage>>>? historyLoader = null,
        IFileTreeLoader? localFileTreeFallback = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _sinceSequence = sinceSequence;
        ILoggerFactory factory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = factory.CreateLogger<HarborClientHost>();
        Store = store ?? HarborAppReducer.CreateStore();
        Connection = new ConnectionController(client);
        Sessions = new SessionController(
            client,
            Store,
            cachedHistory,
            historyGeneration,
            factory.CreateLogger<SessionController>());
        Run = new RunController(client, Store, factory.CreateLogger<RunController>());
        Interactions = new InteractionController(client, factory.CreateLogger<InteractionController>());
        InteractionUi = new InteractionUiController(Store, Interactions);
        Queue = new QueueController(Run);
        CostAlerts = new CostAlertMonitor();
        PanelData = new PanelDataController(client, localFileTreeFallback);
        _projector = new EventProjector(
            historyLoader ?? Sessions.GetHistoryForAgentAsync,
            () => Sessions.ActiveSessionId,
            Sessions.RememberHistoryMessage,
            factory.CreateLogger<EventProjector>());
        Connection.Changed += OnConnectionChanged;
    }

    /// <summary>The underlying client facade (role composition root).</summary>
    public IHarborClient Client => _client;

    /// <summary>The single root UI store fed by projected events.</summary>
    public HarborUiStore Store { get; }

    /// <summary>Connection status, reconnect banner and edge notices.</summary>
    public ConnectionController Connection { get; }

    /// <summary>Run binding, prompt, steer and abort role.</summary>
    public RunController Run { get; }

    /// <summary>Session CRUD, paging, transcript and hydration role.</summary>
    public SessionController Sessions { get; }

    /// <summary>Pending approval/question queue and replies.</summary>
    public InteractionController Interactions { get; }

    /// <summary>Store projection and effect-dispatching controller for remote interactions.</summary>
    public InteractionUiController InteractionUi { get; }

    /// <summary>Queued prompt state and steering helper.</summary>
    public QueueController Queue { get; }

    /// <summary>Session-scoped cost-alert threshold state.</summary>
    public CostAlertMonitor CostAlerts { get; }

    /// <summary>Typed panel-data queries and demand-driven file-tree loads over the role.</summary>
    public PanelDataController PanelData { get; }

    /// <summary>Latest sequence observed by the transport, when tracked.</summary>
    public ulong? LastSequence => _client.LastSequence;

    /// <summary>Start the event subscription/pump once (idempotent).</summary>
    public void StartEventStream()
    {
        lock (_lock)
        {
            if (_disposed || _pump is not null)
            {
                return;
            }

            _pump = Task.Run(() => PumpAsync(_lifetime.Token));
        }
    }

    /// <summary>Open the connection and wait for the first successful dial.</summary>
    public Task ConnectWithRetryAsync(CancellationToken ct = default) => Connection.ConnectWithRetryAsync(ct);

    /// <summary>Create the effect runner wired to this host's run role.</summary>
    public HarborEffectHost CreateEffectHost(
        Func<string, Task>? slash = null,
        CancellationToken appCt = default,
        ILogger<HarborEffectHost>? logger = null,
        Func<string, Task>? activateSession = null,
        Func<Task>? openSession = null) =>
        new(
            this,
            Store,
            slash,
            appCt,
            logger,
            activateSession,
            openSession);

    /// <inheritdoc />
    public Task PublishAsync(AgentEvent @event, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_lock)
        {
            if (_disposed)
            {
                return NopDisposable.Instance;
            }

            _subscribers.Add(handler);
        }

        StartEventStream();
        return new Subscription(this, handler);
    }

    /// <inheritdoc />
    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
        where TEvent : AgentEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Subscribe((evt, ct) => evt is TEvent typed ? handler(typed, ct) : ValueTask.CompletedTask);
    }

    /// <inheritdoc />
    public IReadOnlyList<AgentEvent> GetScrollback(int maxEvents) => Array.Empty<AgentEvent>();

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _subscribers.Clear();
        }

        Connection.Changed -= OnConnectionChanged;
        InteractionUi.Dispose();
        PanelData.Dispose();
        Connection.Dispose();
        _lifetime.Cancel();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task? pump;
        lock (_lock)
        {
            pump = _pump;
        }

        Dispose();
        if (pump is not null)
        {
            try
            {
                await pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _lifetime.Dispose();
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            await foreach (HarborEvent evt in _client
                .SubscribeToEventsAsync(ct, _sinceSequence)
                .ConfigureAwait(false))
            {
                if (_client.LastSequence is { } sequence)
                {
                    _sinceSequence = sequence;
                }

                await ProcessEventAsync(evt, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.EventPumpStopped(_logger, ex);
            }
        }
    }

    private async Task ProcessEventAsync(HarborEvent evt, CancellationToken ct)
    {
        HarborEventProjection projection = await _projector.ProjectAsync(evt, ct).ConfigureAwait(false);
        if (projection.Interaction is { } interaction)
        {
            Interactions.Handle(interaction);
            return;
        }

        if (projection.AgentEvent is not { } agentEvent)
        {
            return;
        }

        _ = Store.Dispatch(new HarborAppMsg.Agent(agentEvent));

        Func<AgentEvent, CancellationToken, ValueTask>[] snapshot;
        lock (_lock)
        {
            if (_subscribers.Count == 0)
            {
                return;
            }

            snapshot = [.. _subscribers];
        }

        foreach (Func<AgentEvent, CancellationToken, ValueTask> handler in snapshot)
        {
            try
            {
                await handler(agentEvent, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_logger is not null)
                {
                    HarborClientHostLog.SubscriberFailed(_logger, ex);
                }
            }
        }
    }

    private void OnConnectionChanged(object? sender, EventArgs e) =>
        Sessions.InvalidateHistoryCache();

    private void Unsubscribe(Func<AgentEvent, CancellationToken, ValueTask> handler)
    {
        lock (_lock)
        {
            _subscribers.Remove(handler);
        }
    }

    private sealed class Subscription(HarborClientHost owner, Func<AgentEvent, CancellationToken, ValueTask> handler)
        : IDisposable
    {
        public void Dispose() => owner.Unsubscribe(handler);
    }

    private sealed class NopDisposable : IDisposable
    {
        public static NopDisposable Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
