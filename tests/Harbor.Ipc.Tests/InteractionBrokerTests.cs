using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Interaction;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Interaction;
using Harbor.Application.Permissions;
using Harbor.Ipc.Operations;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     ADR-088 I3 broker unit tests: approval/question round-trips, exact
///     4-tuple identity, stale/duplicate/cross-client rejection, and
///     fail-closed timeout/cancel/abort/disconnect semantics.
/// </summary>
[NotInParallel("ipc")]
public class InteractionBrokerTests
{
    private static (StubAgent Agent, Session Session) NewAgent()
    {
        Session session = Session.Create("/tmp/interaction-broker", "code", "ollama", "test-model");
        var agent = new StubAgent();
        agent.Initialize(session, AgentDefinition.CodeDefault("test-model", "ollama"));
        return (agent, session);
    }

    private static PermissionRequest ApprovalRequest(string? invocationId = "inv-1", int generation = 1)
    {
        using JsonDocument document = JsonDocument.Parse("""{"path":"notes.txt"}""");
        return new PermissionRequest(
            "write",
            "*",
            document.RootElement.Clone(),
            ["allow", "deny"],
            invocationId,
            generation);
    }

    private static UserQuestionRequest QuestionRequest(TimeSpan? timeout = null) =>
        new(
            [
                new UserQuestion(
                    "approach",
                    "Which approach?",
                    "Plan",
                    [new UserQuestionOption("A", "first"), new UserQuestionOption("B", "second")],
                    MultiSelect: true),
            ],
            timeout);

    private static IDisposable Capture(
        InteractionBroker broker,
        TaskCompletionSource<HarborEvent.InteractionRequested> tcs) =>
        broker.Subscribe((requested, _, _) =>
        {
            tcs.TrySetResult(requested);
            return ValueTask.FromResult(true);
        });

    [Test]
    [Timeout(30_000)]
    public async Task Approval_AllowRoundTrip_AcceptsExactTuple_AndDuplicateIsAlreadyDecided()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<PermissionResponse> ask = broker.AskApprovalAsync(ApprovalRequest("inv-7", 2));
        HarborEvent.InteractionRequested requested = await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        InteractionRequest payload = requested.Request;
        await Assert.That(payload.Kind).IsEqualTo(InteractionRequestKind.Approval);
        await Assert.That(payload.SessionId).IsEqualTo(session.Id);
        await Assert.That(payload.RequestId).IsNotEmpty();
        await Assert.That(payload.Permission).IsEqualTo("write");
        await Assert.That(payload.Pattern).IsEqualTo("*");
        await Assert.That(payload.InvocationId).IsEqualTo("inv-7");
        await Assert.That(payload.Generation).IsEqualTo(2);
        await Assert.That(broker.PendingCount).IsEqualTo(1);

        var reply = new ApprovalReply(session.Id, payload.RequestId, "inv-7", 2, Approved: true, PersistDecision: true);
        Result<InteractionReplyResult> accepted = await broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId);
        await Assert.That(accepted.IsSuccess).IsTrue();
        await Assert.That(accepted.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);

        PermissionResponse response = await ask.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(response.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(response.PersistDecision).IsTrue();
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        Result<InteractionReplyResult> duplicate = await broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId);
        await Assert.That(duplicate.IsSuccess).IsTrue();
        await Assert.That(duplicate.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyDecided);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Approval_DenyRoundTrip_MapsToDenyWithoutPersisting()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<PermissionResponse> ask = broker.AskApprovalAsync(ApprovalRequest());
        InteractionRequest payload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        var reply = new ApprovalReply(
            session.Id,
            payload.RequestId,
            payload.InvocationId ?? string.Empty,
            payload.Generation,
            Approved: false,
            PersistDecision: true);
        Result<InteractionReplyResult> accepted = await broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId);
        await Assert.That(accepted.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);

        PermissionResponse response = await ask.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(response.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(response.PersistDecision).IsFalse();
    }

    [Test]
    [Timeout(30_000)]
    public async Task Approval_WrongIdentityOrClient_IsStale_AndLeavesPendingUntouched()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<PermissionResponse> ask = broker.AskApprovalAsync(ApprovalRequest("inv-9", 3));
        InteractionRequest payload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;

        ApprovalReply[] rejected =
        [
            new("wrong-session", payload.RequestId, "inv-9", 3, true, false),
            new(session.Id, "wrong-approval", "inv-9", 3, true, false),
            new(session.Id, payload.RequestId, "wrong-invocation", 3, true, false),
            new(session.Id, payload.RequestId, "inv-9", 4, true, false),
        ];

        foreach (ApprovalReply reply in rejected)
        {
            Result<InteractionReplyResult> stale = await broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId);
            await Assert.That(stale.IsSuccess).IsTrue();
            await Assert.That(stale.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
            await Assert.That(broker.PendingCount).IsEqualTo(1);
        }

        var valid = new ApprovalReply(session.Id, payload.RequestId, "inv-9", 3, true, false);
        Result<InteractionReplyResult> crossClient = await broker.ReplyApprovalAsync(valid, "other-client");
        await Assert.That(crossClient.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
        await Assert.That(broker.PendingCount).IsEqualTo(1);

        Result<InteractionReplyResult> accepted = await broker.ReplyApprovalAsync(valid, InteractionBroker.LocalOwnerId);
        await Assert.That(accepted.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
        PermissionResponse response = await ask.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(response.Action).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Question_AnswerRoundTrip_AndAbortedDismissal()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<UserQuestionOutcome> ask = broker.AskQuestionAsync(QuestionRequest(TimeSpan.FromSeconds(5)));
        InteractionRequest payload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        await Assert.That(payload.Kind).IsEqualTo(InteractionRequestKind.Question);
        await Assert.That(payload.SessionId).IsEqualTo(session.Id);
        await Assert.That(payload.Questions).IsNotNull();
        await Assert.That(payload.Questions!.Count).IsEqualTo(1);
        await Assert.That(payload.Questions[0].Options?.Count).IsEqualTo(2);

        var reply = new QuestionReply(
            session.Id,
            payload.RequestId,
            [new QuestionReplyAnswer("approach", ["A", "B"], "custom")]);
        Result<InteractionReplyResult> crossClient = await broker.ReplyQuestionAsync(reply, "other-client");
        await Assert.That(crossClient.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
        await Assert.That(broker.PendingCount).IsEqualTo(1);

        Result<InteractionReplyResult> accepted = await broker.ReplyQuestionAsync(reply, InteractionBroker.LocalOwnerId);
        await Assert.That(accepted.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);

        UserQuestionOutcome outcome = await ask.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(outcome.Status).IsEqualTo(UserQuestionStatus.Answered);
        await Assert.That(outcome.Answers.Count).IsEqualTo(1);
        await Assert.That(outcome.Answers[0].Selected).IsEquivalentTo(new[] { "A", "B" });
        await Assert.That(outcome.Answers[0].Custom).IsEqualTo("custom");

        Result<InteractionReplyResult> duplicateQuestion = await broker.ReplyQuestionAsync(reply, InteractionBroker.LocalOwnerId);
        await Assert.That(duplicateQuestion.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyDecided);

        var secondRequested = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable secondSubscription = Capture(broker, secondRequested);
        Task<UserQuestionOutcome> secondAsk = broker.AskQuestionAsync(QuestionRequest(TimeSpan.FromSeconds(5)));
        InteractionRequest secondPayload = (await secondRequested.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        await broker.ReplyQuestionAsync(
            new QuestionReply(session.Id, secondPayload.RequestId, [], Aborted: true),
            InteractionBroker.LocalOwnerId);
        UserQuestionOutcome aborted = await secondAsk.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(aborted.Status).IsEqualTo(UserQuestionStatus.Aborted);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Timeout_FailsClosed_Once_AndLateReplyIsAlreadyCancelled()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromMilliseconds(80));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<PermissionResponse> approval = broker.AskApprovalAsync(ApprovalRequest());
        InteractionRequest approvalPayload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        PermissionResponse approvalResponse = await approval.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(approvalResponse.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        var late = new ApprovalReply(
            session.Id,
            approvalPayload.RequestId,
            approvalPayload.InvocationId ?? string.Empty,
            approvalPayload.Generation,
            Approved: true,
            PersistDecision: false);
        Result<InteractionReplyResult> lateResult = await broker.ReplyApprovalAsync(late, InteractionBroker.LocalOwnerId);
        await Assert.That(lateResult.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyCancelled);

        var questionRequested = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable questionSubscription = Capture(broker, questionRequested);
        Task<UserQuestionOutcome> question = broker.AskQuestionAsync(QuestionRequest(TimeSpan.FromMilliseconds(80)));
        InteractionRequest questionPayload = (await questionRequested.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        UserQuestionOutcome questionOutcome = await question.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(questionOutcome.Status).IsEqualTo(UserQuestionStatus.Unavailable);
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        Result<InteractionReplyResult> lateQuestion = await broker.ReplyQuestionAsync(
            new QuestionReply(session.Id, questionPayload.RequestId, []),
            InteractionBroker.LocalOwnerId);
        await Assert.That(lateQuestion.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyCancelled);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Cancellation_AndAbort_FailClosed_AndRemovePending()
    {
        (StubAgent agent, _) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(30));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        using var cts = new CancellationTokenSource();
        Task<PermissionResponse> approval = broker.AskApprovalAsync(ApprovalRequest(), cts.Token);
        _ = await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        PermissionResponse denied = await approval.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(denied.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        var questionRequested = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable questionSubscription = Capture(broker, questionRequested);
        using var secondCts = new CancellationTokenSource();
        Task<UserQuestionOutcome> question = broker.AskQuestionAsync(QuestionRequest(TimeSpan.FromSeconds(30)), secondCts.Token);
        _ = await questionRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        secondCts.Cancel();
        UserQuestionOutcome unavailable = await question.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(unavailable.Status).IsEqualTo(UserQuestionStatus.Unavailable);
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        var abortRequested = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable abortSubscription = Capture(broker, abortRequested);
        Task<PermissionResponse> abortedAsk = broker.AskApprovalAsync(ApprovalRequest());
        _ = await abortRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        agent.RequestAbort();
        PermissionResponse aborted = await abortedAsk.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(aborted.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(broker.PendingCount).IsEqualTo(0);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Disconnect_FailsClosedPending_AndDoesNotAllowAnotherClient()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(30));
        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<PermissionResponse> approval = broker.AskApprovalAsync(ApprovalRequest());
        InteractionRequest payload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        broker.FailInteractionsForOwner(InteractionBroker.LocalOwnerId);
        PermissionResponse denied = await approval.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(denied.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        var reply = new ApprovalReply(
            session.Id,
            payload.RequestId,
            payload.InvocationId ?? string.Empty,
            payload.Generation,
            Approved: true,
            PersistDecision: false);
        Result<InteractionReplyResult> cancelled = await broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId);
        await Assert.That(cancelled.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyCancelled);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Undelivered_NoSession_OrNoOwner_FailsClosedImmediately()
    {
        (StubAgent agent, _) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(30));

        // No publisher: the request cannot reach a human, so fail closed now.
        PermissionResponse undelivered = await broker.AskApprovalAsync(ApprovalRequest());
        await Assert.That(undelivered.Action).IsEqualTo(PermissionAction.Deny);
        UserQuestionOutcome undeliveredQuestion = await broker.AskQuestionAsync(QuestionRequest(TimeSpan.FromSeconds(5)));
        await Assert.That(undeliveredQuestion.Status).IsEqualTo(UserQuestionStatus.Unavailable);
        await Assert.That(broker.PendingCount).IsEqualTo(0);

        // Owner resolver returning no owner fails closed without publishing.
        var unownedAgent = new StubAgent();
        unownedAgent.Initialize(Session.Create("/tmp/unowned", "code", "ollama", "test-model"), AgentDefinition.CodeDefault("test-model", "ollama"));
        var unownedBroker = new InteractionBroker(unownedAgent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        bool published = false;
        using IDisposable subscription = unownedBroker.Subscribe((_, _, _) =>
        {
            published = true;
            return ValueTask.FromResult(true);
        });
        using IDisposable resolver = unownedBroker.AttachOwnerResolver(_ => null);
        PermissionResponse noOwner = await unownedBroker.AskApprovalAsync(ApprovalRequest());
        await Assert.That(noOwner.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(published).IsFalse();

        // No active session fails closed too.
        var idleBroker = new InteractionBroker(new StubAgent(), NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        PermissionResponse noSession = await idleBroker.AskApprovalAsync(ApprovalRequest());
        await Assert.That(noSession.Action).IsEqualTo(PermissionAction.Deny);
    }

    [Test]
    [Timeout(30_000)]
    public async Task AttachTo_RegistersFallbackAskerAndPresenter_WithoutOverridingPrimary()
    {
        (StubAgent agent, Session session) = NewAgent();
        var broker = new InteractionBroker(agent, NullLogger<InteractionBroker>.Instance, TimeSpan.FromSeconds(5));
        var permissions = new PermissionService(
            new Harbor.Registries.Agents.AgentRegistry(),
            NullLogger<PermissionService>.Instance);
        var questions = new UserQuestionService(NullLogger<UserQuestionService>.Instance);
        broker.AttachTo(permissions, questions);

        var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = Capture(broker, requestedTcs);

        Task<Result<PermissionResponse>> approval = permissions.AskUserAsync(ApprovalRequest("inv-42", 1));
        InteractionRequest payload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        var reply = new ApprovalReply(session.Id, payload.RequestId, "inv-42", 1, Approved: true, PersistDecision: false);
        await broker.ReplyApprovalAsync(reply, InteractionBroker.LocalOwnerId);
        Result<PermissionResponse> approvalResult = await approval.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(approvalResult.IsSuccess).IsTrue();
        await Assert.That(approvalResult.Value.Action).IsEqualTo(PermissionAction.Allow);

        var questionRequested = new TaskCompletionSource<HarborEvent.InteractionRequested>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable questionSubscription = Capture(broker, questionRequested);
        Task<UserQuestionOutcome> question = questions.AskAsync(QuestionRequest(TimeSpan.FromSeconds(5)));
        InteractionRequest questionPayload = (await questionRequested.Task.WaitAsync(TimeSpan.FromSeconds(5))).Request;
        await broker.ReplyQuestionAsync(
            new QuestionReply(session.Id, questionPayload.RequestId, [new QuestionReplyAnswer("approach", ["B"], null)]),
            InteractionBroker.LocalOwnerId);
        UserQuestionOutcome questionOutcome = await question.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(questionOutcome.Status).IsEqualTo(UserQuestionStatus.Answered);
        await Assert.That(questionOutcome.Answers[0].Selected).IsEquivalentTo(new[] { "B" });

        // A primary asker keeps priority over the broker fallback.
        var primary = new PermissionService(
            new Harbor.Registries.Agents.AgentRegistry(),
            NullLogger<PermissionService>.Instance,
            (_, _) => Task.FromResult(new PermissionResponse(PermissionAction.Allow, PersistDecision: false)));
        broker.AttachTo(primary, new UserQuestionService(NullLogger<UserQuestionService>.Instance));
        Result<PermissionResponse> primaryResult = await primary.AskUserAsync(ApprovalRequest());
        await Assert.That(primaryResult.Value.Action).IsEqualTo(PermissionAction.Allow);
    }
}
