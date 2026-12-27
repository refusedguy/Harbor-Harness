using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.Framework.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Attach UX: immediate history replay on connect and the disconnect /
///     reconnect banner with a preserved transcript and an idle footer.
/// </summary>
public class AttachUxTests
{
    [Test]
    public async Task Attach_HistoryPaintsBeforeAnyPrompt_AndLaterAgentStartDoesNotDuplicate()
    {
        Session session = ReplTestRig.MakeSession("attach-history", "History session");
        UserMessage user = TestMessages.User("HISTORY-USER-MARKER", sessionId: session.Id);
        using JsonDocument args = JsonDocument.Parse("{}");
        AssistantMessage assistant = TestMessages.AssistantParts(
            [
                new TextPart("HISTORY-ANSWER-MARKER"),
                new ToolCallPart("call-history-1", "read", args.RootElement.Clone()),
            ],
            sessionId: session.Id);
        ToolResultMessage result = TestMessages.ToolResult(
            [new ToolResultEntry("call-history-1", "read", "HISTORY-TOOL-MARKER", false)],
            sessionId: session.Id);
        AssistantMessage image = TestMessages.AssistantParts(
            [new FilePart("history-shot.png", "image/png", 3, [1, 2, 3])],
            sessionId: session.Id);
        AgentMessage[] history = [user, assistant, result, image];

        var client = new AttachFakeClient(session, history);
        using var eventBus = new IpcEventBus(client, session.Id, NullLogger<IpcEventBus>.Instance);
        using var remoteAgent = new RemoteAgent(client, eventBus, NullLogger<RemoteAgent>.Instance);
        remoteAgent.Initialize(session, TestAgents.AllowAll(session.Model, session.ProviderId, session.Agent));
        var stream = new GatedReadStream();
        using var rig = ReplTestRig.Create(
            inputStream: stream,
            sessionStore: new RemoteSessionStore(client),
            session: session,
            eventBus: eventBus,
            agent: remoteAgent);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<int> run = rig.Runner.RunAsync(cts.Token);
        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(rig.ScreenSession.Back).Contains("HISTORY-ANSWER-MARKER", StringComparison.Ordinal),
            "attach painted historical assistant content without a prompt",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));

        string art = ReplTestRig.Art(rig.ScreenSession.Back);
        await Assert.That(art).Contains("HISTORY-USER-MARKER");
        await Assert.That(art).Contains("HISTORY-ANSWER-MARKER");
        await Assert.That(client.Prompts).IsEmpty();
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Any(
            l => l.Text.Contains("HISTORY-USER-MARKER", StringComparison.Ordinal))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Any(
            l => l.Text.Contains("HISTORY-TOOL-MARKER", StringComparison.Ordinal))).IsTrue();

        int getBefore = client.GetMessagesCalls;
        client.Publish(new HarborEvent.AgentStarted(session.Id));
        await AsyncWaits.WaitForAsync(
            () => client.GetMessagesCalls > getBefore,
            "later AgentStart history refresh ran",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));
        await Task.Delay(100);

        art = ReplTestRig.Art(rig.ScreenSession.Back);
        await Assert.That(art.Split("HISTORY-USER-MARKER").Length - 1).IsEqualTo(1);
        await Assert.That(art.Split("HISTORY-ANSWER-MARKER").Length - 1).IsEqualTo(1);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Count(
            l => l.Text.Contains("HISTORY-USER-MARKER", StringComparison.Ordinal))).IsEqualTo(1);

        stream.ReleaseEof();
        await Assert.That(await run.WaitAsync(TimeSpan.FromSeconds(10))).IsEqualTo(0);
    }

    [Test]
    public async Task Attach_EmptyHistory_StillStartsAndPaintsCleanly()
    {
        Session session = ReplTestRig.MakeSession("attach-empty-history", "Empty history");
        var client = new AttachFakeClient(session, []);
        using var eventBus = new IpcEventBus(client, session.Id, NullLogger<IpcEventBus>.Instance);
        using var remoteAgent = new RemoteAgent(client, eventBus, NullLogger<RemoteAgent>.Instance);
        remoteAgent.Initialize(session, TestAgents.AllowAll(session.Model, session.ProviderId, session.Agent));
        var stream = new GatedReadStream();
        using var rig = ReplTestRig.Create(
            inputStream: stream,
            sessionStore: new RemoteSessionStore(client),
            session: session,
            eventBus: eventBus,
            agent: remoteAgent);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<int> run = rig.Runner.RunAsync(cts.Token);
        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(rig.ScreenSession.Back).Contains("model: test/test-model", StringComparison.Ordinal),
            "welcome chrome painted for empty history",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));

        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);
        await Assert.That(client.Prompts).IsEmpty();
        stream.ReleaseEof();
        await Assert.That(await run.WaitAsync(TimeSpan.FromSeconds(10))).IsEqualTo(0);
    }

    [Test]
    public async Task ReconnectingClient_PublishesRetryCountdown_ThenClearsOnReconnect()
    {
        Session session = ReplTestRig.MakeSession("attach-reconnect", "Reconnect session");
        var client = new AttachFakeClient(session, []);
        await using var reconnecting = new ReconnectingHarborClient(
            client, NullLogger<ReconnectingHarborClient>.Instance, TimeSpan.FromMilliseconds(250));
        var observed = new ConcurrentQueue<ConnectionStatus>();
        EventHandler<ConnectionStatusChangedEventArgs> observer =
            (_, args) => observed.Enqueue(args.Status);
        reconnecting.ConnectionStateChanged += observer;
        using var eventBus = new IpcEventBus(reconnecting, session.Id, NullLogger<IpcEventBus>.Instance);
        using var remoteAgent = new RemoteAgent(reconnecting, eventBus, NullLogger<RemoteAgent>.Instance);
        remoteAgent.Initialize(session, TestAgents.AllowAll(session.Model, session.ProviderId, session.Agent));
        var stream = new GatedReadStream();
        using var rig = ReplTestRig.Create(
            inputStream: stream,
            sessionStore: new RemoteSessionStore(reconnecting),
            session: session,
            eventBus: eventBus,
            agent: remoteAgent);
        rig.Runner.Connection.Apply(reconnecting.ConnectionState);
        EventHandler<ConnectionStatusChangedEventArgs> connectionHandler =
            (_, args) => rig.Runner.Connection.Apply(args.Status);
        reconnecting.ConnectionStateChanged += connectionHandler;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<int> run = rig.Runner.RunAsync(cts.Token);
        await AsyncWaits.WaitForAsync(
            () => client.SubscribeCalls >= 1,
            "event subscription opened",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(20));

        client.Publish(new HarborEvent.AgentStarted(session.Id));
        AssistantMessage partial = AssistantMessage.Empty(session.Id, session.Model);
        client.Publish(new HarborEvent.MessageUpdate(partial, "TRANSCRIPT-PRESERVED-MARKER\n"));
        client.Publish(new HarborEvent.MessageEnd(partial));
        await AsyncWaits.WaitForAsync(
            () => ReplTestRig.Art(rig.ScreenSession.Back).Contains("TRANSCRIPT-PRESERVED-MARKER", StringComparison.Ordinal)
                  && rig.Runner._replStore.State.Chat.IsAgentRunning,
            "running transcript painted before the drop",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));

        client.BlockNextConnect();
        client.SimulateDrop();
        await AsyncWaits.WaitForAsync(
            () => reconnecting.ConnectionState.IsReconnecting
                  && rig.Runner.Connection.BannerText is { } banner
                  && banner.Contains("reconnecting", StringComparison.Ordinal)
                  && ReplTestRig.Art(rig.ScreenSession.Back).Contains("connection lost", StringComparison.Ordinal)
                  && !rig.Runner._replStore.State.Chat.IsAgentRunning,
            "disconnect banner painted and footer returned to idle",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));

        string duringDrop = ReplTestRig.Art(rig.ScreenSession.Back);
        await Assert.That(duringDrop).Contains("TRANSCRIPT-PRESERVED-MARKER");
        await Assert.That(duringDrop).Contains("connection lost");
        await Assert.That(rig.Runner.Connection.BannerText).Contains("reconnecting");
        await Assert.That(rig.Runner.Connection.BannerText).Contains("attempt 1");
        await Assert.That(rig.Runner._replStore.State.Chat.Status).IsEqualTo("idle");
        await Assert.That(observed.Any(s => s.IsReconnecting && s.Attempt >= 1)).IsTrue();
        client.AllowConnect();

        await AsyncWaits.WaitForAsync(
            () => !reconnecting.ConnectionState.IsReconnecting
                  && rig.Runner.Connection.BannerText is null
                  && ReplTestRig.Art(rig.ScreenSession.Back).Contains("connection restored", StringComparison.Ordinal),
            "reconnect cleared the banner and preserved the transcript",
            timeout: TimeSpan.FromSeconds(10),
            pollInterval: TimeSpan.FromMilliseconds(25));

        int connectsAfterReconnect = client.ConnectCalls;
        await Task.Delay(250);
        string afterReconnect = ReplTestRig.Art(rig.ScreenSession.Back);
        await Assert.That(afterReconnect).Contains("TRANSCRIPT-PRESERVED-MARKER");
        await Assert.That(afterReconnect).Contains("connection restored");
        await Assert.That(afterReconnect.Split("connection lost").Length - 1).IsEqualTo(1);
        await Assert.That(afterReconnect.Split("connection restored").Length - 1).IsEqualTo(1);
        await Assert.That(rig.Runner.Connection.BannerText).IsNull();
        await Assert.That(rig.Runner._replStore.State.Chat.Status).IsEqualTo("idle");
        await Assert.That(client.ConnectCalls).IsEqualTo(connectsAfterReconnect);
        await Assert.That(connectsAfterReconnect).IsLessThanOrEqualTo(2);

        reconnecting.ConnectionStateChanged -= connectionHandler;
        stream.ReleaseEof();
        await Assert.That(await run.WaitAsync(TimeSpan.FromSeconds(10))).IsEqualTo(0);
    }

    [Test]
    public async Task AttachPagedHistory_LoadsTailOnly_ThenPrependsEarlierPagesOnScrollUp()
    {
        Session target = ReplTestRig.MakeSession("attach-paged", "Paged session");
        var history = new List<AgentMessage>();
        for (int i = 0; i < 120; i++)
        {
            history.Add(TestMessages.User($"HISTORY-LINE-{i:000}", id: $"h{i}", sessionId: target.Id));
        }

        var client = new AttachFakeClient(target, history);
        var attachStore = new AttachSessionStore(new RemoteSessionStore(client), client);
        attachStore.MarkReady();
        Session placeholder = ReplTestRig.MakeSession("placeholder", "Connecting");
        using var rig = ReplTestRig.Create(sessionStore: attachStore, session: placeholder);

        await rig.Runner.Sessions.SwitchToSessionAsync(target.Id, CancellationToken.None);

        // Only the tail page crossed the wire; the full-history request was never sent.
        await Assert.That(client.GetMessagesCalls).IsEqualTo(0);
        await Assert.That(client.PageCalls).IsEqualTo(1);
        await Assert.That(client.PageLimits[0]).IsEqualTo(SessionSwitchManager.HistoryPageSize);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length)
            .IsEqualTo(SessionSwitchManager.HistoryPageSize);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines[0].Text)
            .IsEqualTo("HISTORY-LINE-070");
        await Assert.That(rig.Runner._replStore.State.Chat.Lines[^1].Text)
            .IsEqualTo("HISTORY-LINE-119");

        // Scroll up to the oldest loaded block and load one older page: the
        // viewport stays unpinned and the anchor moves down by the prepended rows.
        var timeline = rig.Runner._timeline;
        _ = timeline.PrepareFrame(100, 10);
        timeline.ScrollUp(1000);
        _ = timeline.PrepareFrame(100, 10);
        long beforeY = timeline.ScrollY;
        await Assert.That(timeline.FollowTail).IsFalse();

        bool loaded = await rig.Runner.Sessions.LoadEarlierHistoryAsync(CancellationToken.None);
        await Assert.That(loaded).IsTrue();
        await Assert.That(client.PageCalls).IsEqualTo(2);
        await Assert.That(client.PageCursors[1]).IsEqualTo("h70");
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(100);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines[0].Text)
            .IsEqualTo("HISTORY-LINE-020");
        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsGreaterThan(beforeY);

        bool loadedSecond = await rig.Runner.Sessions.LoadEarlierHistoryAsync(CancellationToken.None);
        await Assert.That(loadedSecond).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(120);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines[0].Text)
            .IsEqualTo("HISTORY-LINE-000");

        bool noMore = await rig.Runner.Sessions.LoadEarlierHistoryAsync(CancellationToken.None);
        await Assert.That(noMore).IsFalse();
        await Assert.That(client.PageCalls).IsEqualTo(3);
    }

    [Test]
    public async Task ConnectionStatus_CarriesRetryAtAndIsReconnecting()
    {
        DateTimeOffset now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        var status = new ConnectionStatus(ConnectionPhase.Reconnecting, 2, now.AddSeconds(3));
        await Assert.That(status.IsReconnecting).IsTrue();
        await Assert.That(status.Attempt).IsEqualTo(2);
        await Assert.That(status.RetryAt).IsEqualTo(now.AddSeconds(3));
        await Assert.That(ConnectionStatus.Connected.IsReconnecting).IsFalse();
        await Assert.That(ConnectionStatus.Connected.Phase).IsEqualTo(ConnectionPhase.Connected);
    }

    private sealed class AttachFakeClient : IHarborClient
    {
        private readonly Channel<object?> _events = Channel.CreateUnbounded<object?>();
        private readonly IReadOnlyList<AgentMessage> _history;
        private readonly Session _session;
        private TaskCompletionSource<bool>? _connectGate;

        public AttachFakeClient(Session session, IReadOnlyList<AgentMessage> history)
        {
            _session = session;
            _history = history;
        }

        public bool Connected { get; private set; } = true;
        public int ConnectCalls { get; private set; }
        public int SubscribeCalls { get; private set; }
        public int GetMessagesCalls { get; private set; }
        public int PageCalls { get; private set; }
        public List<int> PageLimits { get; } = [];
        public List<string?> PageCursors { get; } = [];
        public List<string> Prompts { get; } = [];

        public bool IsConnected => Connected;

        public void Publish(HarborEvent evt) => _events.Writer.TryWrite(evt);

        public void SimulateDrop()
        {
            Connected = false;
            _events.Writer.TryWrite(null);
        }

        public void BlockNextConnect() =>
            _connectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public void AllowConnect() => _connectGate?.TrySetResult(true);

        public async Task ConnectAsync(CancellationToken ct = default)
        {
            if (_connectGate is { } gate)
            {
                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                _connectGate = null;
            }

            ConnectCalls++;
            Connected = true;
        }

        public Task DisconnectAsync(CancellationToken ct = default)
        {
            Connected = false;
            return Task.CompletedTask;
        }

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
        {
            Prompts.Add(prompt);
            return Task.FromResult(Result.Success());
        }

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
            string sessionId, CancellationToken ct = default)
        {
            GetMessagesCalls++;
            return Task.FromResult(Result.Success(_history));
        }

        public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
            string sessionId,
            int limit,
            string? beforeMessageId = null,
            CancellationToken ct = default)
        {
            PageCalls++;
            PageLimits.Add(limit);
            PageCursors.Add(beforeMessageId);
            return Task.FromResult(MessagePageSlicer.Slice(_history, limit, beforeMessageId));
        }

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
            while (!ct.IsCancellationRequested)
            {
                object? item;
                try
                {
                    item = await _events.Reader.ReadAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    yield break;
                }

                if (item is null)
                {
                    if (!Connected)
                    {
                        throw new IOException("daemon connection lost");
                    }

                    continue;
                }

                yield return (HarborEvent)item;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
