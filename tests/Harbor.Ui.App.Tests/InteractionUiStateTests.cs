using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.State;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S8: remote interaction requests project into masked, session-keyed
///     UI state; reply submits emit effects only for actionable matching requests
///     (race/stale/late/duplicate guards) and the effect host replies through the
///     client host's InteractionController.
/// </summary>
public sealed class InteractionUiStateTests
{
    private const string Sentinel = "sk-SENTINEL-DO-NOT-LEAK";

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
    public async Task Receive_ProjectsApprovalAndQuestion_KeyedBySession_WithoutRawArgs()
    {
        InteractionRequest approval = InteractionRequest.ForApproval(
            "s1", "ap1", "bash", "rm", "{\"secret\":\"" + Sentinel + "\"}", ["bash:*"], "inv-1", 2);
        InteractionRequest question = InteractionRequest.ForQuestion(
            "s2", "q1",
            [
                new InteractionQuestion("choice", "Pick?", "Header", [new InteractionQuestionOption("A", "first")], false),
            ],
            TimeSpan.FromSeconds(5));

        InteractionUiState state = InteractionUiState.Empty
            .Receive(approval)
            .Receive(question);

        await Assert.That(state.Approvals.Length).IsEqualTo(1);
        await Assert.That(state.Questions.Length).IsEqualTo(1);
        await Assert.That(state.PendingApprovalsForSession("s1").Single().RequestId).IsEqualTo("ap1");
        await Assert.That(state.PendingApprovalsForSession("s2")).IsEmpty();
        await Assert.That(state.PendingQuestionsForSession("s2").Single().RequestId).IsEqualTo("q1");
        await Assert.That(state.ToString()!.Contains(Sentinel, StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Submit_EmitsEffectOnce_ThenDuplicateAndStaleAreRejected()
    {
        InteractionRequest request = InteractionRequest.ForApproval(
            "s1", "ap1", "bash", "rm", "{}", [], "inv-1", 2);
        InteractionUiState state = InteractionUiState.Empty.Receive(request);
        var reply = new ApprovalReply("s1", "ap1", "inv-1", 2, Approved: true, PersistDecision: false);

        InteractionUiState submitting = InteractionReducer.Reduce(
            state, new InteractionMsg.SubmitApproval(reply), out HarborEffect effect);
        await Assert.That(effect).IsTypeOf<HarborEffect.RespondApproval>();
        await Assert.That(submitting.Approvals.Single().Phase).IsEqualTo(InteractionUiPhase.Submitting);

        // Duplicate submit while in-flight or after completion emits nothing.
        InteractionUiState duplicate = InteractionReducer.Reduce(
            submitting, new InteractionMsg.SubmitApproval(reply), out HarborEffect duplicateEffect);
        await Assert.That(duplicateEffect).IsTypeOf<HarborEffect.None>();
        await Assert.That(duplicate).IsSameReferenceAs(submitting);

        InteractionUiState wrongTuple = InteractionReducer.Reduce(
            state,
            new InteractionMsg.SubmitApproval(reply with { InvocationId = "inv-other" }),
            out HarborEffect staleEffect);
        await Assert.That(staleEffect).IsTypeOf<HarborEffect.None>();
        await Assert.That(wrongTuple).IsSameReferenceAs(state);

        InteractionUiState responded = InteractionReducer.Reduce(
            submitting,
            new InteractionMsg.CompleteApproval("s1", "ap1", true, InteractionReplyOutcomes.Accepted, null),
            out _);
        await Assert.That(responded.Approvals.Single().Phase).IsEqualTo(InteractionUiPhase.Responded);

        InteractionUiState late = InteractionReducer.Reduce(
            responded, new InteractionMsg.SubmitApproval(reply), out HarborEffect lateEffect);
        await Assert.That(lateEffect).IsTypeOf<HarborEffect.None>();
        await Assert.That(late).IsSameReferenceAs(responded);
    }

    [Test]
    public async Task LateDuplicateRequest_DoesNotReopenDecidedEntry_AndStaleOutcomeMarksStale()
    {
        InteractionRequest request = InteractionRequest.ForApproval(
            "s1", "ap1", "bash", "rm", "{}", [], "inv-1", 1);
        var reply = new ApprovalReply("s1", "ap1", "inv-1", 1, Approved: true, PersistDecision: false);
        InteractionUiState state = InteractionUiState.Empty.Receive(request);
        state = InteractionReducer.Reduce(state, new InteractionMsg.SubmitApproval(reply), out _);
        state = InteractionReducer.Reduce(
            state,
            new InteractionMsg.CompleteApproval("s1", "ap1", true, InteractionReplyOutcomes.Accepted, null),
            out _);

        InteractionUiState replay = state.Receive(request);
        await Assert.That(replay).IsSameReferenceAs(state);

        InteractionUiState second = InteractionUiState.Empty.Receive(request);
        second = InteractionReducer.Reduce(second, new InteractionMsg.SubmitApproval(reply), out _);
        second = InteractionReducer.Reduce(
            second,
            new InteractionMsg.CompleteApproval("s1", "ap1", true, InteractionReplyOutcomes.Stale, null),
            out _);
        await Assert.That(second.Approvals.Single().Phase).IsEqualTo(InteractionUiPhase.Stale);
    }

    [Test]
    public async Task FailedReply_IsRetryable_AndQuestionSubmitUsesItsOwnEffect()
    {
        InteractionRequest approval = InteractionRequest.ForApproval(
            "s1", "ap1", "bash", "rm", "{}", [], "inv-1", 1);
        var reply = new ApprovalReply("s1", "ap1", "inv-1", 1, Approved: false, PersistDecision: false);
        InteractionUiState failed = InteractionUiState.Empty.Receive(approval);
        failed = InteractionReducer.Reduce(failed, new InteractionMsg.SubmitApproval(reply), out _);
        failed = InteractionReducer.Reduce(
            failed,
            new InteractionMsg.CompleteApproval("s1", "ap1", false, null, "boom"),
            out _);
        await Assert.That(failed.Approvals.Single().Phase).IsEqualTo(InteractionUiPhase.Failed);

        InteractionUiState retried = InteractionReducer.Reduce(
            failed, new InteractionMsg.SubmitApproval(reply), out HarborEffect retryEffect);
        await Assert.That(retryEffect).IsTypeOf<HarborEffect.RespondApproval>();
        await Assert.That(retried.Approvals.Single().Phase).IsEqualTo(InteractionUiPhase.Submitting);

        InteractionRequest question = InteractionRequest.ForQuestion(
            "s2", "q1", [new InteractionQuestion("q", "Pick?")]);
        InteractionUiState qState = InteractionUiState.Empty.Receive(question);
        var qReply = new QuestionReply("s2", "q1", [new QuestionReplyAnswer("q", ["A"], null)]);
        InteractionUiState qSubmitting = InteractionReducer.Reduce(
            qState, new InteractionMsg.SubmitQuestion(qReply), out HarborEffect qEffect);
        await Assert.That(qEffect).IsTypeOf<HarborEffect.RespondQuestion>();
        InteractionUiState qDone = InteractionReducer.Reduce(
            qSubmitting,
            new InteractionMsg.CompleteQuestion("s2", "q1", true, InteractionReplyOutcomes.Accepted, null),
            out _);
        await Assert.That(qDone.Questions.Single().Phase).IsEqualTo(InteractionUiPhase.Responded);
    }

    [Test]
    public async Task ClearSession_DropsOnlyThatSessionsInteractions()
    {
        InteractionUiState state = InteractionUiState.Empty
            .Receive(InteractionRequest.ForApproval("s1", "ap1", "bash", "rm", "{}", [], "inv-1", 1))
            .Receive(InteractionRequest.ForApproval("s2", "ap2", "bash", "ls", "{}", [], "inv-2", 1));

        InteractionUiState cleared = InteractionReducer.Reduce(
            state, new InteractionMsg.ClearSession("s1"), out _);
        await Assert.That(cleared.Approvals.Length).IsEqualTo(1);
        await Assert.That(cleared.Approvals.Single().SessionId).IsEqualTo("s2");
    }

    [Test]
    public async Task ClientHost_ProjectsInteractionIntoStore_AndEffectHostRepliesThroughInteractionController()
    {
        var client = new FakeHarborClient();
        using var host = new HarborClientHost(client);
        HarborEffectHost effects = host.CreateEffectHost();
        host.StartEventStream();

        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval("s1", "ap1", "bash", "rm", "{\"secret\":\"" + Sentinel + "\"}", [], "inv-1", 2)));

        await WaitUntilAsync(
            () => host.Store.State.Interaction.Approvals.Length == 1,
            "approval projected into UI state");

        InteractionApprovalEntry entry = host.Store.State.Interaction.Approvals.Single();
        await Assert.That(entry.Phase).IsEqualTo(InteractionUiPhase.Pending);
        await Assert.That(entry.InvocationId).IsEqualTo("inv-1");
        await Assert.That(host.Store.State.ToString()!.Contains(Sentinel, StringComparison.Ordinal)).IsFalse();

        var reply = new ApprovalReply("s1", "ap1", "inv-1", 2, Approved: true, PersistDecision: true);
        HarborEffect effect = host.InteractionUi.SubmitApproval(reply);
        await Assert.That(effect).IsTypeOf<HarborEffect.RespondApproval>();
        await Assert.That(host.Store.State.Interaction.Approvals.Single().Phase).IsEqualTo(InteractionUiPhase.Submitting);

        effects.Run(effect);
        await WaitUntilAsync(
            () => host.Store.State.Interaction.Approvals.Single().Phase == InteractionUiPhase.Responded,
            "reply completes through the client host");
        await Assert.That(client.ApprovalReplies.Single()).IsEqualTo(reply);
        await Assert.That(host.Interactions.PendingInteractions).IsEmpty();

        HarborEffect duplicate = host.InteractionUi.SubmitApproval(reply);
        await Assert.That(duplicate).IsTypeOf<HarborEffect.None>();
        await Assert.That(client.ApprovalReplies.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ClientHost_ClearForSession_ClearsProjectedInteractions()
    {
        var client = new FakeHarborClient();
        using var host = new HarborClientHost(client);
        host.StartEventStream();

        client.Publish(new HarborEvent.InteractionRequested(
            InteractionRequest.ForQuestion("s1", "q1", [new InteractionQuestion("q", "Pick?")])));
        await WaitUntilAsync(
            () => host.Store.State.Interaction.Questions.Length == 1,
            "question projected into UI state");

        host.Interactions.ClearForSession("s1");
        await Assert.That(host.Store.State.Interaction.Questions).IsEmpty();
    }
}
