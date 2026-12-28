using System.Text;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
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
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Widgets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Focused tests for <c>harbor attach</c>: option parsing, connection and
///     auth failures, session resolution, reconnect, and the CellForge REPL
///     running against the IPC client seam.
/// </summary>
public class AttachTests
{
    private const int Cols = 80;
    private const int Rows = 24;

    [Test]
    public async Task AttachOptions_Parse_SessionAndHelp()
    {
        bool ok = AttachOptions.TryParse(["--session", "abc123"], out AttachOptions? options, out string? error);
        await Assert.That(ok).IsTrue();
        await Assert.That(error is null).IsTrue();
        await Assert.That(options!.SessionId == "abc123").IsTrue();
        await Assert.That(options.ShowHelp).IsFalse();

        ok = AttachOptions.TryParse(["--help"], out options, out _);
        await Assert.That(ok).IsTrue();
        await Assert.That(options!.ShowHelp).IsTrue();

        ok = AttachOptions.TryParse(["--new"], out options, out error);
        await Assert.That(ok).IsTrue();
        await Assert.That(options!.NewSession).IsTrue();
        await Assert.That(options.SessionId is null).IsTrue();
    }

    [Test]
    public async Task AttachOptions_Parse_SessionAndNewConflict()
    {
        bool ok = AttachOptions.TryParse(["--session", "abc123", "--new"], out _, out string? error);

        await Assert.That(ok).IsFalse();
        await Assert.That(error!.Contains("--new")).IsTrue();
    }

    [Test]
    public async Task AttachOptions_Parse_UnknownFlagFails()
    {
        bool ok = AttachOptions.TryParse(["--bogus"], out _, out string? error);
        await Assert.That(ok).IsFalse();
        await Assert.That(error!.Contains("--bogus")).IsTrue();
    }

    [Test]
    public async Task AttachRunner_ApplyModelOverride_UsesHarborModelAndRejectsInvalid()
    {
        HarborConfig config = HarborConfig.Default;
        Result applied = AttachRunner.ApplyModelOverride(
            config, "openrouter/deepseek/deepseek-v4.1-flash-1214", NullLogger.Instance);
        await Assert.That(applied.IsSuccess).IsTrue();
        await Assert.That(config.EffectiveModel)
            .IsEqualTo("openrouter/deepseek/deepseek-v4.1-flash-1214");

        Result rejected = AttachRunner.ApplyModelOverride(config, "not-a-model-ref", NullLogger.Instance);
        await Assert.That(rejected.IsFailure).IsTrue();
    }

    [Test]
    public async Task AttachRunner_ConnectAsync_AuthFailure_ReportsAuthenticationFailure()
    {
        var client = new FakeClient
        {
            ConnectFailure = new IOException("PSK authentication failed: PSK_AUTH_FAILED"),
        };
        var error = new StringWriter();

        bool connected = await AttachRunner.ConnectAsync(error, client);

        await Assert.That(connected).IsFalse();
        await Assert.That(error.ToString()).Contains("authentication failed");
        await Assert.That(error.ToString()).Contains("PSK_AUTH_FAILED");
    }

    [Test]
    public async Task AttachRunner_ConnectAsync_NotConnected_ReportsDaemonHint()
    {
        var client = new FakeClient { Connected = false };
        var error = new StringWriter();

        bool connected = await AttachRunner.ConnectAsync(error, client);

        await Assert.That(connected).IsFalse();
        await Assert.That(error.ToString()).Contains("harbor serve");
    }

    [Test]
    public async Task AttachRunner_ResolveSessionAsync_ExistingSession_ReturnsIt()
    {
        Session session = Session.Create("/tmp", "code", "ollama", "test-model");
        var client = new FakeClient { Sessions = [session] };

        Result<Session> result = await AttachRunner.ResolveSessionAsync(
            client, session.Id, "/tmp", "code", "ollama", "test-model");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Id).IsEqualTo(session.Id);
        await Assert.That(client.Created).IsEmpty();
    }

    [Test]
    public async Task AttachRunner_ResolveSessionAsync_MissingSession_Fails()
    {
        var client = new FakeClient();

        Result<Session> result = await AttachRunner.ResolveSessionAsync(
            client, "missing", "/tmp", "code", "ollama", "test-model");

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("not found");
    }

    [Test]
    public async Task AttachRunner_ResolveSessionAsync_NoSession_CreatesNew()
    {
        var client = new FakeClient();

        Result<Session> result = await AttachRunner.ResolveSessionAsync(
            client, null, "/tmp/work", "code", "ollama", "test-model");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Created.Count).IsEqualTo(1);
        await Assert.That(client.Created[0]).IsEqualTo(("/tmp/work", "code", "ollama", "test-model"));
    }

    [Test]
    public async Task AttachRunner_ResolveSessionAsync_NoSession_ResumesMostRecentForDirectory()
    {
        Session older = Session.Create("/tmp/work", "code", "ollama", "test-model") with
        {
            Id = "older",
            UpdatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        };
        Session newer = older with
        {
            Id = "newer",
            UpdatedAt = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
        };
        Session otherDir = older with
        {
            Id = "other-dir",
            Directory = "/tmp/elsewhere",
            UpdatedAt = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
        };
        Session subagent = older with
        {
            Id = "subagent",
            Kind = SessionKind.Subagent,
            UpdatedAt = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero),
        };
        var client = new FakeClient { Sessions = [older, otherDir, subagent, newer] };

        Result<Session> result = await AttachRunner.ResolveSessionAsync(
            client, null, "/tmp/work/", "code", "ollama", "test-model");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Id).IsEqualTo("newer");
        await Assert.That(client.Created).IsEmpty();
    }

    [Test]
    public async Task AttachRunner_ResolveSessionAsync_NewSession_StartsFreshDespiteRecent()
    {
        Session recent = Session.Create("/tmp/work", "code", "ollama", "test-model") with { Id = "recent" };
        var client = new FakeClient { Sessions = [recent] };

        Result<Session> result = await AttachRunner.ResolveSessionAsync(
            client, null, "/tmp/work", "code", "ollama", "test-model", newSession: true);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Id).IsNotEqualTo("recent");
        await Assert.That(client.Created.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ReconnectingHarborClient_ReconnectsAfterDroppedRequest()
    {
        var inner = new FlakyListClient();
        var client = new ReconnectingHarborClient(inner, NullLogger.Instance);

        Result<IReadOnlyList<Session>> result = await client.ListSessionsAsync();

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(inner.ConnectCalls).IsEqualTo(1);
        await Assert.That(inner.ListCalls).IsEqualTo(2);
    }

    [Test]
    public async Task ReconnectingHarborClient_ResubscribesEventsAfterStreamDrop()
    {
        var inner = new DroppingEventClient();
        var client = new ReconnectingHarborClient(inner, NullLogger.Instance);
        var received = new List<HarborEvent>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await foreach (HarborEvent evt in client.SubscribeToEventsAsync(cts.Token))
        {
            received.Add(evt);
            if (received.Count == 2)
            {
                cts.Cancel();
                break;
            }
        }

        await Assert.That(received.Count).IsEqualTo(2);
        await Assert.That(received[0]).IsTypeOf<HarborEvent.TurnStart>();
        await Assert.That(((HarborEvent.TurnStart)received[0]).Turn).IsEqualTo(1);
        await Assert.That(((HarborEvent.TurnStart)received[1]).Turn).IsEqualTo(2);
        await Assert.That(inner.SubscribeCalls).IsEqualTo(2);
        await Assert.That(inner.ConnectCalls).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task RemoteCellForgeRepl_Attach_SendsPromptAndPaintsRemoteEvents()
    {
        var backend = new AsyncOnlyBackend();
        var writer = new AnsiWriter(backend, syncUpdates: true);
        var screenSession = new ScreenSession(writer, Cols, Rows, sizeSource: () => (Cols, Rows));
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "mock/mock-model" };
        ChatScreen screen = ChatScreen.Build(composer, status);
        screen.Timeline.Timeline.DisableEntranceFx();

        var agentDef = new AgentDefinition(
            AgentName.Create("code"), "Code", "attach smoke agent",
            "mock-model", "mock", PermissionRuleset.Default);
        var sessionModel = new Session(
            "attach-smoke", "proj", Directory.GetCurrentDirectory(), "attach smoke",
            "code", "mock-model", "mock",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SessionMetadata.Empty);

        var client = new RemoteFakeClient(sessionModel);
        using var eventBus = new HarborClientHost(client);
        eventBus.Sessions.SetActiveSession(sessionModel);
        var remoteAgent = new HarborClientHostAgent(eventBus);
        remoteAgent.Initialize(sessionModel, agentDef);
        var sessionStore = new HarborClientHostSessionStore(eventBus);

        using var bridge = new ChatScreenBridge(
            eventBus, screen.Timeline, status, autoSubscribe: false);

        var stdin = new GatedInput(Encoding.UTF8.GetBytes("hello remote\r"));
        using var input = new TerminalInputSource(stdin, new TerminalInputSourceOptions
        {
            SizeProvider = () => (Cols, Rows),
        });

        var configStore = new StubConfigStore();
        var agentRegistry = new FakeAgentRegistry(agentDef);
        var authStore = new AuthStore(configStore);
        var providerRegistry = new FakeProviderRegistry(new ScriptedLlmClient());
        var slashes = new SlashCommandDispatcher(
                NullLogger<SlashCommandDispatcher>.Instance,
                new FakeToolRegistry(),
                sessionStore,
                new OnboardingWizard(configStore, authStore),
                new PermissionService(agentRegistry, NullLogger<PermissionService>.Instance));
        var parts = TestReplHostParts.Build(
            remoteAgent,
            sessionStore,
            eventBus,
            configStore,
            authStore,
            providerRegistry,
            agentRegistry,
            slashes,
            NullLogger<CellForgeReplRunner>.Instance,
            clientHost: eventBus,
            isAttach: true,
            session: sessionModel,
            agentDefinition: agentDef);
        var runner = new CellForgeReplRunner(
            parts.Ports,
            new CellForgeScreens(
                screenSession, screen, bridge, input, backend,
                new ApprovalCoordinator(NullLogger<ApprovalCoordinator>.Instance)),
            sessionModel,
            new NullModeController(),
            parts.Host.Store);
        runner.WelcomeController.SetTransitionEnabled(false);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<int> run = runner.RunAsync(cts.Token);
        await AsyncWaits.WaitForAsync(
            () => Art(screenSession.Back).Contains("Готово: remote-ответ", StringComparison.Ordinal),
            "remote assistant response painted",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));
        stdin.ReleaseEof();
        int exitCode = await run;

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(client.Prompts.Contains("hello remote")).IsTrue();
        string art = Art(screenSession.Back);
        await Assert.That(art).Contains("Готово: remote-ответ");
    }

    private static string Art(Harbor.Tui.CellForge.Rendering.ScreenBuffer buffer)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                var cell = buffer.Get(x, y);
                if (cell.Width == Harbor.Tui.CellForge.Rendering.Cell.WSkip)
                    continue;
                sb.Append(cell.Rune is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFFFD
                          && !char.IsSurrogate((char)cell.Rune)
                    ? (char)cell.Rune
                    : '?');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private class FakeClient : IHarborClient
    {
        public bool Connected = true;
        public Exception? ConnectFailure;
        public List<Session> Sessions = [];
        public List<(string Directory, string Agent, string Provider, string Model)> Created = [];
        public List<(string SessionId, string Agent)> Binds = [];
        public List<string> Prompts = [];

        public bool IsConnected => Connected;

        public virtual Task ConnectAsync(CancellationToken ct = default)
        {
            if (ConnectFailure is not null)
                throw ConnectFailure;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
        {
            Binds.Add((sessionId, agentName));
            return Task.FromResult(Result.Success());
        }

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public virtual Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
        {
            Prompts.Add(prompt);
            return Task.FromResult(Result.Success());
        }

        public Task<Result<Session>> CreateSessionAsync(
            string dir, string agent, string provider, string model, CancellationToken ct = default)
        {
            Created.Add((dir, agent, provider, model));
            Session session = Session.Create(dir, agent, provider, model);
            Sessions.Add(session);
            return Task.FromResult(Result.Success(session));
        }

        public virtual Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Session>>(Sessions));

        public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default)
        {
            Session? match = Sessions.Find(s => s.Id == sessionId);
            return Task.FromResult(match is not null
                ? Result.Success(match)
                : Result.Failure<Session>($"Session '{sessionId}' not found."));
        }

        public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
        {
            int index = Sessions.FindIndex(s => s.Id == session.Id);
            if (index >= 0) Sessions[index] = session;
            return Task.FromResult(Result.Success());
        }

        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
            string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>([]));

        public Task<Result<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>([]));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>([]));

        public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

        public virtual async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FlakyListClient : FakeClient
    {
        public int ConnectCalls;
        public int ListCalls;

        public FlakyListClient()
        {
            Connected = true;
        }

        public override Task ConnectAsync(CancellationToken ct = default)
        {
            ConnectCalls++;
            Connected = true;
            return Task.CompletedTask;
        }

        public override Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default)
        {
            ListCalls++;
            if (ListCalls == 1)
            {
                Connected = false;
                throw new InvalidOperationException("Client is not connected. Call ConnectAsync first.");
            }

            return Task.FromResult(Result.Success<IReadOnlyList<Session>>([]));
        }
    }

    private sealed class DroppingEventClient : FakeClient
    {
        public int ConnectCalls;
        public int SubscribeCalls;

        public DroppingEventClient()
        {
            Connected = true;
        }

        public override Task ConnectAsync(CancellationToken ct = default)
        {
            ConnectCalls++;
            Connected = true;
            return Task.CompletedTask;
        }

        public override async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            SubscribeCalls++;
            if (SubscribeCalls == 1)
            {
                yield return new HarborEvent.TurnStart(1);
                Connected = false;
                throw new IOException("Server closed the connection");
            }

            yield return new HarborEvent.TurnStart(2);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
    }

    private sealed class RemoteFakeClient : FakeClient
    {
        private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
        private readonly Session _session;
        private readonly TaskCompletionSource<bool> _subscribed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _lastEventRead =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RemoteFakeClient(Session session)
        {
            _session = session;
            Sessions = [session];
        }

        public override async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            _subscribed.TrySetResult(true);
            await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct))
            {
                yield return evt;
                if (evt is HarborEvent.AgentEnded)
                    _lastEventRead.TrySetResult(true);
            }
        }

        public override async Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
        {
            Prompts.Add(prompt);
            await _subscribed.Task.WaitAsync(ct);
            _events.Writer.TryWrite(new HarborEvent.AgentStarted(_session.Id));
            AssistantMessage partial = AssistantMessage.Empty(_session.Id, "mock-model");
            _events.Writer.TryWrite(new HarborEvent.MessageUpdate(partial, "Готово: remote-ответ\n"));
            _events.Writer.TryWrite(new HarborEvent.MessageEnd(partial));
            _events.Writer.TryWrite(new HarborEvent.AgentEnded(_session.Id));
            await _lastEventRead.Task.WaitAsync(ct);
            return Result.Success();
        }
    }

    private sealed class GatedInput : Stream
    {
        private readonly byte[] _prefix;
        private readonly TaskCompletionSource<bool> _eof =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offset;

        public GatedInput(byte[] prefix) => _prefix = prefix;

        public void ReleaseEof() => _eof.TrySetResult(true);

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
            if (_offset < _prefix.Length)
            {
                int count = Math.Min(buffer.Length, _prefix.Length - _offset);
                _prefix.AsSpan(_offset, count).CopyTo(buffer.Span);
                _offset += count;
                return count;
            }

            await _eof.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StubConfigStore : IConfigStore
    {
        public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default)
        {
            HarborConfig config = HarborConfig.Default;
            config.Onboarded = true;
            return Task.FromResult(Result.Success(config));
        }

        public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default) =>
            Task.FromResult(Result.Failure<string>("not available in attach test"));
    }
}
