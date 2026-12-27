using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Microsoft.Extensions.Logging.Abstractions;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Attach-path parity: the IPC event adapter must map live token stats,
///     StepFinish usage, thinking deltas, tool retry progress, compaction
///     failure and agent details back into the same AgentEvent shapes the
///     in-process path emits, so the store and status/sidebar projections
///     show tokens, cache hit rate, cost, context occupancy and thinking.
/// </summary>
public class AttachWireParityTests
{
    private static readonly ModelInfo RunModel = new(
        "m1", "deepseek", "DeepSeek Chat", 100_000, 8_000,
        false, false, true, new Pricing(0.27m, 1.10m, 0.07m, null), "openai");

    [Test]
    public async Task AttachEventBus_MapsLiveTurnAndStats_AndProjectionsShowUsageCacheCostContext()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var assistant = new AssistantMessage(
            "a1", "s1", now,
            [new TextPart("done")], StopReason.Stop,
            new Usage(30_000, 500), "m1", null, false, null);
        var toolMessage = new ToolResultMessage(
            "t1", "s1", now,
            [new ToolResultEntry("tc1", "read", "ok", false)]);
        var stepUsage = new Usage(30_000, 500, 0, 0, 0);
        var metadata = new SessionMetadata(
            0.0123m, 10_000, 500, 0, 5_000, 5_000, 2,
            TimeSpan.FromMilliseconds(50), IsCostKnown: true);

        var client = new StubWireClient();
        client.Enqueue(
            new HarborEvent.AgentStarted("s1", RunModel, SessionKind.User),
            new HarborEvent.TurnStart(1),
            new HarborEvent.MessageUpdate(
                AssistantMessage.Empty("s1", "m1"),
                "weighing options",
                new ThinkingDeltaEvent("h1", "weighing options")),
            new HarborEvent.MessageUpdate(
                AssistantMessage.Empty("s1", "m1"),
                string.Empty,
                new StepFinishEvent(0, "stop", stepUsage)),
            new HarborEvent.MessageUpdate(
                AssistantMessage.Empty("s1", "m1"),
                "done",
                new TextDeltaEvent("t1", "done")),
            new HarborEvent.MessageEnd(assistant),
            new HarborEvent.ToolStart("tc1", "read"),
            new HarborEvent.ToolUpdate("tc1", "retry 1/3 in 2s", 1, 3, 2.5),
            new HarborEvent.ToolEnd("tc1", ToolResult.Success("ok")),
            new HarborEvent.TurnEnd(1, assistant, [toolMessage], TimeSpan.FromSeconds(3), "s1"),
            new HarborEvent.CompactionStarted("s1"),
            new HarborEvent.CompactionCompleted("s1", 2, 100, "summary", TimeSpan.FromSeconds(1)),
            new HarborEvent.CompactionFailed("s1", "tokenizer blew up"),
            new HarborEvent.SessionStats("s1", metadata),
            new HarborEvent.AgentError("provider failed", "stack trace"),
            new HarborEvent.AgentEnded("s1"));

        using var eventBus = new IpcEventBus(client, "s1", NullLogger<IpcEventBus>.Instance);
        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.ConfigureRuntime("m1", "deepseek", "code"));
        var panel = new ChatTimelinePanel("chat", 20, 4);
        var status = new StatusViewModel();
        using var bridge = new ChatScreenBridge(eventBus, panel, status, autoSubscribe: false);

        var received = new List<AgentEvent>();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        const int expectedEvents = 16;
        using var subscription = eventBus.Subscribe(async (evt, ct) =>
        {
            _ = store.Dispatch(new HarborAppMsg.Agent(evt));
            await bridge.AcceptAsync(evt, ct).ConfigureAwait(false);
            int count;
            lock (received)
            {
                received.Add(evt);
                count = received.Count;
            }

            if (count == expectedEvents)
            {
                done.TrySetResult(true);
            }
        });

        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));

        AgentStartEvent started = received.OfType<AgentStartEvent>().Single();
        await Assert.That(started.SessionId).IsEqualTo("s1");
        await Assert.That(started.Model).IsEqualTo(RunModel);
        await Assert.That(started.Kind).IsEqualTo(SessionKind.User);

        var thinking = received.OfType<MessageUpdateEvent>()
            .Single(e => e.LlmEvent is ThinkingDeltaEvent);
        await Assert.That(((ThinkingDeltaEvent)thinking.LlmEvent).Delta).IsEqualTo("weighing options");

        var step = received.OfType<MessageUpdateEvent>()
            .Single(e => e.LlmEvent is StepFinishEvent);
        await Assert.That(((StepFinishEvent)step.LlmEvent).Usage).IsEqualTo(stepUsage);

        var text = received.OfType<MessageUpdateEvent>()
            .Single(e => e.LlmEvent is TextDeltaEvent);
        await Assert.That(((TextDeltaEvent)text.LlmEvent).Delta).IsEqualTo("done");

        TurnEndEvent turnEnd = received.OfType<TurnEndEvent>().Single();
        await Assert.That(turnEnd.AssistantMessage.Id).IsEqualTo("a1");
        await Assert.That(turnEnd.ToolResults.Single().Results.Single().Output).IsEqualTo("ok");
        await Assert.That(turnEnd.SessionId).IsEqualTo("s1");

        ToolExecutionUpdateEvent toolUpdate = received.OfType<ToolExecutionUpdateEvent>().Single();
        await Assert.That(toolUpdate.PartialResult).IsEqualTo("retry 1/3 in 2s");
        await Assert.That(toolUpdate.RetryAttempt).IsEqualTo(1);
        await Assert.That(toolUpdate.RetryMaxAttempts).IsEqualTo(3);
        await Assert.That(toolUpdate.RetryBackoffSeconds).IsEqualTo(2.5);

        CompactionFailedEvent failed = received.OfType<CompactionFailedEvent>().Single();
        await Assert.That(failed.SessionId).IsEqualTo("s1");
        await Assert.That(failed.Error).IsEqualTo("tokenizer blew up");

        SessionStatsEvent stats = received.OfType<SessionStatsEvent>().Single();
        await Assert.That(stats.Metadata).IsEqualTo(metadata);

        AgentErrorEvent error = received.OfType<AgentErrorEvent>().Single();
        await Assert.That(error.Exception).IsEqualTo("stack trace");

        CostSnapshot cost = store.State.Chat.Cost;
        await Assert.That(cost.TokensIn).IsEqualTo(10_000);
        await Assert.That(cost.TokensOut).IsEqualTo(500);
        await Assert.That(cost.TokensCacheRead).IsEqualTo(5_000);
        await Assert.That(cost.TokensCacheWrite).IsEqualTo(5_000);
        await Assert.That(cost.CostUsd).IsEqualTo(0.0123m);
        await Assert.That(cost.IsCostUnpriced).IsFalse();
        await Assert.That(cost.ContextTokens).IsEqualTo(30_000);

        await Assert.That(status.Tokens).IsEqualTo("30k↑ 500↓");
        await Assert.That(status.Cache).IsEqualTo("cache 25%");
        await Assert.That(status.Cost).IsEqualTo("$0.0123");
        await Assert.That(status.TryGetContextTokens(out int ctxUsed)).IsTrue();
        await Assert.That(ctxUsed).IsEqualTo(30_000);
        await Assert.That(status.ContextWindow).IsEqualTo(100_000);

        string footer = StatusProjector.ProjectFooter(store.State);
        await Assert.That(footer).Contains("10.0K↑ 500↓");
        await Assert.That(footer).Contains("cache 25%");
        await Assert.That(footer).Contains("$0.0123");

        SideBarState sidebarState = SideBarProjection.ProjectFromStore(store.State) with
        {
            ContextWindow = RunModel.ContextWindow,
            SessionTitle = "attached",
            Model = "deepseek/m1",
        };
        var buffer = TestRender.Buffer(80, 30);
        SideBarView.Paint(
            buffer,
            new Harbor.Ui.Framework.Rendering.Rect(38, 0, 42, 29),
            sidebarState);
        string sidebar = TestRender.Art(buffer);
        await Assert.That(sidebar).Contains("TOKENS");
        await Assert.That(sidebar).Contains("10k");
        await Assert.That(sidebar).Contains("500");
        await Assert.That(sidebar).Contains("$0.0123");
        await Assert.That(sidebar).Contains("cache 25%");
        await Assert.That(sidebar).Contains("ctx 30%");
    }

    private static async Task<AgentEvent> NextAcceptedAsync(ChannelReader<AgentEvent> reader)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await reader.ReadAsync(cts.Token).ConfigureAwait(false);
    }

    private static string LiveText(ChatTimelinePanel panel) =>
        ((StreamingMarkdownBlock)panel.Timeline.BlockAt(0)).RawText().TrimEnd('\n');

    [Test]
    public async Task AttachEventBus_SlowRemoteProvider_RevealsPartialTailProgressively()
    {
        const string sessionId = "attach-cadence-slow";
        var client = new StubWireClient();
        using var eventBus = new IpcEventBus(client, sessionId, NullLogger<IpcEventBus>.Instance);
        var panel = new ChatTimelinePanel("chat", 60, 8);
        using var bridge = new ChatScreenBridge(
            eventBus, panel, new StatusViewModel { Model = "remote/model" }, autoSubscribe: false);
        var accepted = Channel.CreateUnbounded<AgentEvent>();
        using var subscription = eventBus.Subscribe(async (evt, ct) =>
        {
            await bridge.AcceptAsync(evt, ct).ConfigureAwait(false);
            accepted.Writer.TryWrite(evt);
        });

        var partial = AssistantMessage.Empty(sessionId, "remote-model");
        client.Publish(new HarborEvent.AgentStarted(sessionId));
        await Assert.That(await NextAcceptedAsync(accepted.Reader)).IsTypeOf<AgentStartEvent>();

        const string answer = "0123456789abcdefghijklmnopqrstuvwxyz";
        client.Publish(new HarborEvent.MessageUpdate(
            partial, answer[..16], new TextDeltaEvent("t1", answer[..16])));
        await Assert.That(await NextAcceptedAsync(accepted.Reader)).IsTypeOf<MessageUpdateEvent>();

        await Assert.That(LiveText(panel)).IsEqualTo(string.Empty);
        bridge.Tick(nowMs: 0);
        await Assert.That(LiveText(panel)).IsEqualTo("0123");

        client.Publish(new HarborEvent.MessageUpdate(
            partial, answer[16..], new TextDeltaEvent("t1", answer[16..])));
        await Assert.That(await NextAcceptedAsync(accepted.Reader)).IsTypeOf<MessageUpdateEvent>();

        bridge.Tick(nowMs: 32);
        await Assert.That(LiveText(panel)).IsEqualTo(answer[..8])
            .Because("remote MessageUpdate deltas use the same proportional ~1/8 tail reveal per tick");

        for (int i = 3; i < 12; i++)
        {
            bridge.Tick(nowMs: i * 16);
        }

        await Assert.That(LiveText(panel)).IsEqualTo(answer);

        client.Publish(new HarborEvent.MessageEnd(partial));
        await Assert.That(await NextAcceptedAsync(accepted.Reader)).IsTypeOf<MessageEndEvent>();
        var committed = (AssistantMarkdownBlock)panel.Timeline.BlockAt(0);
        await Assert.That(committed.RawText()).IsEqualTo(answer);
    }

    [Test]
    public async Task AttachEventBus_BurstOfRemoteLines_DoesNotDumpEntireAnswerInOneFrame()
    {
        const string sessionId = "attach-cadence-burst";
        var client = new StubWireClient();
        using var eventBus = new IpcEventBus(client, sessionId, NullLogger<IpcEventBus>.Instance);
        var panel = new ChatTimelinePanel("chat", 60, 8);
        using var bridge = new ChatScreenBridge(
            eventBus, panel, new StatusViewModel { Model = "remote/model" }, autoSubscribe: false);
        var accepted = Channel.CreateUnbounded<AgentEvent>();
        using var subscription = eventBus.Subscribe(async (evt, ct) =>
        {
            await bridge.AcceptAsync(evt, ct).ConfigureAwait(false);
            accepted.Writer.TryWrite(evt);
        });

        client.Publish(new HarborEvent.AgentStarted(sessionId));
        await Assert.That(await NextAcceptedAsync(accepted.Reader)).IsTypeOf<AgentStartEvent>();

        var partial = AssistantMessage.Empty(sessionId, "remote-model");
        client.Publish(new HarborEvent.MessageUpdate(
            partial,
            "remote-1\nremote-2\nremote-3\nremote-4\n",
            new TextDeltaEvent("t1", "remote-1\nremote-2\nremote-3\nremote-4\n")));
        await Assert.That(await NextAcceptedAsync(accepted.Reader)).IsTypeOf<MessageUpdateEvent>();

        await Assert.That(LiveText(panel)).IsEqualTo(string.Empty);
        bridge.Tick(nowMs: 0);
        await Assert.That(LiveText(panel)).IsEqualTo("remote-1")
            .Because("a remote delta burst is queued and revealed one line at a time");

        bridge.Tick(nowMs: 16);
        string two = LiveText(panel);
        await Assert.That(two).IsEqualTo("remote-1\nremote-2");
        await Assert.That(two).DoesNotContain("remote-4");

        bridge.Tick(nowMs: 32);
        bridge.Tick(nowMs: 48);
        await Assert.That(LiveText(panel)).Contains("remote-4");
    }

    private sealed class StubWireClient : IHarborClient
    {
        private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();

        public void Publish(params HarborEvent[] events)
        {
            foreach (HarborEvent evt in events)
            {
                byte[] bytes = WireCodec.SerializeEventData(HarborEventMapping.ToData(evt));
                HarborEventData? decodedData = WireCodec.DeserializeEventData(bytes);
                _events.Writer.TryWrite(HarborEventMapping.FromData(decodedData!));
            }
        }

        public void Enqueue(params HarborEvent[] events)
        {
            Publish(events);
            _events.Writer.TryComplete();
        }

        public bool IsConnected => true;

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<Session>> CreateSessionAsync(
            string dir, string agent, string provider, string model, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Session.Create(dir, agent, provider, model)));

        public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Session>>([]));

        public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Failure<Session>("not used"));

        public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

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

        public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return evt;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
