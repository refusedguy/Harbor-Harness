using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Lsp;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Hosting;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.Ipc;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Wave 8 thin attach client: minimal client composition, first-frame-first
///     startup, async connect/history replay, reconnect recovery, slash parity
///     and the explicit thick fallback.
/// </summary>
[NotInParallel]
public class ThinAttachTests
{
    private const int Cols = 100;
    private const int Rows = 30;

    [Test]
    public async Task BuildClient_ComposesMinimalHost_AndLeavesDaemonServicesAbsent()
    {
        Session session = ReplTestRig.MakeSession("thin-host", "Thin host");
        var fake = new ThinAttachFakeClient(session, []);
        await using ClientHost host = HostBuilder.BuildClient(fake, ["--log-level", "Warning"]);
        IServiceProvider services = host.Services;

        await Assert.That(services.GetService<IHarborClient>()).IsNotNull();
        await Assert.That(services.GetService<IConfigStore>()).IsNotNull();
        await Assert.That(services.GetService<AuthStore>()).IsNotNull();
        await Assert.That(services.GetService<IClientPreferencesStore>()).IsNotNull();
        await Assert.That(services.GetService<HarborClientHost>()).IsNotNull();
        await Assert.That(services.GetRequiredService<IHarborClient>()).IsTypeOf<ReconnectingHarborClient>();
        await Assert.That(services.GetRequiredService<HarborClientHost>().Client)
            .IsSameReferenceAs(services.GetRequiredService<IHarborClient>());
        await Assert.That(services.GetService<IEventBus>()).IsNotNull();
        await Assert.That(services.GetService<IApprovalCoordinator>()).IsNotNull();
        await Assert.That(services.GetService<ChatScreen>()).IsNotNull();
        await Assert.That(services.GetService<ScreenSession>()).IsNotNull();
        await Assert.That(services.GetService<TerminalInputSource>()).IsNotNull();
        await Assert.That(services.GetService<ChatScreenBridge>()).IsNotNull();

        await Assert.That(services.GetService<IProviderRegistry>()).IsNull();
        await Assert.That(services.GetService<IToolRegistry>()).IsNull();
        await Assert.That(services.GetService<IAgentRegistry>()).IsNull();
        await Assert.That(services.GetService<ISessionStore>()).IsNull();
        await Assert.That(services.GetService<IMcpRegistry>()).IsNull();
        await Assert.That(services.GetService<ILspService>()).IsNull();
        await Assert.That(services.GetService<IPanelRegistry>()).IsNull();
        await Assert.That(services.GetService<IPermissionService>()).IsNull();
        await Assert.That(services.GetService<IAgentLoop>()).IsNull();
        await Assert.That(services.GetService<IAgent>()).IsNull();
        await Assert.That(services.GetService<ICompactionService>()).IsNull();
        await Assert.That(services.GetService<Harbor.Hosting.PluginReloadService>()).IsNull();
    }

    [Test]
    public async Task Attach_PaintsFirstFrameBeforeConnect_ThenReplaysHistoryAndRecordsMetrics()
    {
        Session session = ReplTestRig.MakeSession("thin-history", "Thin history");
        AgentMessage[] history = [TestMessages.User("HISTORY-AFTER-CONNECT", sessionId: session.Id)];
        var client = new ThinAttachFakeClient(session, history, blockConnect: true);
        var (host, screen, stream, _) = await CreateThinHostAsync(client);
        await using ClientHost hostScope = host;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<int> runTask = AttachRunner.RunAsync(
            TextWriter.Null, TextWriter.Null, host.Services, new AttachOptions(session.Id, false), cts.Token);

        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(screen.Back).Contains("reconnecting", StringComparison.Ordinal),
            "connecting banner painted on the first frame",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(20));

        string firstFrame = ReplTestRig.Art(screen.Back);
        await Assert.That(firstFrame.Contains('▀') || firstFrame.Contains('▄') || firstFrame.Contains('█')).IsTrue();
        await Assert.That(firstFrame).Contains("reconnecting");
        await Assert.That(firstFrame).DoesNotContain("HISTORY-AFTER-CONNECT");
        await Assert.That(client.IsConnected).IsFalse();

        client.ReleaseConnect();
        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(screen.Back).Contains("HISTORY-AFTER-CONNECT", StringComparison.Ordinal),
            "history replayed after the daemon connected",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(20));

        await AsyncWaits.WaitForAsync(
            () => StartupProbe.GetAttachMetrics().Any(static m => m.Name == "first_data_frame_ms"),
            "first data frame metric recorded",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(20));

        IReadOnlyList<StartupProbe.AttachMetric> metrics = StartupProbe.GetAttachMetrics();
        foreach (string name in new[] { "ttfd_ms", "connect_ms", "history_load_ms", "first_data_frame_ms" })
        {
            await Assert.That(metrics.Any(m => m.Name == name)).IsTrue()
                .Because($"attach trace must record {name}");
        }

        await Assert.That(metrics.All(static m => m.Threads > 0)).IsTrue();

        stream.ReleaseEof();
        int exitCode = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task Attach_DaemonUnavailable_ShowsBanner_ThenReplaysHistoryWhenDaemonAppears()
    {
        Session session = ReplTestRig.MakeSession("thin-down", "Thin daemon down");
        AgentMessage[] history = [TestMessages.User("DAEMON-APPEARED-HISTORY", sessionId: session.Id)];
        var client = new ThinAttachFakeClient(session, history, failNextConnects: 1);
        var (host, screen, stream, _) = await CreateThinHostAsync(client);
        await using ClientHost hostScope = host;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<int> runTask = AttachRunner.RunAsync(
            TextWriter.Null, TextWriter.Null, host.Services, new AttachOptions(session.Id, false), cts.Token);

        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(screen.Back).Contains("reconnecting", StringComparison.Ordinal),
            "countdown banner shown while daemon is down",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(20));

        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(screen.Back).Contains("DAEMON-APPEARED-HISTORY", StringComparison.Ordinal),
            "history appears after the daemon comes up without restarting attach",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(50));

        await Assert.That(client.ConnectCalls).IsGreaterThanOrEqualTo(2);

        stream.ReleaseEof();
        int exitCode = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task AttachVerb_ExplicitNonIpcMode_PreservesThickInProcessFallback()
    {
        await Assert.That(AttachVerb.ResolveMode(null)).IsEqualTo(AttachVerb.AttachMode.ThinClient);
        await Assert.That(AttachVerb.ResolveMode("")).IsEqualTo(AttachVerb.AttachMode.ThinClient);
        await Assert.That(AttachVerb.ResolveMode("ipc-client")).IsEqualTo(AttachVerb.AttachMode.ThinClient);
        await Assert.That(AttachVerb.ResolveMode("inprocess")).IsEqualTo(AttachVerb.AttachMode.InProcessRepl);
        await Assert.That(AttachVerb.ResolveMode("ipc-server")).IsEqualTo(AttachVerb.AttachMode.InProcessRepl);
    }

    [Test]
    public async Task SlashCatalog_AndDispatcher_ExposeCopyExpandCollapse()
    {
        (string Id, string Alias)[] commands =
        [
            ("copy", "copy-last"),
            ("expand-all", "expand"),
            ("collapse-all", "collapse"),
        ];

        var configStore = new TestConfigStore();
        var agents = new FakeAgentRegistry();
        var dispatcher = new SlashCommandDispatcher(
            NullLogger<SlashCommandDispatcher>.Instance,
            new FakeToolRegistry(),
            new FakeSessionStore(),
            new OnboardingWizard(configStore, new AuthStore(configStore)),
            new PermissionService(agents, NullLogger<PermissionService>.Instance));
        IReadOnlyList<Harbor.Abstractions.Tui.ISlashCommand> advertised = dispatcher.GetRegisteredCommands();

        foreach ((string id, string alias) in commands)
        {
            SlashCommandDefinition? definition = SlashCommandCatalog.Find(id);
            await Assert.That(definition).IsNotNull();
            await Assert.That(definition!.Name).IsEqualTo(id);
            await Assert.That(definition.Aliases.Contains(alias)).IsTrue();
            await Assert.That(ChatCommands.Slash.Contains("/" + id)).IsTrue()
                .Because($"autocomplete must offer /{id} instead of reporting no matches");
            await Assert.That(advertised.Any(c => string.Equals(c.Name, id, StringComparison.Ordinal))).IsTrue();
        }
    }

    [Test]
    public async Task StartupProbe_FormatsAttachMetricWithFootprint()
    {
        var metric = new StartupProbe.AttachMetric(
            "ttfd_ms", 12.5,
            2 * 1024 * 1024,
            48 * 1024 * 1024,
            50 * 1024 * 1024,
            43,
            11);

        string line = StartupProbe.FormatAttachMetric(metric);

        await Assert.That(line).Contains("attach ttfd_ms=12.5");
        await Assert.That(line).Contains("rss_mb=48.0");
        await Assert.That(line).Contains("gc_mb=2.0");
        await Assert.That(line).Contains("threads=11");
    }

    private static Task<(ClientHost Host, ScreenSession Screen, GatedReadStream Stream, TerminalInputSource Input)> CreateThinHostAsync(
        ThinAttachFakeClient client)
    {
        var backend = new AsyncOnlyBackend();
        var writer = new AnsiWriter(backend, syncUpdates: true);
        var screen = new ScreenSession(writer, Cols, Rows, sizeSource: () => (Cols, Rows));
        var stream = new GatedReadStream();
        var input = new TerminalInputSource(
            stream,
            new TerminalInputSourceOptions { SizeProvider = () => (Cols, Rows) });
        var configStore = new TestConfigStore();
        ClientHost host = HostBuilder.BuildClient(client, [], services =>
        {
            services.AddSingleton<IConfigStore>(configStore);
            services.AddSingleton<AuthStore>(new AuthStore(configStore));
            services.AddSingleton<ITerminalBackend>(backend);
            services.AddSingleton(screen);
            services.AddSingleton(input);
            services.AddSingleton<ITerminalModeController>(new NullModeController());
        });
        return Task.FromResult((host, screen, stream, input));
    }

    private sealed class ThinAttachFakeClient : IHarborClient
    {
        private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
        private readonly Session _session;
        private readonly IReadOnlyList<AgentMessage> _history;
        private readonly TaskCompletionSource<bool>? _connectGate;
        private int _failuresRemaining;

        public ThinAttachFakeClient(
            Session session,
            IReadOnlyList<AgentMessage> history,
            int failNextConnects = 0,
            bool blockConnect = false)
        {
            _session = session;
            _history = history;
            _failuresRemaining = failNextConnects;
            _connectGate = blockConnect
                ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
        }

        public bool Connected { get; private set; }
        public bool IsConnected => Connected;
        public int ConnectCalls { get; private set; }
        public int BindCalls { get; private set; }
        public int SubscribeCalls { get; private set; }

        public void ReleaseConnect() => _connectGate?.TrySetResult(true);

        public async Task ConnectAsync(CancellationToken ct = default)
        {
            ConnectCalls++;
            if (_connectGate is not null)
            {
                await _connectGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            int remaining = Volatile.Read(ref _failuresRemaining);
            if (remaining > 0 && Interlocked.CompareExchange(ref _failuresRemaining, remaining - 1, remaining) == remaining)
            {
                throw new IOException("daemon is not running");
            }

            Connected = true;
        }

        public Task DisconnectAsync(CancellationToken ct = default)
        {
            Connected = false;
            return Task.CompletedTask;
        }

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
        {
            BindCalls++;
            return Task.FromResult(Result.Success());
        }

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<Session>> CreateSessionAsync(
            string dir, string agent, string provider, string model, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(_session));

        public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Session>>([_session]));

        public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            string.Equals(sessionId, _session.Id, StringComparison.Ordinal)
                ? Task.FromResult(Result.Success(_session))
                : Task.FromResult(Result.Failure<Session>($"Session '{sessionId}' not found."));

        public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
            string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(_history));

        public Task<Result<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>([]));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>([]));

        public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

        public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            SubscribeCalls++;
            await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct))
            {
                yield return evt;
            }
        }

        public ValueTask DisposeAsync()
        {
            Connected = false;
            return ValueTask.CompletedTask;
        }
    }
}
