using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using Harbor.Ui.App.State;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Test bridge from legacy REPL collaborators (agent, session store, event
///     bus, registries) onto the <see cref="IHarborClient" /> roles the host now
///     consumes.
/// </summary>
internal sealed class TestHarborClient : IHarborClient
{
    private readonly IAgent _agent;
    private readonly ISessionStore _store;
    private readonly IEventBus _bus;
    private readonly IConfigStore _config;
    private readonly AuthStore _auth;
    private readonly IProviderRegistry _providers;
    private readonly IAgentRegistry _agents;
    private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
    private readonly ProjectionState _projection = new();
    private readonly IHarborSettingsClient? _settings;
    private volatile bool _subscribed;
    private int _pendingEvents;
    internal int PublishedCount;
    internal int YieldedCount;
    internal int BuiltCount;

    public TestHarborClient(
        IAgent agent,
        ISessionStore store,
        IEventBus bus,
        IConfigStore config,
        AuthStore auth,
        IProviderRegistry providers,
        IAgentRegistry agents,
        IHarborSettingsClient? settings = null)
    {
        _agent = agent;
        _store = store;
        _bus = bus;
        _config = config;
        _auth = auth;
        _providers = providers;
        _agents = agents;
        _settings = settings;
        _ = bus.Subscribe((evt, _) =>
        {
            Interlocked.Increment(ref BuiltCount);
            EventProjection projection = AgentEventProjector.Project(evt, _projection);
            if (projection.IsEmitted && projection.Event is not null)
            {
                Interlocked.Increment(ref PublishedCount);
                Interlocked.Increment(ref _pendingEvents);
                _events.Writer.TryWrite(projection.Event);
            }

            return ValueTask.CompletedTask;
        });
    }

    public bool IsConnected => true;

    public ConnectionStatus ConnectionState => ConnectionStatus.Connected;

    public event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged;

    public DaemonHandshakeInfo? Handshake => null;

    public ulong? LastSequence => null;

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task ConnectWithRetryAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
        Task.FromResult(Result.Success());

    public Task<Result> AbortAgentAsync(CancellationToken ct = default)
    {
        _agent.RequestAbort();
        return Task.FromResult(Result.Success());
    }

    public async Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
    {
        Result result = await _agent.PromptAsync(prompt, ct).ConfigureAwait(false);
        await WaitForEventsProcessedAsync(ct).ConfigureAwait(false);
        return result;
    }

    public async Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
    {
        Result result = await _agent.PromptAsync(prompt, ct).ConfigureAwait(false);
        await WaitForEventsProcessedAsync(ct).ConfigureAwait(false);
        return result;
    }

    private async Task WaitForEventsProcessedAsync(CancellationToken ct)
    {
        for (int i = 0; i < 2000 && Volatile.Read(ref _pendingEvents) > 0; i++)
        {
            await Task.Delay(1, ct).ConfigureAwait(false);
        }
    }

    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId, string? agentName = null, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new SessionBinding(sessionId, agentName ?? "code", "m1", "openai")));

    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default)
    {
        _agent.Steer(new UserMessage(Guid.NewGuid().ToString("N"), sessionId, DateTimeOffset.UtcNow, message, "code", "m1"));
        return Task.FromResult(Result.Success());
    }

    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default)
    {
        _agent.RequestAbort();
        return Task.FromResult(Result.Success());
    }

    public Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default) =>
        _store.CreateAsync(dir, agent, provider, model, ct);

    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
        _store.ListAsync(ct: ct);

    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
        _store.GetAsync(sessionId, ct);

    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        _store.DeleteAsync(sessionId, ct);

    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
        _store.UpdateAsync(session, ct);

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) =>
        _store.GetMessagesAsync(sessionId, ct);

    public async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId, int limit, string? beforeMessageId = null, CancellationToken ct = default)
    {
        if (_store is IPagedSessionStore paged)
        {
            return await paged.GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct).ConfigureAwait(false);
        }

        Result<IReadOnlyList<AgentMessage>> all = await _store.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
        return all.Bind(messages => MessagePageSlicer.Slice(messages, limit, beforeMessageId));
    }

    public Task<Result<SessionTranscriptResult>> GetTranscriptAsync(string sessionId, CancellationToken ct = default) =>
        _store.GetMessagesAsync(sessionId, ct).Map(messages =>
            new SessionTranscriptResult(messages, 0, false, []));

    public Task<Result<int>> RewindSessionAsync(string sessionId, string messageId, CancellationToken ct = default) =>
        _store.RewindMessagesAfterAsync(sessionId, messageId, ct);

    public async Task<Result<Session>> RetitleSessionAsync(string sessionId, string title, CancellationToken ct = default)
    {
        Result<Session> loaded = await _store.GetAsync(sessionId, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded;
        }

        Session updated = loaded.Value with { Title = title };
        Result saved = await _store.UpdateAsync(updated, ct).ConfigureAwait(false);
        return saved.IsSuccess ? Result.Success(updated) : saved.ConvertFailure<Session>();
    }

    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<AgentDefinition>>(_agents.GetAllAgents()));

    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>(_providers.GetRegisteredProviderIds()));

    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(string? providerId = null, CancellationToken ct = default) =>
        providerId is null
            ? _providers.GetAllModelsAsync(ct)
            : _providers.GetModelsCachedAsync(ProviderId.Create(providerId), ct);

    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

    public Task<Result<InteractionReplyResult>> RespondApprovalAsync(ApprovalReply reply, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new InteractionReplyResult(InteractionReplyOutcomes.Accepted)));

    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(QuestionReply reply, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new InteractionReplyResult(InteractionReplyOutcomes.Accepted)));

    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default) =>
        _settings is not null
            ? _settings.GetSettingsAsync(ct)
            : Task.FromResult(Result.Success(new HarborSettings("openai", "m1", "code", true, "memory")));

    public Task<Result<HarborSettings>> UpdateSettingsAsync(HarborSettingsPatch patch, CancellationToken ct = default) =>
        _settings is not null
            ? _settings.UpdateSettingsAsync(patch, ct)
            : Task.FromResult(Result.Success(new HarborSettings("openai", "m1", "code", true, "memory")));

    public async Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default)
    {
        if (_settings is not null)
        {
            return await _settings.GetAuthStatusAsync(ct).ConfigureAwait(false);
        }

        IReadOnlyDictionary<string, bool> keys = new Dictionary<string, bool>();
        var listed = await _auth.ListApiKeysAsync(ct).ConfigureAwait(false);
        if (listed.IsSuccess)
        {
            keys = listed.Value;
        }

        var providers = new List<ProviderAuthStatusInfo>();
        foreach (ProviderId provider in _providers.GetRegisteredProviderIds())
        {
            bool configured = keys.TryGetValue(provider.Value, out bool present) && present;
            providers.Add(new ProviderAuthStatusInfo(provider.Value, configured, configured ? "sk-••••masked" : null, 0, "config"));
        }

        return Result.Success(new AuthStatusSnapshot(providers));
    }

    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId, string apiKey, CancellationToken ct = default) =>
        _settings is not null
            ? _settings.SetProviderApiKeyAsync(providerId, apiKey, ct)
            : HarborClientErrors.UnsupportedAsync<ProviderAuthStatusInfo>(nameof(SetProviderApiKeyAsync));

    public Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId, CancellationToken ct = default) =>
        _settings is not null
            ? _settings.ClearProviderApiKeyAsync(providerId, ct)
            : HarborClientErrors.UnsupportedAsync<ProviderAuthStatusInfo>(nameof(ClearProviderApiKeyAsync));

    public Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId, CancellationToken ct = default) =>
        _settings is not null
            ? _settings.TestProviderAsync(providerId, ct)
            : HarborClientErrors.UnsupportedAsync<ProviderTestResult>(nameof(TestProviderAsync));

    public Task<Result<PanelDataResult>> QueryPanelDataAsync(PanelDataQuery query, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new PanelDataResult((int)query.Kind, "{}")));

    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default,
        ulong? sinceSequence = null)
    {
        _subscribed = true;
        await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            Interlocked.Increment(ref YieldedCount);
            yield return evt;
            if (Volatile.Read(ref _pendingEvents) > 0)
            {
                Interlocked.Decrement(ref _pendingEvents);
            }
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal static class TestHarborClientHost
{
    internal static Harbor.Ui.App.Client.HarborClientHost Create(
        IAgent agent,
        ISessionStore store,
        IEventBus bus,
        IConfigStore config,
        AuthStore auth,
        IProviderRegistry providers,
        IAgentRegistry agents,
        IHarborSettingsClient? settings = null,
        HarborUiStore? sharedStore = null)
    {
        var client = new TestHarborClient(agent, store, bus, config, auth, providers, agents, settings);
        var host = new Harbor.Ui.App.Client.HarborClientHost(client, sharedStore);
        host.Sessions.MarkReady();
        return host;
    }
}

internal static class TestReplHostParts
{
    internal sealed record Parts(
        Harbor.Ui.App.Client.HarborClientHost Host,
        Harbor.Tui.CellForge.Host.ReplHostPorts Ports);

    internal static Parts Build(
        IAgent agent,
        ISessionStore store,
        IEventBus bus,
        IConfigStore config,
        AuthStore auth,
        IProviderRegistry providers,
        IAgentRegistry agents,
        SlashCommandDispatcher slashes,
        Microsoft.Extensions.Logging.ILogger logger,
        Harbor.Abstractions.Providers.IProviderHealthCheck? healthCheck = null,
        Harbor.Ui.App.Panels.IPanelDataGateway? panelData = null,
        Harbor.Ui.Framework.Diagnostics.IDiagnosticsPanel? diagnostics = null,
        Harbor.Ui.App.Panels.IPanelSessionGateway? panelSessions = null,
        Harbor.Ui.App.Panels.IPanelRegistry? panelRegistry = null,
        Harbor.App.Cli.Update.UpdateService? updateService = null,
        Harbor.Ui.App.Client.HarborClientHost? clientHost = null,
        bool isAttach = false,
        Harbor.Abstractions.Models.Session? session = null,
        Harbor.Abstractions.Agents.AgentDefinition? agentDefinition = null)
    {
        bool attach = isAttach || clientHost is not null;
        IHarborSettingsClient settings = new StoreBackedSettingsClient(config, auth, healthCheck);
        Harbor.Ui.App.Client.HarborClientHost host = clientHost
            ?? TestHarborClientHost.Create(agent, store, bus, config, auth, providers, agents, settings);
        host.Sessions.MarkReady();
        if (session is not null && agentDefinition is not null)
        {
            host.Run.SetActiveSession(session, agentDefinition);
            host.Sessions.SetActiveSession(session);
        }

        Harbor.Tui.CellForge.Host.ReplHostPorts ports = new CliReplHostPortsFactory(
            host,
            config,
            auth,
            providers,
            agents,
            agent,
            slashes,
            logger,
            healthCheck,
            null,
            null,
            null,
            null,
            panelRegistry,
            panelData,
            panelSessions,
            host.Client,
            diagnostics,
            updateService,
            isAttach: attach,
            agentRunningProbe: () => agent.IsRunning(),
            legacyAgentBind: (session, agentDef) => agent.Initialize(session, agentDef)).Create();
        return new Parts(host, ports);
    }
}

internal sealed class TestUpdatePort : Harbor.Tui.CellForge.Host.IReplUpdatePort
{
    internal static TestUpdatePort Inert { get; } = new();

    public Harbor.Tui.CellForge.Host.ReplUpdateSnapshot Snapshot { get; } = new(
        Harbor.Tui.CellForge.Host.ReplUpdatePhase.Disabled, string.Empty, string.Empty, false, null, null, null, null, 0);

    public Harbor.Tui.CellForge.Host.ReplUpdateInfo Info { get; } = new(
        "Harbor", "0.0.0", "Harbor Contributors", "MIT", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

    public bool IsInert => true;

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public void StartAutomaticCheck()
    {
    }

    public Task CheckNowAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> ApplyAvailableAsync(CancellationToken ct = default) => Task.FromResult(false);
}
