using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Harbor.Ui.App.Headless.Tests;

/// <summary>
///     ADR-088 Phase 5 replacement proof: a headless adapter drives the
///     renderer-neutral <see cref="HarborClientHost" /> and
/// <see cref="HarborUiStore" /> through a fake role client and projects plain
/// text without any CellForge, TUI or GUI assembly.
/// </summary>
public class HeadlessAdapterProofTests
{
    [Test]
    public async Task HeadlessHost_ExercisesAllRoles_AndProjectsRendererNeutralPlainText()
    {
        var client = new HeadlessRoleClient();
        client.Sessions["s1"] = Session.Create("/tmp/headless", "code", "openai", "m1") with { Id = "s1" };
        client.Sessions["s2"] = Session.Create("/tmp/headless", "code", "openai", "m1") with { Id = "s2" };
        client.Histories["s1"] =
        [
            new UserMessage("h1", "s1", DateTimeOffset.UnixEpoch, "history-line", "code", "m1"),
            new UserMessage("h2", "s1", DateTimeOffset.UnixEpoch, "old-turn", "code", "m1"),
        ];
        client.Histories["s2"] =
        [
            new UserMessage("h3", "s2", DateTimeOffset.UnixEpoch, "second-session", "code", "m1"),
        ];
        client.PanelResponses[PanelDataKind.Diagnostics] = """{"status":"ok"}""";

        using var host = new HarborClientHost(client, sinceSequence: 5);
        Session s1 = client.Sessions["s1"];
        Session s2 = client.Sessions["s2"];
        AgentDefinition agent = AgentDefinition.CodeDefault("m1", "openai");
        host.Sessions.SetActiveSession(s1);
        host.Run.SetActiveSession(s1, agent);

        await host.Connection.ConnectWithRetryAsync();
        using var bus = host.Subscribe((evt, ct) => ValueTask.CompletedTask);
        await WaitUntilAsync(() => client.Calls.Contains("subscribe:5", StringComparer.Ordinal), "event stream subscribed");

        Result bound = await host.Run.BindAsync(s1.Id, "code");
        Result prompt = await host.Run.PromptAsync("hello headless");
        await Assert.That(bound.IsSuccess && prompt.IsSuccess).IsTrue();

        client.Emit(new HarborEvent.AgentStarted(s1.Id));
        client.Emit(new HarborEvent.MessageUpdate(AssistantMessage.Empty(s1.Id, "m1"), "answer"));
        client.Emit(new HarborEvent.MessageEnd(AssistantMessage.Empty(s1.Id, "m1")));
        client.Emit(new HarborEvent.SessionStats(
            s1.Id,
            SessionMetadata.Empty with { Cost = 0.25m, TokensInput = 10, TokensOutput = 5, IsCostKnown = true }));
        client.Emit(new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval(s1.Id, "ap1", "bash", "rm", "{}", [], "inv1", 1)));
        await WaitUntilAsync(
            () => host.Interactions.PendingInteractions.Any(r => r.RequestId == "ap1"),
            "approval pending");
        Result<InteractionReplyResult> approval = await host.Interactions.RespondApprovalAsync(
            new ApprovalReply(s1.Id, "ap1", "inv1", 1, Approved: true, PersistDecision: false));
        client.Emit(new HarborEvent.InteractionRequested(
            InteractionRequest.ForQuestion(s1.Id, "q1", [new InteractionQuestion("q", "Pick?")])));
        await WaitUntilAsync(
            () => host.Interactions.PendingInteractions.Any(r => r.RequestId == "q1"),
            "question pending");
        Result<InteractionReplyResult> question = await host.Interactions.RespondQuestionAsync(
            new QuestionReply(s1.Id, "q1", [new QuestionReplyAnswer("q", ["A"], null)]));
        client.Emit(new HarborEvent.AgentEnded(s1.Id));
        await WaitUntilAsync(
            () => host.Store.State.Chat.Status == "idle"
                && host.Store.State.Chat.Lines.Any(line => line.Text.Contains("answer", StringComparison.Ordinal)),
            "run projected");

        await Assert.That(approval.IsSuccess && question.IsSuccess).IsTrue();
        await Assert.That(client.Prompts.SequenceEqual(["hello headless"])).IsTrue();
        await Assert.That(client.Approvals.Count).IsEqualTo(1);
        await Assert.That(client.Questions.Count).IsEqualTo(1);

        Result steered = await host.Run.SteerAsync(s1.Id, "steer me");
        Result aborted = await host.Run.AbortAsync(s1.Id);
        await Assert.That(steered.IsSuccess && aborted.IsSuccess).IsTrue();

        client.EmitStatus(new ConnectionStatus(ConnectionPhase.Reconnecting, 2, DateTimeOffset.UtcNow.AddSeconds(5)));
        bool reconnecting = host.Connection.Status.IsReconnecting;
        bool disconnectNotice = host.Connection.TakeDisconnectNotice();
        client.EmitStatus(ConnectionStatus.Connected);
        bool reconnectNotice = host.Connection.TakeReconnectNotice();
        await Assert.That(reconnecting && disconnectNotice && reconnectNotice).IsTrue();

        Result<Session> resolved = await host.Sessions.ResolveAsync(s2.Id, s2.Directory, "code", "openai", "m1");
        await Assert.That(resolved.IsSuccess).IsTrue();
        host.Sessions.SetActiveSession(resolved.Value);
        Result<SessionMessagePage> tail = await host.Sessions.GetMessagesPageAsync(s2.Id, 50, null);
        Result<SessionMessagePage> earlier = await host.Sessions.GetMessagesPageAsync(s1.Id, 1, "h2");
        await Assert.That(tail.IsSuccess && earlier.IsSuccess).IsTrue();
        await Assert.That(host.Sessions.ActiveSessionId).IsEqualTo(s2.Id);

        Result<HarborSettings> settings = await host.Client.GetSettingsAsync();
        Result<AuthStatusSnapshot> auth = await host.Client.GetAuthStatusAsync();
        Result<ProviderAuthStatusInfo> setKey = await host.Client.SetProviderApiKeyAsync("openai", "sk-raw-secret");
        Result<PanelDataResult> panel = await host.PanelData.QueryPanelDataAsync(
            new PanelDataQuery(PanelDataKind.Diagnostics));
        await Assert.That(settings.IsSuccess && auth.IsSuccess && setKey.IsSuccess && panel.IsSuccess).IsTrue();
        await Assert.That(settings.Value.DefaultModel).IsEqualTo("m1");
        await Assert.That(auth.Value.Providers.Single().MaskedKey).Contains("masked");
        await Assert.That(setKey.Value.MaskedKey).DoesNotContain("sk-raw-secret");
        await Assert.That(panel.Value.DataJson).IsEqualTo("""{"status":"ok"}""");
        await Assert.That(client.PanelQueries.Single().Kind).IsEqualTo(PanelDataKind.Diagnostics);

        var projector = new DefaultUiProjector();
        UiScreenModel screen = projector.Project(host.Store.State, host.Store.Revision);
        string plain = RenderPlainText(screen);
        await Assert.That(plain).Contains("answer");
        await Assert.That(plain).DoesNotContain("sk-raw-secret");
    }

    [Test]
    public async Task HeadlessHost_PropagatesStaleInteractionAndReconnectState_WithoutRendererTypes()
    {
        var client = new HeadlessRoleClient
        {
            ApprovalOutcome = new InteractionReplyResult(InteractionReplyOutcomes.Stale),
            QuestionOutcome = new InteractionReplyResult(InteractionReplyOutcomes.Unavailable),
        };
        using var host = new HarborClientHost(client);
        await host.Connection.ConnectWithRetryAsync();
        using var bus = host.Subscribe((evt, ct) => ValueTask.CompletedTask);
        await WaitUntilAsync(() => client.Calls.Contains("subscribe:null", StringComparer.Ordinal), "event stream subscribed");
        client.Emit(new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval("s1", "ap9", "write", "x", "{}", [], "inv9", 2)));
        await WaitUntilAsync(
            () => host.Interactions.PendingInteractions.Any(r => r.RequestId == "ap9"),
            "approval pending");
        Result<InteractionReplyResult> reply = await host.Interactions.RespondApprovalAsync(
            new ApprovalReply("s1", "ap9", "inv9", 2, Approved: false, PersistDecision: false));

        await Assert.That(reply.IsSuccess).IsTrue();
        await Assert.That(reply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
        await Assert.That(host.Interactions.PendingInteractions.Count).IsEqualTo(0);
        await Assert.That(host.Connection.BannerText).IsNull();
    }

    private static string RenderPlainText(UiScreenModel screen)
    {
        var lines = new List<string>
        {
            $"{screen.Header.AgentName} {screen.Header.Model} {(screen.Header.IsStreaming ? "streaming" : "idle")}",
        };
        foreach (UiRenderedLine line in screen.Transcript.RenderedLines)
        {
            lines.Add(string.Concat(line.Spans.Select(span => span.Text)));
        }

        lines.Add(string.Concat(screen.StatusBar.Segments.Select(segment => segment.Text)));
        lines.Add(screen.Input.Text);
        return string.Join('\n', lines);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException($"headless proof timed out waiting for {because}");
            }

            await Task.Yield();
            await Task.Delay(5).ConfigureAwait(false);
        }
    }
}
