using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     Same scripted client-host flow over two fake <see cref="IHarborClient" />
///     role implementations (local-immediate and remote-like connection state).
///     Both must produce identical store state and role operations.
/// </summary>
public class HarborClientHostParityTests
{
    private sealed record ScenarioResult(
        List<string> Operations,
        string[] Lines,
        string Status,
        decimal CostUsd,
        long TokensIn,
        string? ActiveSession,
        bool Reconnecting,
        bool ReconnectNotice,
        bool StaleQuestionOutcome,
        string SettingsModel,
        string MaskedKey,
        string PanelData);

    private static async Task<ScenarioResult> RunScenarioAsync(FakeHarborClient client, ulong? sinceSequence)
    {
        Session s1 = Session.Create("/tmp/parity", "code", "openai", "m1") with { Id = "s1" };
        Session s2 = Session.Create("/tmp/parity", "code", "openai", "m1") with { Id = "s2" };
        client.Sessions[s1.Id] = s1;
        client.Sessions[s2.Id] = s2;
        client.Histories[s1.Id] =
        [
            new UserMessage("h1", s1.Id, DateTimeOffset.UnixEpoch, "history-line", "code", "m1"),
        ];
        var agent = AgentDefinition.CodeDefault("m1", "openai");
        using var host = new HarborClientHost(client, sinceSequence: sinceSequence);
        host.Sessions.SetActiveSession(s1);
        host.Run.SetActiveSession(s1, agent);

        await host.Connection.ConnectWithRetryAsync();
        var busEvents = new List<AgentEvent>();
        using var subscription = host.Subscribe((evt, _) =>
        {
            lock (busEvents)
            {
                busEvents.Add(evt);
            }

            return ValueTask.CompletedTask;
        });

        await host.Run.BindAsync(s1.Id, "code");
        await host.Run.PromptAsync("hello");

        client.Publish(new HarborEvent.AgentStarted(s1.Id));
        client.Publish(new HarborEvent.MessageUpdate(AssistantMessage.Empty(s1.Id, "m1"), "answer"));
        client.Publish(new HarborEvent.MessageEnd(AssistantMessage.Empty(s1.Id, "m1")));
        client.Publish(new HarborEvent.SessionStats(
            s1.Id,
            SessionMetadata.Empty with
            {
                Cost = 0.75m,
                TokensInput = 20,
                TokensOutput = 10,
                IsCostKnown = true,
            }));
        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval(s1.Id, "ap1", "bash", "rm", "{}", [], "inv1", 1)));
        await WaitUntilAsync(() => host.Interactions.PendingInteractions.Count == 1, "approval pending");
        _ = await host.Interactions.RespondApprovalAsync(
            new ApprovalReply(s1.Id, "ap1", "inv1", 1, Approved: true, PersistDecision: false));

        client.NextQuestionOutcome = new InteractionReplyResult(InteractionReplyOutcomes.Stale);
        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForQuestion(s1.Id, "q1", [new InteractionQuestion("q", "Pick?")])));
        await WaitUntilAsync(
            () => host.Interactions.PendingInteractions.Any(request => request.RequestId == "q1"),
            "question pending");
        _ = await host.Interactions.RespondQuestionAsync(
            new QuestionReply(s1.Id, "q1", [new QuestionReplyAnswer("q", ["A"], null)]));
        client.Publish(new HarborEvent.AgentEnded(s1.Id));
        await WaitUntilAsync(
            () => host.Store.State.Chat.Status == "idle"
                && host.Store.State.Chat.Lines.Any(line => line.Text.Contains("answer", StringComparison.Ordinal)),
            "run projected");

        await host.Run.SteerAsync(s1.Id, "steer");
        await host.Run.AbortAsync(s1.Id);

        client.PublishStatus(new ConnectionStatus(
            ConnectionPhase.Reconnecting,
            1,
            DateTimeOffset.UtcNow.AddSeconds(1)));
        bool reconnecting = host.Connection.Status.IsReconnecting;
        bool lostNotice = host.Connection.TakeDisconnectNotice();
        client.PublishStatus(ConnectionStatus.Connected);
        bool reconnectNotice = host.Connection.TakeReconnectNotice();

        Result<Session> resolved = await host.Sessions.ResolveAsync(
            s2.Id, s2.Directory, "code", "openai", "m1");
        await Assert.That(resolved.IsSuccess).IsTrue();
        host.Sessions.SetActiveSession(resolved.Value);
        Result<SessionMessagePage> page = await host.Sessions.GetMessagesPageAsync(
            s2.Id, SessionHistoryPager.DefaultPageSize, null);
        await Assert.That(page.IsSuccess).IsTrue();

        Result<HarborSettings> settings = await host.Client.GetSettingsAsync();
        Result<AuthStatusSnapshot> auth = await host.Client.GetAuthStatusAsync();
        Result<PanelDataResult> panel = await host.Client.QueryPanelDataAsync(
            new PanelDataQuery(PanelDataKind.Diagnostics));

        await Assert.That(reconnecting && lostNotice).IsTrue();
        await Assert.That(settings.IsSuccess && auth.IsSuccess && panel.IsSuccess).IsTrue();
        return new ScenarioResult(
            [.. client.Operations],
            [.. host.Store.State.Chat.Lines.Select(line => line.Text)],
            host.Store.State.Chat.Status,
            host.Store.State.Chat.Cost.CostUsd,
            host.Store.State.Chat.Cost.TokensIn,
            host.Sessions.ActiveSessionId,
            reconnecting,
            reconnectNotice,
            client.NextQuestionOutcome.Outcome == InteractionReplyOutcomes.Stale,
            settings.Value.DefaultModel,
            auth.Value.Providers.Single().MaskedKey ?? string.Empty,
            panel.Value.DataJson);
    }

    [Test]
    public async Task SameScript_OverLocalAndRemoteLikeFakes_YieldsSameStateAndOperations()
    {
        var local = new FakeHarborClient();
        var remote = new FakeHarborClient { LastSequence = 7 };

        ScenarioResult localResult = await RunScenarioAsync(local, sinceSequence: 3);
        ScenarioResult remoteResult = await RunScenarioAsync(remote, sinceSequence: 3);

        await Assert.That(string.Join('\n', remoteResult.Operations))
            .IsEqualTo(string.Join('\n', localResult.Operations));
        await Assert.That(string.Join('\n', remoteResult.Lines))
            .IsEqualTo(string.Join('\n', localResult.Lines));
        await Assert.That(remoteResult.Status).IsEqualTo(localResult.Status);
        await Assert.That(remoteResult.CostUsd).IsEqualTo(localResult.CostUsd);
        await Assert.That(remoteResult.TokensIn).IsEqualTo(localResult.TokensIn);
        await Assert.That(remoteResult.ActiveSession).IsEqualTo(localResult.ActiveSession);
        await Assert.That(remoteResult.Reconnecting).IsEqualTo(localResult.Reconnecting);
        await Assert.That(remoteResult.ReconnectNotice).IsEqualTo(localResult.ReconnectNotice);
        await Assert.That(remoteResult.StaleQuestionOutcome).IsEqualTo(localResult.StaleQuestionOutcome);
        await Assert.That(remoteResult.SettingsModel).IsEqualTo(localResult.SettingsModel);
        await Assert.That(remoteResult.MaskedKey).IsEqualTo(localResult.MaskedKey);
        await Assert.That(remoteResult.PanelData).IsEqualTo(localResult.PanelData);
        await Assert.That(localResult.Lines.Any(line => line.Contains("history-line", StringComparison.Ordinal))).IsTrue();
        await Assert.That(localResult.MaskedKey).Contains("masked");
        await Assert.That(local.SubscribedSince.Single()).IsEqualTo("3");
        await Assert.That(remote.SubscribedSince.Single()).IsEqualTo("3");
    }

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
}
