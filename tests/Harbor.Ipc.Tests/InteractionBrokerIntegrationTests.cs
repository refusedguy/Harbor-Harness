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
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Harbor.Ipc.Transport;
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

    private static ApprovalReply ApprovalReply(InteractionRequest payload, bool approved) =>
        new(
            payload.SessionId,
            payload.RequestId,
            payload.InvocationId ?? string.Empty,
            payload.Generation,
            Approved: approved,
            PersistDecision: false);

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
            ApprovalReply(approvalPayload, approved: true));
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
    public async Task Ipc_Client_BrokerReply_RoundTrip()
    {
        IServiceProvider sp = TestHost.Build();
        sp.GetRequiredService<IAgentRegistry>().Register(AgentDefinition.CodeDefault("test-model", "ollama"));
        InteractionBroker broker = sp.GetRequiredService<InteractionBroker>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-interactions-client");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            ILoggerFactory lf = sp.GetRequiredService<ILoggerFactory>();
            await using var client = new IpcHarborClient(pipe, lf.CreateLogger<IpcHarborClient>());
            await client.ConnectAsync();

            Result<Session> created = await client.CreateSessionAsync("/tmp/interaction-client", "code", "ollama", "test-model");
            await Assert.That(created.IsSuccess).IsTrue();
            Result<SessionBinding> bind = await client.BindSessionAsync(created.Value.Id);
            await Assert.That(bind.IsSuccess).IsTrue();

            var requestedTcs = new TaskCompletionSource<HarborEvent.InteractionRequested>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable subscription = broker.Subscribe((requested, _, _) =>
            {
                requestedTcs.TrySetResult(requested);
                return ValueTask.FromResult(true);
            });

            Task<PermissionResponse> ask = broker.AskApprovalAsync(ApprovalRequest());
            InteractionRequest payload = (await requestedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10))).Request;
            Result<InteractionReplyResult> reply = await client.RespondApprovalAsync(
                ApprovalReply(payload, approved: true));
            await Assert.That(reply.IsSuccess).IsTrue();
            await Assert.That(reply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
            PermissionResponse response = await ask.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(response.Action).IsEqualTo(PermissionAction.Allow);

            Result<InteractionReplyResult> duplicate = await client.RespondApprovalAsync(
                ApprovalReply(payload, approved: false));
            await Assert.That(duplicate.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyDecided);
        }
        finally
        {
            await server.StopAsync();
        }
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
            await using RawClient owner = await RawClient.ConnectAsync(pipe, lf);
            await owner.SubscribeAsync();
            Session session = await owner.CreateAndBindAsync("/tmp/interaction-remote");

            await using RawClient outsider = await RawClient.ConnectAsync(pipe, lf);
            await outsider.SubscribeAsync();

            Task<PermissionResponse> ownerAsk = broker.AskApprovalAsync(ApprovalRequest());
            InteractionRequest payload = (await owner.NextInteractionAsync(TimeSpan.FromSeconds(10))).Request;
            await Assert.That(payload.SessionId).IsEqualTo(session.Id);
            await Assert.That(payload.InvocationId).IsEqualTo("inv-3");
            await Assert.That(payload.Generation).IsEqualTo(2);

            await Assert.That(await outsider.HasInteractionAsync(TimeSpan.FromMilliseconds(500))).IsFalse();

            InteractionReplyResult crossReply = await outsider.ReplyApprovalAsync(ApprovalReply(payload, approved: true));
            await Assert.That(crossReply.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
            await Assert.That(broker.PendingCount).IsEqualTo(1);

            InteractionReplyResult ownerReply = await owner.ReplyApprovalAsync(ApprovalReply(payload, approved: true));
            await Assert.That(ownerReply.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
            PermissionResponse approval = await ownerAsk.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(approval.Action).IsEqualTo(PermissionAction.Allow);

            InteractionReplyResult duplicate = await owner.ReplyApprovalAsync(ApprovalReply(payload, approved: false));
            await Assert.That(duplicate.Outcome).IsEqualTo(InteractionReplyOutcomes.AlreadyDecided);

            Task<UserQuestionOutcome> questionAsk = broker.AskQuestionAsync(QuestionRequest());
            InteractionRequest questionPayload = (await owner.NextInteractionAsync(TimeSpan.FromSeconds(10))).Request;
            await Assert.That(questionPayload.Kind).IsEqualTo(InteractionRequestKind.Question);
            await Assert.That(await outsider.HasInteractionAsync(TimeSpan.FromMilliseconds(300))).IsFalse();

            InteractionReplyResult questionReply = await owner.ReplyQuestionAsync(
                new QuestionReply(
                    questionPayload.SessionId,
                    questionPayload.RequestId,
                    [new QuestionReplyAnswer("approach", ["A"], null)]));
            await Assert.That(questionReply.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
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
            await using (RawClient first = await RawClient.ConnectAsync(pipe, lf))
            {
                await first.SubscribeAsync();
                sessionId = (await first.CreateAndBindAsync("/tmp/interaction-reconnect")).Id;

                Task<PermissionResponse> ask = broker.AskApprovalAsync(ApprovalRequest());
                oldPayload = (await first.NextInteractionAsync(TimeSpan.FromSeconds(10))).Request;

                // Dropping the owner connection fails the pending approval closed (Deny).
                await first.DisposeAsync();
                PermissionResponse denied = await ask.WaitAsync(TimeSpan.FromSeconds(10));
                await Assert.That(denied.Action).IsEqualTo(PermissionAction.Deny);
                await Assert.That(broker.PendingCount).IsEqualTo(0);
            }

            await using RawClient reconnected = await RawClient.ConnectAsync(pipe, lf);
            await reconnected.SubscribeAsync();
            Result<SessionBinding> rebound = Result.Failure<SessionBinding>("not bound");
            for (int attempt = 0; attempt < 20 && rebound.IsFailure; attempt++)
            {
                rebound = await reconnected.BindAsync(sessionId);
                if (rebound.IsFailure)
                {
                    await Task.Delay(50);
                }
            }

            await Assert.That(rebound.IsSuccess).IsTrue();

            // A reply to the failed pre-disconnect interaction is still rejected.
            InteractionReplyResult oldReply = await reconnected.ReplyApprovalAsync(
                ApprovalReply(oldPayload, approved: true));
            await Assert.That(oldReply.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);

            // The current lease owner receives and answers new interactions.
            Task<PermissionResponse> newAsk = broker.AskApprovalAsync(ApprovalRequest());
            InteractionRequest newPayload = (await reconnected.NextInteractionAsync(TimeSpan.FromSeconds(10))).Request;
            InteractionReplyResult newReply = await reconnected.ReplyApprovalAsync(
                ApprovalReply(newPayload, approved: true));
            await Assert.That(newReply.Outcome).IsEqualTo(InteractionReplyOutcomes.Accepted);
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
            await Assert.That(client.Handshake!.Capabilities!).DoesNotContain(HarborProtocol.Interactions);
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

    private sealed class RawClient : IAsyncDisposable
    {
        private int _disposed;

        private RawClient(ClientPipeTransport transport, MessagePackRpcClient rpc)
        {
            Transport = transport;
            Rpc = rpc;
        }

        public ClientPipeTransport Transport { get; }

        public MessagePackRpcClient Rpc { get; }

        public static async Task<RawClient> ConnectAsync(string pipe, ILoggerFactory loggerFactory)
        {
            var transport = new ClientPipeTransport(pipe, loggerFactory.CreateLogger<ClientPipeTransport>());
            var rpc = new MessagePackRpcClient(transport, loggerFactory.CreateLogger<MessagePackRpcClient>());
            await rpc.ConnectAsync();
            return new RawClient(transport, rpc);
        }

        public async Task SubscribeAsync()
        {
            HarborResponse ack = await Rpc.SendAsync(new SubscribeToEventsRequest());
            await Assert.That(ack).IsTypeOf<OkResponse>();
        }

        public async Task<Session> CreateAndBindAsync(string directory)
        {
            HarborResponse created = await Rpc.SendAsync(
                new CreateSessionRequest(directory, "code", "ollama", "test-model"));
            await Assert.That(created).IsTypeOf<OkResponse>();
            Session session = WireCodec.DeserializeDomain<Session>(((OkResponse)created).Payload)!;
            Result<SessionBinding> bind = await BindAsync(session.Id);
            await Assert.That(bind.IsSuccess).IsTrue();
            return session;
        }

        public async Task<Result<SessionBinding>> BindAsync(string sessionId)
        {
            HarborResponse response = await Rpc.SendAsync(new BindSessionRequest(sessionId, "code"));
            if (response is ErrorResponse error)
            {
                return Result.Failure<SessionBinding>(error.Message);
            }

            SessionBinding? binding = WireCodec.DeserializeDomain<SessionBinding>(((OkResponse)response).Payload);
            return binding is null
                ? Result.Failure<SessionBinding>("Invalid session binding payload.")
                : Result.Success(binding);
        }

        public async Task<HarborEvent.InteractionRequested> NextInteractionAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                while (true)
                {
                    if (!await Rpc.EventFrames.WaitToReadAsync(cts.Token).ConfigureAwait(false))
                    {
                        throw new TimeoutException("Event stream completed before the interaction arrived.");
                    }

                    while (Rpc.EventFrames.TryRead(out EventFrame frame))
                    {
                        if (frame.Event is HarborEvent.InteractionRequested interaction)
                        {
                            return interaction;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException(
                    $"Timed out after {timeout.TotalSeconds:0}s waiting for an interaction event.");
            }
        }

        public async Task<bool> HasInteractionAsync(TimeSpan window)
        {
            try
            {
                _ = await NextInteractionAsync(window).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public async Task<InteractionReplyResult> ReplyApprovalAsync(ApprovalReply reply)
        {
            HarborResponse response = await Rpc.SendAsync(
                new RespondApprovalRequest(
                    reply.SessionId,
                    reply.ApprovalId,
                    reply.InvocationId,
                    reply.Generation,
                    reply.Approved,
                    reply.PersistDecision));
            return ReadReply(response);
        }

        public async Task<InteractionReplyResult> ReplyQuestionAsync(QuestionReply reply)
        {
            byte[] bytes = QuestionReplyCodec.Serialize(reply);
            HarborResponse response = await Rpc.SendAsync(
                new RespondQuestionRequest(reply.SessionId, reply.RequestId, bytes));
            return ReadReply(response);
        }

        private static InteractionReplyResult ReadReply(HarborResponse response)
        {
            if (response is ErrorResponse error)
            {
                throw new InvalidOperationException($"Interaction reply failed: {error.Message}");
            }

            InteractionReplyResult? result = WireCodec.DeserializeDomain<InteractionReplyResult>(
                ((OkResponse)response).Payload);
            return result ?? throw new InvalidOperationException("Invalid interaction reply payload.");
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await Rpc.DisposeAsync().ConfigureAwait(false);
            await Transport.DisposeAsync().ConfigureAwait(false);
        }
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
