using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.State;
using MessagePack;

namespace Harbor.Ui.App.Tests;

public class HarborClientHostTests
{
    private static readonly Session TestSession = Session.Create("/tmp/s6", "code", "openai", "m1");

    private static AgentDefinition TestAgent() => AgentDefinition.CodeDefault("m1", "openai");

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (cts.IsCancellationRequested)
            {
                throw new TimeoutException(because);
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task EventProjector_MapsEveryHarborEventKind()
    {
        var remembered = new List<AgentMessage>();
        var projector = new EventProjector(
            (_, _) => Task.FromResult<IReadOnlyList<AgentMessage>>(
            [
                new UserMessage("h1", "s1", DateTimeOffset.UnixEpoch, "history", "code", "m1"),
            ]),
            () => "s1",
            (_, message) => remembered.Add(message));
        var assistant = AssistantMessage.Empty("s1", "m1");
        var toolResult = new ToolResultMessage(
            "tm1",
            "s1",
            DateTimeOffset.UnixEpoch,
            [new ToolResultEntry("tc1", "read", "ok", false)]);
        HarborEvent[] events =
        [
            new HarborEvent.AgentStarted("s1"),
            new HarborEvent.MessageUpdate(assistant, "hi"),
            new HarborEvent.MessageEnd(assistant),
            new HarborEvent.ToolStart("tc1", "read"),
            new HarborEvent.ToolUpdate("tc1", "partial", 1, 3, 0.5),
            new HarborEvent.ToolEnd("tc1", ToolResult.Success("ok")),
            new HarborEvent.TurnStart(1),
            new HarborEvent.TurnEnd(1, assistant, [toolResult], TimeSpan.FromSeconds(1), "s1"),
            new HarborEvent.AgentEnded("s1"),
            new HarborEvent.AgentError("boom", "stack"),
            new HarborEvent.CompactionStarted("s1"),
            new HarborEvent.CompactionCompleted("s1", 2, 100, "summary", TimeSpan.FromSeconds(1)),
            new HarborEvent.CompactionFailed("s1", "truncate"),
            new HarborEvent.SessionStats("s1", SessionMetadata.Empty with { Cost = 1.25m }),
            new HarborEvent.MessageEnd(assistant),
        ];

        List<Type> projected = [];
        foreach (HarborEvent evt in events)
        {
            HarborEventProjection result = await projector.ProjectAsync(evt);
            await Assert.That(result.AgentEvent).IsNotNull();
            projected.Add(result.AgentEvent!.GetType());
        }

        await Assert.That(projected.Count).IsEqualTo(events.Length);
        await Assert.That(projected[0]).IsEqualTo(typeof(AgentStartEvent));
        await Assert.That(((AgentStartEvent)(await projector.ProjectAsync(events[0])).AgentEvent!).Messages.Count)
            .IsEqualTo(1);
        await Assert.That(projected[3]).IsEqualTo(typeof(ToolExecutionStartEvent));
        await Assert.That(projected[4]).IsEqualTo(typeof(ToolExecutionUpdateEvent));
        await Assert.That(projected[7]).IsEqualTo(typeof(TurnEndEvent));
        await Assert.That(projected[11]).IsEqualTo(typeof(CompactionCompletedEvent));
        await Assert.That(projected[13]).IsEqualTo(typeof(SessionStatsEvent));
        await Assert.That(remembered.Count).IsGreaterThan(0);

        HarborEventProjection interaction = await projector.ProjectAsync(
            new HarborEvent.InteractionRequested(
                InteractionRequest.ForApproval("s1", "ap1", "bash", "rm", "{}", [])));
        await Assert.That(interaction.AgentEvent).IsNull();
        await Assert.That(interaction.Interaction).IsNotNull();
        await Assert.That(interaction.Interaction!.RequestId).IsEqualTo("ap1");
    }

    [Test]
    public async Task EventProjector_ProjectsMessagePackRoundTrippedWireEvent()
    {
        HarborEvent original = new HarborEvent.ToolStart("tc-wire", "read");
        byte[] bytes = MessagePackSerializer.Serialize(HarborEventMapping.ToData(original));
        HarborEventData? data = MessagePackSerializer.Deserialize<HarborEventData>(bytes);
        await Assert.That(data).IsNotNull();

        HarborEvent decoded = HarborEventMapping.FromData(data!);
        var projector = new EventProjector(
            (_, _) => Task.FromResult<IReadOnlyList<AgentMessage>>([]),
            () => "s-wire");
        HarborEventProjection projection = await projector.ProjectAsync(decoded);

        await Assert.That(decoded).IsEqualTo(original);
        await Assert.That(projection.AgentEvent).IsTypeOf<ToolExecutionStartEvent>();
    }

    [Test]
    public async Task Host_ProjectsWireEventsIntoStoreAndRendererBus()
    {
        var client = new FakeHarborClient();
        client.Sessions[TestSession.Id] = TestSession;
        client.Histories[TestSession.Id] =
        [
            new UserMessage("h1", TestSession.Id, DateTimeOffset.UnixEpoch, "hello", "code", "m1"),
        ];
        using var host = new HarborClientHost(client);
        host.Sessions.SetActiveSession(TestSession);
        var received = new List<AgentEvent>();
        using var subscription = host.Subscribe((evt, _) =>
        {
            lock (received)
            {
                received.Add(evt);
            }

            return ValueTask.CompletedTask;
        });

        client.Publish(new HarborEvent.AgentStarted(TestSession.Id));
        client.Publish(new HarborEvent.MessageUpdate(AssistantMessage.Empty(TestSession.Id, "m1"), "world"));
        client.Publish(new HarborEvent.MessageEnd(AssistantMessage.Empty(TestSession.Id, "m1")));
        client.Publish(new HarborEvent.SessionStats(
            TestSession.Id,
            SessionMetadata.Empty with
            {
                Cost = 1.25m,
                TokensInput = 10,
                TokensOutput = 5,
                IsCostKnown = true,
            }));
        client.Publish(new HarborEvent.AgentEnded(TestSession.Id));

        await WaitUntilAsync(
            () => host.Store.State.Chat.Status == "idle"
                && host.Store.State.Chat.Lines.Any(line => line.Text.Contains("world", StringComparison.Ordinal)),
            "host projects wire events into the UI store");

        await Assert.That(received.Any(e => e is AgentStartEvent)).IsTrue();
        await Assert.That(received.Any(e => e is MessageEndEvent)).IsTrue();
        await Assert.That(received.Any(e => e is AgentEndEvent)).IsTrue();
        await Assert.That(host.Store.State.Chat.Lines.Any(line => line.Text == "hello")).IsTrue();
        await Assert.That(host.Store.State.Chat.Cost.CostUsd).IsEqualTo(1.25m);
        await Assert.That(host.Store.State.Chat.IsAgentRunning).IsFalse();
    }

    [Test]
    public async Task Host_SubscribesWithSinceSequence_AndTracksLastSequence()
    {
        var client = new FakeHarborClient { LastSequence = 9 };
        using var host = new HarborClientHost(client, sinceSequence: 42);
        host.Sessions.SetActiveSession(TestSession);
        host.StartEventStream();

        await WaitUntilAsync(() => client.SubscribedSince.Count == 1, "event stream subscribed");
        await Assert.That(client.SubscribedSince[0]).IsEqualTo("42");

        client.LastSequence = 50;
        client.Publish(new HarborEvent.TurnStart(1));
        await WaitUntilAsync(() => host.LastSequence == 50, "last sequence exposed by host");
    }

    [Test]
    public async Task ConnectionController_TracksStatusBannerAndEdgeNotices()
    {
        var client = new FakeHarborClient();
        using var controller = new ConnectionController(client);
        int changes = 0;
        controller.Changed += (_, _) => changes++;

        await Assert.That(controller.Status.IsConnected).IsTrue();
        await Assert.That(controller.BannerText).IsNull();

        DateTimeOffset retryAt = DateTimeOffset.UtcNow.AddSeconds(30);
        client.PublishStatus(new ConnectionStatus(ConnectionPhase.Reconnecting, 2, retryAt));
        await Assert.That(controller.Status.IsReconnecting).IsTrue();
        await Assert.That(controller.BannerText).Contains("reconnecting in");
        await Assert.That(controller.BannerText).Contains("attempt 2");
        await Assert.That(controller.TakeDisconnectNotice()).IsTrue();
        await Assert.That(controller.TakeDisconnectNotice()).IsFalse();

        client.PublishStatus(new ConnectionStatus(ConnectionPhase.Reconnecting, 3, retryAt));
        await Assert.That(controller.TakeDisconnectNotice()).IsFalse();
        await Assert.That(controller.BannerText).Contains("attempt 3");

        client.PublishStatus(ConnectionStatus.Connected);
        await Assert.That(controller.Status).IsEqualTo(ConnectionStatus.Connected);
        await Assert.That(controller.BannerText).IsNull();
        await Assert.That(controller.TakeReconnectNotice()).IsTrue();
        await Assert.That(controller.TakeReconnectNotice()).IsFalse();
        await Assert.That(changes).IsEqualTo(3);
    }

    [Test]
    public async Task RunController_BindsPromptsSteersAndAbortsThroughRoles()
    {
        var client = new FakeHarborClient();
        using var host = new HarborClientHost(client);
        host.Run.SetActiveSession(TestSession, TestAgent());

        Result bound = await host.Run.BindAsync(TestSession.Id, "code");
        await Assert.That(bound.IsSuccess).IsTrue();
        await Assert.That(client.Operations.Any(op => op.StartsWith("bind:", StringComparison.Ordinal))).IsTrue();

        Result prompted = await host.Run.PromptAsync("hello");
        await Assert.That(prompted.IsSuccess).IsTrue();
        await Assert.That(client.Prompts.Single()).IsEqualTo("hello");

        Result steered = await host.Run.SteerAsync(TestSession.Id, "steer me");
        await Assert.That(steered.IsSuccess).IsTrue();
        await Assert.That(client.Steers.Single()).IsEqualTo((TestSession.Id, "steer me"));

        Result aborted = await host.Run.AbortAsync(TestSession.Id);
        await Assert.That(aborted.IsSuccess).IsTrue();
        await Assert.That(client.Operations.Contains($"abort:{TestSession.Id}")).IsTrue();

        host.Run.RequestAbort();
        await WaitUntilAsync(() => client.AbortAgentCalls >= 1, "abort-agent role called");
        await host.Run.WaitForIdleAsync();
    }

    [Test]
    public async Task RunController_FallsBackToStartAgent_WhenBindRoleIsUnsupported()
    {
        var client = new FakeHarborClient { BindSessionUnsupported = true };
        using var host = new HarborClientHost(client);
        host.Run.SetActiveSession(TestSession, TestAgent());

        Result bound = await host.Run.BindAsync(TestSession.Id, "code");

        await Assert.That(bound.IsSuccess).IsTrue();
        await Assert.That(client.Operations.Any(op => op == $"start:{TestSession.Id}:code")).IsTrue();
    }

    [Test]
    public async Task EffectHost_OverClientHost_RoutesPromptAndAbortToRoles()
    {
        var client = new FakeHarborClient();
        using var host = new HarborClientHost(client);
        host.Run.SetActiveSession(TestSession, TestAgent());
        HarborEffectHost effects = host.CreateEffectHost();

        effects.Run(new HarborEffect.PromptAgent("from effect"));
        await WaitUntilAsync(() => client.Prompts.Contains("from effect"), "prompt routed through run role");

        effects.Run(new HarborEffect.AbortAgent());
        await WaitUntilAsync(() => client.AbortAgentCalls >= 1, "abort routed through run role");
    }

    [Test]
    public async Task SessionController_ResolvesCreatesPagesHydratesAndCachesHistory()
    {
        var older = TestSession with { Id = "older", UpdatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var newer = TestSession with { Id = "newer", UpdatedAt = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero) };
        var client = new FakeHarborClient();
        client.Sessions[older.Id] = older;
        client.Sessions[newer.Id] = newer;
        using var host = new HarborClientHost(client);

        Result<Session> resolved = await host.Sessions.ResolveAsync(
            null, older.Directory, "code", "openai", "m1");
        await Assert.That(resolved.IsSuccess).IsTrue();
        await Assert.That(resolved.Value.Id).IsEqualTo("newer");

        Result<Session> created = await host.Sessions.ResolveAsync(
            null, "/tmp/other", "code", "openai", "m1");
        await Assert.That(created.IsSuccess).IsTrue();
        await Assert.That(client.Operations.Any(op => op.StartsWith("create:", StringComparison.Ordinal))).IsTrue();

        var pager = new SessionHistoryPager(client);
        SessionMessagePage tail = new(
            [
                new UserMessage("m2", "s", DateTimeOffset.UnixEpoch, "two", "code", "m1"),
                new UserMessage("m3", "s", DateTimeOffset.UnixEpoch, "three", "code", "m1"),
            ],
            true,
            "m2");
        pager.Record("s", tail);
        await Assert.That(pager.TryBeginEarlier("s", out string before)).IsTrue();
        await Assert.That(before).IsEqualTo("m2");
        await Assert.That(pager.TryBeginEarlier("s", out _)).IsFalse();
        pager.CompleteEarlier("s", new SessionMessagePage(
            [new UserMessage("m1", "s", DateTimeOffset.UnixEpoch, "one", "code", "m1")], false, null));
        await Assert.That(pager.TryBeginEarlier("s", out _)).IsFalse();
        pager.Reset();
        await Assert.That(pager.SessionId).IsNull();

        var store = HarborAppReducer.CreateStore();
        SessionHydration.Hydrate(
            store,
            newer,
            ImmutableArray.Create(new ChatLine(ChatRole.User, "hydrated")),
            scrollOffset: 2,
            history: null);
        await Assert.That(store.State.Chat.Lines.Single().Text).IsEqualTo("hydrated");
        await Assert.That(store.State.Chat.Model).IsEqualTo(newer.Model);

        var historyClient = new FakeHarborClient();
        historyClient.Histories["h"] =
        [
            new UserMessage("u1", "h", DateTimeOffset.UnixEpoch, "first", "code", "m1"),
        ];
        using var historyHost = new HarborClientHost(historyClient);
        IReadOnlyList<AgentMessage> first = await historyHost.Sessions.GetHistoryForAgentAsync("h");
        IReadOnlyList<AgentMessage> second = await historyHost.Sessions.GetHistoryForAgentAsync("h");
        await Assert.That(first.Count).IsEqualTo(1);
        await Assert.That(second.Count).IsEqualTo(1);
        await Assert.That(historyClient.Operations.Count(op => op == "messages:h")).IsEqualTo(1);
        historyHost.Sessions.InvalidateHistoryCache();
        _ = await historyHost.Sessions.GetHistoryForAgentAsync("h");
        await Assert.That(historyClient.Operations.Count(op => op == "messages:h")).IsEqualTo(2);
    }

    [Test]
    public async Task InteractionController_RoutesApprovalsAndQuestionsBySession()
    {
        var client = new FakeHarborClient();
        using var host = new HarborClientHost(client);
        host.StartEventStream();
        var requested = new List<InteractionRequest>();
        host.Interactions.Requested += requested.Add;

        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval("s1", "ap1", "bash", "rm", "{}", [], "inv-1", 2)));
        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForQuestion("s2", "q1", [new InteractionQuestion("choice", "Pick?")])));

        await WaitUntilAsync(
            () => host.Interactions.PendingInteractions.Count == 2 && requested.Count == 2,
            "two interactions pending and presented");
        await Assert.That(requested.Count).IsEqualTo(2);
        await Assert.That(host.Interactions.PendingForSession("s1").Single().RequestId).IsEqualTo("ap1");
        await Assert.That(host.Interactions.PendingForSession("s2").Single().RequestId).IsEqualTo("q1");

        var approval = new ApprovalReply("s1", "ap1", "inv-1", 2, Approved: true, PersistDecision: true);
        Result<InteractionReplyResult> approvalResult = await host.Interactions.RespondApprovalAsync(approval);
        await Assert.That(approvalResult.IsSuccess).IsTrue();
        await Assert.That(client.ApprovalReplies.Single()).IsEqualTo(approval);
        await Assert.That(host.Interactions.PendingInteractions.Count).IsEqualTo(1);

        var question = new QuestionReply(
            "s2", "q1", [new QuestionReplyAnswer("choice", ["A"], null)]);
        Result<InteractionReplyResult> questionResult = await host.Interactions.RespondQuestionAsync(question);
        await Assert.That(questionResult.IsSuccess).IsTrue();
        await Assert.That(client.QuestionReplies.Single()).IsEqualTo(question);
        await Assert.That(host.Interactions.PendingInteractions).IsEmpty();
    }

    [Test]
    public async Task QueueController_OwnsWaitingTextAndSteersThroughRunRole()
    {
        var client = new FakeHarborClient();
        using var host = new HarborClientHost(client);

        host.Queue.Enqueue("one");
        host.Queue.Enqueue("   ");
        host.Queue.Enqueue(" two ");
        await Assert.That(host.Queue.Count).IsEqualTo(2);
        await Assert.That(host.Queue.TryDequeue(out string first)).IsTrue();
        await Assert.That(first).IsEqualTo("one");
        await Assert.That(host.Queue.ClearReturningLast(out string? last)).IsTrue();
        await Assert.That(last).IsEqualTo("two");
        await Assert.That(host.Queue.Count).IsEqualTo(0);

        Result steered = await host.Queue.SteerAsync("s1", "inject");
        await Assert.That(steered.IsSuccess).IsTrue();
        await Assert.That(client.Steers.Single()).IsEqualTo(("s1", "inject"));
    }

    [Test]
    public async Task TurnChangeController_FormatsReportsOnce()
    {
        var controller = new TurnChangeController();
        var report = new TurnChangeReport(
            1,
            [new TurnChangeFile("notes.md", TurnChangeKind.Modified)],
            ["task", "bash"]);

        IReadOnlyList<string> first = controller.TakeNewLines([report]);
        IReadOnlyList<string> second = controller.TakeNewLines([report]);

        await Assert.That(first.Count).IsEqualTo(1);
        await Assert.That(first[0]).Contains("notes.md");
        await Assert.That(first[0]).Contains("bash");
        await Assert.That(first[0]).DoesNotContain("task");
        await Assert.That(second).IsEmpty();
    }

    [Test]
    public async Task Host_DoesNotLeakSecretSentinelIntoStateOrLogs()
    {
        const string sentinel = "sk-SENTINEL-DO-NOT-LEAK";
        var loggerFactory = new RecordingLoggerFactory();
        var client = new FakeHarborClient
        {
            HistoryFailure = new InvalidOperationException($"provider failed with {sentinel}"),
        };
        using var host = new HarborClientHost(client, loggerFactory: loggerFactory);
        host.Sessions.SetActiveSession(TestSession);
        host.Run.SetActiveSession(TestSession, TestAgent());
        host.StartEventStream();

        client.Publish(new HarborEvent.AgentStarted("s1"));
        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval("s1", "ap1", "bash", "rm", "{\"secret\":\"" + sentinel + "\"}", [])));
        await WaitUntilAsync(() => host.Interactions.PendingInteractions.Count == 1, "interaction pending");
        await Task.Delay(50);

        string state = host.Store.State.ToString() ?? string.Empty;
        string logs = string.Join('\n', loggerFactory.Entries);
        await Assert.That(state.Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(logs.Contains(sentinel, StringComparison.Ordinal)).IsFalse();

        Result<AuthStatusSnapshot> auth = await host.Client.GetAuthStatusAsync();
        await Assert.That(auth.IsSuccess).IsTrue();
        await Assert.That(auth.Value.Providers.Single().MaskedKey).DoesNotContain(sentinel);
    }
}
