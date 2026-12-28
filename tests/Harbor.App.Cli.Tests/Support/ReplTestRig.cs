using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Repl;
using Harbor.Ipc;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.Registries.Agents;
using Harbor.Registries.Events;
using Harbor.Registries.Providers;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Microsoft.Extensions.Logging.Abstractions;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Shared deterministic rig for REPL UX tests (attach history, reconnect
///     status, session reset, abort gestures). It wires the real runner over a
///     scripted screen/backend so tests observe painted frames and store state.
/// </summary>
internal sealed class ReplTestRig : IDisposable
{
    internal const int Cols = 100;
    internal const int Rows = 30;

    private readonly IEventBus _bus;

    internal static ReplTestRig CreateWithUpdateService(
        Harbor.App.Cli.Update.UpdateService updateService,
        int cols = Cols,
        int rows = Rows,
        ShellChromeConfig? shell = null) =>
        Create(cols: cols, rows: rows, shell: shell, updateService: updateService);

    private ReplTestRig(
        IEventBus bus,
        Session sessionModel,
        AgentDefinition agentDef,
        IAgent agent,
        IConfigStore configStore,
        IProviderRegistry providerRegistry,
        IAgentRegistry agentRegistry,
        AsyncOnlyBackend backend,
        ScreenSession screenSession,
        ComposerController composer,
        StatusViewModel status,
        ChatScreen screen,
        ChatScreenBridge bridge,
        TerminalInputSource input,
        ISessionStore? sessionStore,
        Harbor.App.Cli.Update.UpdateService? updateService,
        Harbor.Ui.App.Panels.IPanelDataGateway? panelData = null,
        Harbor.Ui.Framework.Diagnostics.IDiagnosticsPanel? diagnostics = null,
        Harbor.Ui.App.Panels.IPanelSessionGateway? panelSessions = null,
        Harbor.Ui.App.Panels.IPanelRegistry? panelRegistry = null,
        IProviderHealthCheck? healthCheck = null,
        Harbor.Ui.App.Client.HarborClientHost? clientHost = null)
    {
        _bus = bus;
        ClientHost = clientHost;
        SessionStore = sessionStore;
        SessionModel = sessionModel;
        AgentDef = agentDef;
        Agent = agent;
        ConfigStore = configStore;
        ProviderRegistry = providerRegistry;
        AgentRegistry = agentRegistry;
        Backend = backend;
        ScreenSession = screenSession;
        Composer = composer;
        Status = status;
        Screen = screen;
        Bridge = bridge;
        Input = input;

        var slashes = new SlashCommandDispatcher(
                NullLogger<SlashCommandDispatcher>.Instance,
                new FakeToolRegistry(),
                SessionStore ?? new FakeSessionStore(sessionModel),
                new OnboardingWizard(configStore, new AuthStore(configStore)),
                new PermissionService(agentRegistry, NullLogger<PermissionService>.Instance));

        var authStore = new AuthStore(configStore);
        ISessionStore effectiveStore = SessionStore ?? new FakeSessionStore(sessionModel);
        bool attach = clientHost is not null;
        IHarborSettingsClient settings = new StoreBackedSettingsClient(configStore, authStore, healthCheck);
        Harbor.Ui.App.Client.HarborClientHost host = clientHost
            ?? TestHarborClientHost.Create(
                agent, effectiveStore, bus, configStore, authStore, providerRegistry, agentRegistry, settings, composer.StateController.Store);
        host.Sessions.MarkReady();
        host.Run.SetActiveSession(sessionModel, agentDef);
        host.Sessions.SetActiveSession(sessionModel);
        Harbor.Tui.CellForge.Host.ReplHostPorts ports = new CliReplHostPortsFactory(
            host,
            configStore,
            authStore,
            providerRegistry,
            agentRegistry,
            agent,
            slashes,
            NullLogger<CellForgeReplRunner>.Instance,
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
            legacyAgentBind: (session, definition) => agent.Initialize(session, definition)).Create();
        Runner = new CellForgeReplRunner(
            ports,
            new CellForgeScreens(
                screenSession,
                screen,
                bridge,
                input,
                backend,
                new ApprovalCoordinator(NullLogger<ApprovalCoordinator>.Instance)),
            sessionModel,
            new NullModeController(),
            Composer.StateController.Store);
        Runner.WelcomeController.SetTransitionEnabled(false);
        agent.Initialize(sessionModel, agentDef);
    }

    public Session SessionModel { get; }
    public AgentDefinition AgentDef { get; }
    public IAgent Agent { get; }
    public TestReplAgent? TestAgent => Agent as TestReplAgent;
    public IConfigStore ConfigStore { get; }
    public IProviderRegistry ProviderRegistry { get; }
    public IAgentRegistry AgentRegistry { get; }
    public AsyncOnlyBackend Backend { get; }
    public ScreenSession ScreenSession { get; }
    public ComposerController Composer { get; }
    public StatusViewModel Status { get; }
    public ChatScreen Screen { get; }
    public ChatScreenBridge Bridge { get; }
    public TerminalInputSource Input { get; }
    public ISessionStore? SessionStore { get; }
    public Harbor.Ui.App.Client.HarborClientHost? ClientHost { get; }
    public CellForgeReplRunner Runner { get; }

    internal static Session MakeSession(string id, string title, string agent = "code", string model = "test-model", string provider = "test") =>
        new(
            id,
            "proj",
            Directory.GetCurrentDirectory(),
            title,
            agent,
            model,
            provider,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            SessionMetadata.Empty);

    internal static ReplTestRig Create(
        Stream? inputStream = null,
        ISessionStore? sessionStore = null,
        Session? session = null,
        IEventBus? eventBus = null,
        IAgent? agent = null,
        int cols = Cols,
        int rows = Rows,
        IConfigStore? configStore = null,
        IProviderRegistry? providerRegistry = null,
        IAgentRegistry? agentRegistry = null,
        ShellChromeConfig? shell = null,
        Harbor.App.Cli.Update.UpdateService? updateService = null,
        Harbor.Ui.App.Panels.IPanelDataGateway? panelData = null,
        Harbor.Ui.Framework.Diagnostics.IDiagnosticsPanel? diagnostics = null,
        Harbor.Ui.App.Panels.IPanelSessionGateway? panelSessions = null,
        Harbor.Ui.App.Panels.IPanelRegistry? panelRegistry = null,
        IProviderHealthCheck? healthCheck = null,
        Harbor.Ui.App.Client.HarborClientHost? clientHost = null)
    {
        Session sessionModel = session ?? MakeSession("rig-session", "Rig session");
        AgentDefinition agentDef = TestAgents.AllowAll(sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent);
        IAgent resolvedAgent = agent ?? new TestReplAgent();
        IConfigStore resolvedConfigStore = configStore ?? new TestConfigStore();
        IAgentRegistry resolvedAgentRegistry = agentRegistry ?? new FakeAgentRegistry(agentDef);
        IProviderRegistry resolvedProviderRegistry = providerRegistry ?? new FakeProviderRegistry(new ScriptedLlmClient());
        var backend = new AsyncOnlyBackend();
        var writer = new AnsiWriter(backend, syncUpdates: true);
        var screenSession = new ScreenSession(writer, cols, rows, sizeSource: () => (cols, rows));
        // ADR-088 S7: composer and runner share one store so the Composer slice,
        // queue, history and vim state are observable through the runner store.
        HarborUiStore sharedStore = clientHost?.Store ?? HarborAppReducer.CreateStore();
        var composer = new ComposerController(sharedStore);
        var status = new StatusViewModel { Model = $"{sessionModel.ProviderId}/{sessionModel.Model}" };
        ChatScreen screen = ChatScreen.Build(composer, status, shell: shell);
        screen.Timeline.Timeline.DisableEntranceFx();
        IEventBus bus = eventBus ?? new InMemoryEventBus();
        var bridge = new ChatScreenBridge(bus, screen.Timeline, status, autoSubscribe: false);
        var input = new TerminalInputSource(
            inputStream ?? new MemoryStream(Encoding.UTF8.GetBytes(string.Empty)),
            new TerminalInputSourceOptions { SizeProvider = () => (cols, rows) });

        var rig = new ReplTestRig(
            bus,
            sessionModel,
            agentDef,
            resolvedAgent,
            resolvedConfigStore,
            resolvedProviderRegistry,
            resolvedAgentRegistry,
            backend,
            screenSession,
            composer,
            status,
            screen,
            bridge,
            input,
            sessionStore,
            updateService,
            panelData,
            diagnostics,
            panelSessions,
            panelRegistry,
            healthCheck,
            clientHost);
        rig.Agent.Initialize(rig.SessionModel, rig.AgentDef);
        return rig;
    }

    internal static string Art(Harbor.Tui.CellForge.Rendering.ScreenBuffer buffer)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                var cell = buffer.Get(x, y);
                if (cell.Width == Harbor.Tui.CellForge.Rendering.Cell.WSkip)
                {
                    continue;
                }

                sb.Append(cell.Rune is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFFFD
                          && !char.IsSurrogate((char)cell.Rune)
                    ? (char)cell.Rune
                    : '?');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        Bridge.Dispose();
        Input.Dispose();
        if (_bus is IDisposable disposable)
        {
            disposable.Dispose();
        }

        Agent.Dispose();
    }
}

internal sealed class TestReplAgent : IAgent
{
    private CancellationTokenSource _abortSource = new();
    private AgentState? _state;

    public int AbortRequests { get; private set; }
    public int ResetAbortCalls { get; private set; }
    public int PromptCalls { get; private set; }

    public Maybe<AgentState> State => _state is { } bound ? Maybe.From(bound) : Maybe<AgentState>.None;

    public CancellationToken AbortToken => _abortSource.Token;

    public void Initialize(Session session, AgentDefinition agent) => _state = AgentState.Idle(session.Id, agent);

    public void SetRunning(bool running)
    {
        if (_state is { } state)
        {
            _state = state with { IsRunning = running };
        }
    }

    public void RequestAbort()
    {
        AbortRequests++;
        _abortSource.Cancel();
    }

    public void ResetAbortSource()
    {
        ResetAbortCalls++;
        if (_abortSource.IsCancellationRequested)
        {
            _abortSource.Dispose();
            _abortSource = new CancellationTokenSource();
        }
    }

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener) => new Nop();

    public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default) => PromptAsync(message.Content, ct);

    public Task<Result> PromptAsync(string text, CancellationToken ct = default)
    {
        PromptCalls++;
        return Task.FromResult(Result.Success());
    }

    public Task WaitForIdleAsync(CancellationToken ct = default) => Task.CompletedTask;

    public void Steer(AgentMessage message)
    {
    }

    public void Dispose() => _abortSource.Dispose();

    private sealed class Nop : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal sealed class TestConfigStore : IConfigStore
{
    public HarborConfig Current { get; set; } = CreateDefault();

    private static HarborConfig CreateDefault()
    {
        HarborConfig config = HarborConfig.Default;
        config.Onboarded = true;
        return config;
    }

    public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Current));

    public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default) =>
        Task.FromResult(Result.Success());

    public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default) =>
        Task.FromResult(Result.Success());

    public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<string>("not available in test rig"));
}

internal sealed class GatedReadStream : Stream
{
    private readonly byte[] _prefix;
    private readonly SemaphoreSlim _eofGate = new(0, 1);
    private int _offset;

    public GatedReadStream(string prefix = "") => _prefix = Encoding.UTF8.GetBytes(prefix);

    public void ReleaseEof() => _eofGate.Release();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int remaining = _prefix.Length - _offset;
        if (remaining > 0)
        {
            int copied = Math.Min(remaining, buffer.Length);
            _prefix.AsMemory(_offset, copied).CopyTo(buffer);
            _offset += copied;
            return copied;
        }

        await _eofGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _eofGate.Dispose();
        }

        base.Dispose(disposing);
    }
}
