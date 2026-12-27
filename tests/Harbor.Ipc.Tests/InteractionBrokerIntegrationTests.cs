using System.Text.Json;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Interaction;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Interaction;
using Harbor.Application.Permissions;
using Harbor.Ipc.Client;
using Harbor.Ipc.InProcess;
using Harbor.Ipc.Operations;
using Harbor.Ipc.Server;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>
///     ADR-088 I3 local/remote parity and owner routing: the same broker
///     drives in-process and IPC clients, InteractionRequested reaches only
///     the session owner, replies are validated against the owner connection,
///     and disconnect fails closed before a reconnecting owner can take new
///     interactions.
/// </summary>
[NotInParallel("ipc")]
public class InteractionBrokerIntegrationTests
{
    private static PermissionRequest ApprovalRequest()
    {
        using JsonDocument document = JsonDocument.Parse("""{"path":"notes.txt"}""");
        return new PermissionRequest(
            "write",
            "*",
            document.RootElement.Clone(),
            ["allow", "deny"],
            "inv-3",
            2);
    }

    private static UserQuestionRequest QuestionRequest() =>
        new(
            [new UserQuestion("approach", "Which approach?", "Plan", [new UserQuestionOption("A", "first")])],
            TimeSpan.FromSeconds(10));

    [Test]
    [Timeout(60_000)]
    public async Task InProcess_Client_Broker_ApprovalAndQuestion_RoundTrip()
    {
        IServiceProvider sp = TestHost.Build();
        sp.GetRequiredService<IAgentRegistry>().Register(AgentDefinition.CodeDefault("test-model", "ollama"));
        InteractionBroker broker = sp.GetRequiredService<InteractionBroker>();
        await using var client = NewInProcess(sp, broker);
        await using var pump = new EventPump(client);

        await client.SubscriptionReady.WaitAsync(TimeSpan.FromSeconds(5));
        await WarmupInProcessAsync(sp, pump);

        Result<Session> created = await client.CreateSessionAsync("/tmp/interaction-local", "code", "ollama", "test-model");
        await Assert.That(created.IsSuccess).IsTrue();
        Result<SessionBinding> bind = await client.BindSessionAsync(created.Value.Id);
        await Assert.That(bind.IsSuccess).IsTrue();

        var permissions = sp.GetRequiredService<PermissionService>();
        Task<Result<PermissionResponse>> approvalAsk = permissions.AskUserAsync(ApprovalRequest());
        HarborEvent.InteractionRequested approvalEvent = (HarborEvent.InteractionRequested)await pump.NextAsync(
            evt => evt is HarborEvent.InteractionRequested,
            TimeSpan.FromSeconds(10));
        InteractionRequest approvalPayload = approvalEvent.Request;
        await Assert.That(approvalPayload.Kind).IsEqualTo(InteractionRequestKind.Approval);
        await Assert.That(approvalPayload.SessionId).IsEqualTo(created.Value.Id);

        Result<InteractionReplyResult> approvalReply = await client.RespondApprovalAsync(
            new ApprovalReply(
                approvalPayload.SessionId,
                approvalPayload.RequestId,
                approvalPayload.InvocationId ?? string.Empty,
                approvalPayload.Generation,
                Approved: true,
                PersistDecision: false));
        await Assert.That(approvalReply.IsSuccess).IsTrue();
        await Assert.That(approvalReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
        Result<PermissionResponse> approvalResult = await approvalAsk.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(approvalResult.IsSuccess).IsTrue();
        await Assert.That(approvalResult.Value.Action).IsEqualTo(PermissionAction.Allow);

        var questions = sp.GetRequiredService<IUserQuestionService>();
        Task<UserQuestionOutcome> questionAsk = questions.AskAsync(QuestionRequest());
        HarborEvent.InteractionRequested questionEvent = (HarborEvent.InteractionRequested)await pump.NextAsync(
            evt => evt is HarborEvent.InteractionRequested,
            TimeSpan.FromSeconds(10));
        InteractionRequest questionPayload = questionEvent.Request;
        await Assert.That(questionPayload.Kind).IsEqualTo(InteractionRequestKind.Question);

        Result<InteractionReplyResult> questionReply = await client.RespondQuestionAsync(
            new QuestionReply(
                questionPayload.SessionId,
                questionPayload.RequestId,
                [new QuestionReplyAnswer("approach", ["A"], null)]));
        await Assert.That(questionReply.IsSuccess).IsTrue();
        await Assert.That(questionReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
        UserQuestionOutcome questionOutcome = await questionAsk.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(questionOutcome.Status).IsEqualTo(UserQuestionStatus.Answered);
        await Assert.That(questionOutcome.Answers[0].Selected).IsEquivalentTo(new[] { "A" });
    }

    [Test]
    [Timeout(60_000)]
    public async Task Ipc_OwnerOnly_ApprovalAndQuestion_RoundTrip_AndSecondClientRejected()
    {
        IServiceProvider sp = TestHost.Build();
        sp.GetRequiredService<IAgentRegistry>().Register(AgentDefinition.CodeDefault("test-model", "ollama"));
        InteractionBroker broker = sp.GetRequiredService<InteractionBroker>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-interactions-owner");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            ILoggerFactory lf = sp.GetRequiredService<ILoggerFactory>();
            await using var owner = new IpcHarborClient(pipe, lf.CreateLogger<IpcHarborClient>());
            await owner.ConnectAsync();
            await using var ownerPump = new EventPump(owner);
            await server.SubscriptionReady.WaitAsync(TimeSpan.FromSeconds(10));
            await WarmupIpcAsync(sp, ownerPump);

            Result<Session> created = await owner.CreateSessionAsync("/tmp/interaction-remote", "code", "ollama", "test-model");
            await Assert.That(created.IsSuccess).IsTrue();
            Result<SessionBinding> bind = await owner.BindSessionAsync(created.Value.Id);
            await Assert.That(bind.IsSuccess).IsTrue();

            await using var outsider = new IpcHarborClient(pipe, lf.CreateLogger<IpcHarborClient>());
            await outsider.ConnectAsync();
            await using var outsiderPump = new EventPump(outsider);
            await WarmupIpcAsync(sp, outsiderPump);

            Task<PermissionResponse> ownerAsk = broker.AskApprovalAsync(ApprovalRequest());
            HarborEvent.InteractionRequested ownerEvent = (HarborEvent.InteractionRequested)await ownerPump.NextAsync(
                evt => evt is HarborEvent.InteractionRequested,
                TimeSpan.FromSeconds(10));
            InteractionRequest payload = ownerEvent.Request;
            await Assert.That(payload.SessionId).IsEqualTo(created.Value.Id);
            await Assert.That(payload.InvocationId).IsEqualTo("inv-3");
            await Assert.That(payload.Generation).IsEqualTo(2);

            await Assert.That(await outsiderPump.HasAsync(
                evt => evt is HarborEvent.InteractionRequested,
                TimeSpan.FromMilliseconds(500))).IsFalse();

            Result<InteractionReplyResult> crossReply = await outsider.RespondApprovalAsync(
                new ApprovalReply(
                    payload.SessionId,
                    payload.RequestId,
                    payload.InvocationId ?? string.Empty,
                    payload.Generation,
                    Approved: true,
                    PersistDecision: false));
            await Assert.That(crossReply.IsSuccess).IsTrue();
            await Assert.That(crossReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
            await Assert.That(broker.PendingCount).IsEqualTo(1);

            Result<InteractionReplyResult> ownerReply = await owner.RespondApprovalAsync(
                new ApprovalReply(
                    payload.SessionId,
                    payload.RequestId,
                    payload.InvocationId ?? string.Empty,
                    payload.Generation,
                    Approved: true,
                    PersistDecision: false));
            await Assert.That(ownerReply.IsSuccess).IsTrue();
            await Assert.That(ownerReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
            PermissionResponse approval = await ownerAsk.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(approval.Action).IsEqualTo(PermissionAction.Allow);

            Result<InteractionReplyResult> duplicate = await owner.RespondApprovalAsync(
                new ApprovalReply(
                    payload.SessionId,
                    payload.RequestId,
                    payload.InvocationId ?? string.Empty,
                    payload.Generation,
                    Approved: false,
                    PersistDecision: false));
            await Assert.That(duplicate.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyDecided);

            Task<UserQuestionOutcome> questionAsk = broker.AskQuestionAsync(QuestionRequest());
            HarborEvent.InteractionRequested questionEvent = (HarborEvent.InteractionRequested)await ownerPump.NextAsync(
                evt => evt is HarborEvent.InteractionRequested,
                TimeSpan.FromSeconds(10));
            InteractionRequest questionPayload = questionEvent.Request;
            await Assert.That(questionPayload.Kind).IsEqualTo(InteractionRequestKind.Question);
            await Assert.That(await outsiderPump.HasAsync(
                evt => evt is HarborEvent.InteractionRequested,
                TimeSpan.FromMilliseconds(300))).IsFalse();

            Result<InteractionReplyResult> questionReply = await owner.RespondQuestionAsync(
                new QuestionReply(
                    questionPayload.SessionId,
                    questionPayload.RequestId,
                    [new QuestionReplyAnswer("approach", ["A"], null)]));
            await Assert.That(questionReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
            UserQuestionOutcome question = await questionAsk.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(question.Status).IsEqualTo(UserQuestionStatus.Answered);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    [Timeout(60_000)]
    public async Task Ipc_Disconnect_FailsClosed_AndReconnectOwnerGetsNewInteractionsOnly()
    {
        IServiceProvider sp = TestHost.Build();
        sp.GetRequiredService<IAgentRegistry>().Register(AgentDefinition.CodeDefault("test-model", "ollama"));
        InteractionBroker broker = sp.GetRequiredService<InteractionBroker>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-interactions-reconnect");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            ILoggerFactory lf = sp.GetRequiredService<ILoggerFactory>();
            string sessionId;
            InteractionRequest oldPayload;
            await using (var first = new IpcHarborClient(pipe, lf.CreateLogger<IpcHarborClient>()))
            {
                await first.ConnectAsync();
                await using var firstPump = new EventPump(first);
                await server.SubscriptionReady.WaitAsync(TimeSpan.FromSeconds(10));
                await WarmupIpcAsync(sp, firstPump);

                Result<Session> created = await first.CreateSessionAsync("/tmp/interaction-reconnect", "code", "ollama", "test-model");
                sessionId = created.Value.Id;
                Result<SessionBinding> bind = await first.BindSessionAsync(sessionId);
                await Assert.That(bind.IsSuccess).IsTrue();

                Task<PermissionResponse> ask = broker.AskApprovalAsync(ApprovalRequest());
                HarborEvent.InteractionRequested requested = (HarborEvent.InteractionRequested)await firstPump.NextAsync(
                    evt => evt is HarborEvent.InteractionRequested,
                    TimeSpan.FromSeconds(10));
                oldPayload = requested.Request;

                // Dropping the owner connection fails the pending approval closed (Deny).
                await first.DisposeAsync();
                PermissionResponse denied = await ask.WaitAsync(TimeSpan.FromSeconds(10));
                await Assert.That(denied.Action).IsEqualTo(PermissionAction.Deny);
                await Assert.That(broker.PendingCount).IsEqualTo(0);
            }

            await using var reconnected = new IpcHarborClient(pipe, lf.CreateLogger<IpcHarborClient>());
            await reconnected.ConnectAsync();
            await using var reconnectPump = new EventPump(reconnected);
            await WarmupIpcAsync(sp, reconnectPump);

            Result<SessionBinding> rebound = Result.Failure<SessionBinding>("not bound");
            for (int attempt = 0; attempt < 20 && rebound.IsFailure; attempt++)
            {
                rebound = await reconnected.BindSessionAsync(sessionId);
                if (rebound.IsFailure)
                {
                    await Task.Delay(50);
                }
            }

            await Assert.That(rebound.IsSuccess).IsTrue();

            // A reply to the failed pre-disconnect interaction is still rejected.
            Result<InteractionReplyResult> oldReply = await reconnected.RespondApprovalAsync(
                new ApprovalReply(
                    oldPayload.SessionId,
                    oldPayload.RequestId,
                    oldPayload.InvocationId ?? string.Empty,
                    oldPayload.Generation,
                    Approved: true,
                    PersistDecision: false));
            await Assert.That(oldReply.IsSuccess).IsTrue();
            await Assert.That(oldReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);

            // The current lease owner receives and answers new interactions.
            Task<PermissionResponse> newAsk = broker.AskApprovalAsync(ApprovalRequest());
            HarborEvent.InteractionRequested newEvent = (HarborEvent.InteractionRequested)await reconnectPump.NextAsync(
                evt => evt is HarborEvent.InteractionRequested,
                TimeSpan.FromSeconds(10));
            InteractionRequest newPayload = newEvent.Request;
            Result<InteractionReplyResult> newReply = await reconnected.RespondApprovalAsync(
                new ApprovalReply(
                    newPayload.SessionId,
                    newPayload.RequestId,
                    newPayload.InvocationId ?? string.Empty,
                    newPayload.Generation,
                    Approved: true,
                    PersistDecision: false));
            await Assert.That(newReply.IsSuccess).IsTrue();
            await Assert.That(newReply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
            PermissionResponse allowed = await newAsk.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(allowed.Action).IsEqualTo(PermissionAction.Allow);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    [Timeout(60_000)]
    public async Task Ipc_Handshake_OmitsInteractions_WhenBrokerIsAbsent()
    {
        IServiceProvider sp = TestHost.Build(includeBroker: false);
        string pipe = TestHost.UniquePipeName("harbor-ipc-no-broker");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            ILoggerFactory lf = sp.GetRequiredService<ILoggerFactory>();
            await using var client = new IpcHarborClient(pipe, lf.CreateLogger<IpcHarborClient>());
            await client.ConnectAsync();
            await Assert.That(client.Handshake).IsNotNull();
            await Assert.That(client.Handshake!.Capabilities).IsNotNull();
            await Assert.That(client.Handshake!.Capabilities!).DoesNotContain(Harbor.Ipc.Protocol.HarborProtocol.Interactions);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    private static InProcessHarborClient NewInProcess(IServiceProvider sp, InteractionBroker? broker) =>
        new(
            sp.GetRequiredService<IAgent>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<Harbor.Abstractions.Providers.IProviderRegistry>(),
            sp.GetRequiredService<Harbor.Abstractions.Tools.IToolRegistry>(),
            sp.GetRequiredService<Harbor.Abstractions.Events.IEventBus>(),
            sp.GetRequiredService<ILogger<InProcessHarborClient>>(),
            operations: sp.GetService<HarborDaemonOperations>(),
            broker: broker);

    private static async Task WarmupInProcessAsync(IServiceProvider sp, EventPump pump)
    {
        await sp.GetRequiredService<Harbor.Abstractions.Events.IEventBus>()
            .PublishAsync(TestEvents.TurnStart(-1));
        _ = await pump.NextAsync(evt => evt is HarborEvent.TurnStart, TimeSpan.FromSeconds(5));
    }

    private static async Task WarmupIpcAsync(IServiceProvider sp, EventPump pump)
    {
        await sp.GetRequiredService<Harbor.Abstractions.Events.IEventBus>()
            .PublishAsync(TestEvents.TurnStart(-2));
        _ = await pump.NextAsync(evt => evt is HarborEvent.TurnStart, TimeSpan.FromSeconds(5));
    }

    private sealed class EventPump : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
        private readonly Task _pump;

        public EventPump(IHarborClient client)
        {
            _pump = Task.Run(async () =>
            {
                try
                {
                    await foreach (HarborEvent evt in client.SubscribeToEventsAsync(_cts.Token).ConfigureAwait(false))
                    {
                        await _events.Writer.WriteAsync(evt, _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception)
                {
                }
                finally
                {
                    _events.Writer.TryComplete();
                }
            });
        }

        public async Task<HarborEvent> NextAsync(Func<HarborEvent, bool> predicate, TimeSpan timeout)
        {
            using var timeoutCts = new CancellationTokenSource(timeout);
            while (true)
            {
                HarborEvent evt;
                try
                {
                    evt = await _events.Reader.ReadAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0}s waiting for the expected HarborEvent.");
                }

                if (predicate(evt))
                {
                    return evt;
                }
            }
        }

        public async Task<bool> HasAsync(Func<HarborEvent, bool> predicate, TimeSpan window)
        {
            try
            {
                _ = await NextAsync(predicate, window).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try
            {
                await _pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            _cts.Dispose();
        }
    }
}
