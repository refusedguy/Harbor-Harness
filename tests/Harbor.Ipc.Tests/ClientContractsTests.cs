using System.Reflection;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc.Client;
using Harbor.Ipc.InProcess;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Harbor.TestKit;
using MessagePack;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Contract-first IPC slice (I1): role interfaces, new DTOs/codecs, wire
///     append-only tags, handshake version/capabilities, fail-closed new
///     handlers, and masking invariants for provider auth DTOs.
/// </summary>
[NotInParallel("ipc")]
public class ClientContractsTests
{
    private static readonly Guid FixedId = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

    [Test]
    public async Task IHarborClient_AggregatesAllRoles_AndBothClientsImplementThem()
    {
        Type[] roles =
        [
            typeof(IHarborConnection),
            typeof(IHarborRunClient),
            typeof(IHarborSessionClient),
            typeof(IHarborCatalogClient),
            typeof(IHarborInteractionClient),
            typeof(IHarborSettingsClient),
            typeof(IHarborPanelDataClient),
        ];

        Type[] interfaceSet = typeof(IHarborClient).GetInterfaces();
        foreach (Type role in roles)
        {
            await Assert.That(interfaceSet.Contains(role)).IsTrue()
                .Because($"{role.Name} must be part of the IHarborClient facade");
            await Assert.That(role.IsAssignableFrom(typeof(InProcessHarborClient))).IsTrue()
                .Because("InProcessHarborClient is the local role implementation");
            await Assert.That(role.IsAssignableFrom(typeof(IpcHarborClient))).IsTrue()
                .Because("IpcHarborClient is the remote role implementation");
            await Assert.That(role.IsAssignableFrom(typeof(StubHarborClient))).IsTrue()
                .Because("test we know it compiles against the facade");
        }
    }

    [Test]
    public async Task InProcess_NewRoleOperations_AreWired_AndAbsentBrokerStaysFailClosed()
    {
        IServiceProvider sp = TestHost.Build();
        sp.GetRequiredService<IAgentRegistry>().Register(
            AgentDefinition.CodeDefault("test-model", "ollama"));
        await using var client = NewInProcess(sp, includeBroker: false);

        Result<Session> created = await client.CreateSessionAsync("/tmp/ipc-wired", "code", "ollama", "test-model");
        await Assert.That(created.IsSuccess).IsTrue();

        Result<SessionBinding> bind = await client.BindSessionAsync(created.Value.Id);
        await Assert.That(bind.IsSuccess).IsTrue();
        await Assert.That(bind.Value.SessionId).IsEqualTo(created.Value.Id);

        Result<SessionPage> page = await client.ListSessionsPageAsync(new SessionListQuery());
        await Assert.That(page.IsSuccess).IsTrue();
        await Assert.That(page.Value.Sessions.Any(s => s.Id == created.Value.Id)).IsTrue();

        Result<HarborSettings> settings = await client.GetSettingsAsync();
        await Assert.That(settings.IsSuccess).IsTrue();
        await Assert.That(settings.Value.DefaultAgent).IsNotEmpty();

        Result<PanelDataResult> panel = await client.QueryPanelDataAsync(
            new PanelDataQuery(PanelDataKind.Diagnostics));
        await Assert.That(panel.IsSuccess).IsTrue();

        // Without a broker wired into the client, approvals/questions stay
        // explicitly fail-closed instead of claiming success.
        Result<InteractionReplyResult> approval = await client.RespondApprovalAsync(
            new ApprovalReply("s1", "a1", "inv-1", 1, Approved: true, PersistDecision: false));
        Result<InteractionReplyResult> question = await client.RespondQuestionAsync(
            new QuestionReply("s1", "q1", []));
        await Assert.That(approval.IsFailure).IsTrue();
        await Assert.That(approval.Error).Contains(HarborClientErrors.Unsupported);
        await Assert.That(question.IsFailure).IsTrue();
        await Assert.That(question.Error).Contains(HarborClientErrors.Unsupported);

        await Assert.That(client.ConnectionState.IsConnected).IsTrue();
        await Assert.That(client.Handshake).IsNull();
        await Assert.That(client.LastSequence).IsNull();
    }

    [Test]
    public async Task Ipc_Handshake_CarriesProtocolVersionAndHonestCapabilities()
    {
        IServiceProvider sp = TestHost.Build();
        string pipe = TestHost.UniquePipeName("harbor-ipc-contracts-handshake");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            await using var client = new IpcHarborClient(
                pipe, sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>());
            var states = new List<ConnectionStatus>();
            client.ConnectionStateChanged += (_, args) => states.Add(args.Status);

            await client.ConnectAsync();

            DaemonHandshakeInfo? handshake = client.Handshake;
            await Assert.That(handshake).IsNotNull();
            await Assert.That(handshake!.ProtocolVersion).IsEqualTo(HarborProtocol.CurrentVersion);
            await Assert.That(handshake.Capabilities).IsNotNull();
            string[] capabilities = handshake.Capabilities!;
            await Assert.That(capabilities.Contains(HarborProtocol.EventsStream)).IsTrue();
            await Assert.That(capabilities.Contains(HarborProtocol.EventsReplay)).IsTrue();
            await Assert.That(capabilities.Contains(HarborProtocol.SessionPaging)).IsTrue();
            await Assert.That(capabilities.Contains(HarborProtocol.Steering)).IsTrue();
            await Assert.That(capabilities.Contains(HarborProtocol.Settings)).IsTrue();
            await Assert.That(capabilities.Contains(HarborProtocol.PanelData)).IsTrue();
            await Assert.That(capabilities.Contains(HarborProtocol.Interactions)).IsTrue()
                .Because("the test host wires the InteractionBroker, so the daemon actually serves interactions end-to-end");
            await Assert.That(client.ConnectionState.IsConnected).IsTrue();
            await Assert.That(states).Contains(ConnectionStatus.Connected);

            const string secret = "sk-i1-contract-secret-987654321";
            Result<ProviderAuthStatusInfo> setKey = await client.SetProviderApiKeyAsync("openrouter", secret);
            await Assert.That(setKey.IsSuccess).IsTrue();
            await Assert.That(setKey.Value.Configured).IsTrue();
            await Assert.That(setKey.Value.KeyLength).IsEqualTo(secret.Length);
            await Assert.That(setKey.Value.MaskedKey).IsNotNull();
            await Assert.That(setKey.Value.MaskedKey!).DoesNotContain(secret);
            await Assert.That(setKey.Value.ToString()).DoesNotContain(secret);

            Result<InteractionReplyResult> reply = await client.RespondApprovalAsync(
                new ApprovalReply("s1", "a1", "inv-1", 1, Approved: true, PersistDecision: false));
            await Assert.That(reply.IsSuccess).IsTrue();
            await Assert.That(reply.Value.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale)
                .Because("an unknown interaction id is rejected as stale, never accepted");

            await client.DisconnectAsync();
            await Assert.That(client.ConnectionState.Phase).IsEqualTo(ConnectionPhase.Disconnected);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    public async Task InteractionRequestHandlers_FailClosedWithoutBroker_AndRejectStaleWithoutLeakingSecrets()
    {
        IServiceProvider sp = TestHost.Build();
        var logger = new RecordingLogger<RequestDispatcher>();
        RequestDispatcher withoutBroker = TestHost.BuildDispatcher(sp, logger, includeBroker: false);
        RequestDispatcher withBroker = TestHost.BuildDispatcher(sp, logger);

        const string secret = "sk-request-secret-sentinel-12345";
        byte[] questionBytes = QuestionReplyCodec.Serialize(new QuestionReply("s1", "q1", []));
        HarborRequest[] requests =
        [
            new RespondApprovalRequest("s1", "a1", "inv-1", 1, Approved: true, PersistDecision: false),
            new RespondQuestionRequest("s1", "q1", questionBytes),
        ];

        foreach (HarborRequest request in requests)
        {
            HarborResponse response = await withoutBroker.DispatchAsync(request, null, null);
            var error = response as ErrorResponse;
            await Assert.That(error).IsNotNull()
                .Because($"{request.GetType().Name} must stay fail-closed without an InteractionBroker");
            await Assert.That(error!.RequestId).IsEqualTo(request.RequestId);
            await Assert.That(error.Message).StartsWith($"{HarborClientErrors.Unsupported}:{request.GetType().Name}:");
            await Assert.That(error.Message).DoesNotContain(secret);

            HarborResponse staleResponse = await withBroker.DispatchAsync(request, null, null, clientId: "local");
            var staleOk = staleResponse as OkResponse;
            await Assert.That(staleOk).IsNotNull()
                .Because($"{request.GetType().Name} with a broker returns a typed outcome");
            InteractionReplyResult? result = WireCodec.DeserializeDomain<InteractionReplyResult>(staleOk!.Payload);
            await Assert.That(result).IsNotNull();
            await Assert.That(result!.Outcome).IsEqualTo(InteractionReplyOutcomes.Stale);
            await Assert.That(System.Text.Encoding.UTF8.GetString(staleOk.Payload!)).DoesNotContain(secret);
        }

        var keyRequest = new SetProviderApiKeyRequest("openrouter", secret);
        HarborResponse keyResponse = await withBroker.DispatchAsync(keyRequest, null, null);
        var ok = keyResponse as OkResponse;
        await Assert.That(ok).IsNotNull();
        await Assert.That(ok!.Payload).IsNotNull();
        ProviderAuthStatusInfo? status = WireCodec.DeserializeDomain<ProviderAuthStatusInfo>(ok.Payload);
        await Assert.That(status).IsNotNull();
        await Assert.That(status!.Configured).IsTrue();
        await Assert.That(status.ToString()).DoesNotContain(secret);
        await Assert.That(System.Text.Encoding.UTF8.GetString(ok.Payload!)).DoesNotContain(secret);

        foreach (var entry in logger.Entries)
        {
            await Assert.That(entry.Message).DoesNotContain(secret);
            await Assert.That(entry.Exception?.ToString() ?? string.Empty).DoesNotContain(secret);
        }
    }

    [Test]
    public async Task NewWireRequests_RoundTripTypedFieldsAndContainNoJsonElement()
    {
        HarborRequest[] requests =
        [
            new RespondApprovalRequest("s1", "a1", "inv-1", 2, Approved: true, PersistDecision: true),
            new RespondQuestionRequest("s1", "q1", [1, 2, 3]),
            new SteerAgentRequest("s1", "steer me"),
            new BindSessionRequest("s1", "code"),
            new ListSessionsPageRequest(25, "cursor-1", "project-1"),
            new GetSessionStatsRequest("s1"),
            new GetSessionTreeRequest("s1"),
            new ForkSessionRequest("s1", "m1"),
            new RewindSessionRequest("s1", "m1"),
            new RetitleSessionRequest("s1", "New title"),
            new SearchSessionsRequest("needle", 10, "project-1"),
            new GetTranscriptRequest("s1"),
            new GetSettingsRequest(),
            new UpdateSettingsRequest("openrouter", "m1", "code", true, "jsonl", ["p1"], ["s1"], "{}"),
            new GetAuthStatusRequest(),
            new SetProviderApiKeyRequest("openrouter", "sk-raw-request-field"),
            new ClearProviderApiKeyRequest("openrouter"),
            new TestProviderRequest("openrouter"),
            new GetPanelDataRequest((int)PanelDataKind.FileTree, "s1", "/tmp", "c1", 20, "{}"),
        ];

        foreach (HarborRequest request in requests)
        {
            var withId = request with { RequestId = FixedId };
            byte[] bytes = MessagePackSerializer.Serialize(withId);
            HarborRequest back = MessagePackSerializer.Deserialize<HarborRequest>(bytes);
            await Assert.That(back.GetType()).IsEqualTo(withId.GetType());
            await Assert.That(back.RequestId).IsEqualTo(FixedId);

            PropertyInfo[] jsonProperties = back.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType == typeof(System.Text.Json.JsonElement))
                .ToArray();
            await Assert.That(jsonProperties).IsEmpty()
                .Because($"{back.GetType().Name} must not carry JsonElement on the wire");
        }

        var approval = (RespondApprovalRequest)MessagePackSerializer.Deserialize<HarborRequest>(
            MessagePackSerializer.Serialize((HarborRequest)new RespondApprovalRequest(
                "s1", "a1", "inv-1", 2, Approved: true, PersistDecision: true)));
        await Assert.That(approval.SessionId).IsEqualTo("s1");
        await Assert.That(approval.ApprovalId).IsEqualTo("a1");
        await Assert.That(approval.InvocationId).IsEqualTo("inv-1");
        await Assert.That(approval.Generation).IsEqualTo(2);
        await Assert.That(approval.Approved).IsTrue();
        await Assert.That(approval.PersistDecision).IsTrue();

        var update = (UpdateSettingsRequest)MessagePackSerializer.Deserialize<HarborRequest>(
            MessagePackSerializer.Serialize((HarborRequest)new UpdateSettingsRequest(
                "openrouter", "m1", "code", true, "jsonl", ["p1"], ["s1"], "{}")));
        await Assert.That(update.DefaultProvider).IsEqualTo("openrouter");
        await Assert.That(update.EnabledPlugins).IsEquivalentTo(new[] { "p1" });
        await Assert.That(update.EnabledSkills).IsEquivalentTo(new[] { "s1" });

        var panel = (GetPanelDataRequest)MessagePackSerializer.Deserialize<HarborRequest>(
            MessagePackSerializer.Serialize((HarborRequest)new GetPanelDataRequest(
                (int)PanelDataKind.FileTree, "s1", "/tmp", "c1", 20, "{}")));
        await Assert.That(panel.Kind).IsEqualTo((int)PanelDataKind.FileTree);
        await Assert.That(panel.SessionId).IsEqualTo("s1");
        await Assert.That(panel.Path).IsEqualTo("/tmp");
        await Assert.That(panel.Cursor).IsEqualTo("c1");
        await Assert.That(panel.Limit).IsEqualTo(20);
        await Assert.That(panel.ArgsJson).IsEqualTo("{}");

        var setKey = (SetProviderApiKeyRequest)MessagePackSerializer.Deserialize<HarborRequest>(
            MessagePackSerializer.Serialize((HarborRequest)new SetProviderApiKeyRequest(
                "openrouter", "sk-raw-request-field")));
        await Assert.That(setKey.ProviderId).IsEqualTo("openrouter");
        await Assert.That(setKey.ApiKey).IsEqualTo("sk-raw-request-field")
            .Because("the raw key is allowed only as a client->server request field");
    }

    [Test]
    public async Task UnionTags_AreAppendedAfterExistingMax()
    {
        var requestTags = typeof(HarborRequest)
            .GetCustomAttributes(typeof(UnionTagAttribute), inherit: false)
            .Cast<UnionTagAttribute>()
            .ToDictionary(a => a.CaseType!, a => a.Tag);
        await Assert.That(requestTags.Count).IsEqualTo(37);
        await Assert.That(requestTags[typeof(RespondApprovalRequest)]).IsEqualTo(18);
        await Assert.That(requestTags[typeof(RespondQuestionRequest)]).IsEqualTo(19);
        await Assert.That(requestTags[typeof(SteerAgentRequest)]).IsEqualTo(20);
        await Assert.That(requestTags[typeof(BindSessionRequest)]).IsEqualTo(21);
        await Assert.That(requestTags[typeof(GetPanelDataRequest)]).IsEqualTo(36);

        var eventTags = typeof(HarborEventData)
            .GetCustomAttributes(typeof(UnionTagAttribute), inherit: false)
            .Cast<UnionTagAttribute>()
            .ToDictionary(a => a.CaseType!, a => a.Tag);
        await Assert.That(eventTags.Count).IsEqualTo(15);
        await Assert.That(eventTags[typeof(HarborEventInteractionRequested)]).IsEqualTo(14);
        int interactionKind = (int)HarborEventKind.InteractionRequested;
        await Assert.That(interactionKind).IsEqualTo(14);
    }

    [Test]
    public async Task InteractionEvent_MapsAndRoundTripsApprovalAndQuestionPayloads()
    {
        var approval = new HarborEvent.InteractionRequested(
            InteractionRequest.ForApproval(
                "s1", "apr-1", "bash", "rm -rf *", "{\"command\":\"ls\"}",
                ["always-allow"], "inv-1", 2));
        var question = new HarborEvent.InteractionRequested(
            InteractionRequest.ForQuestion(
                "s1", "q-1",
                [
                    new InteractionQuestion(
                        "approach", "Which approach?", "Plan",
                        [new InteractionQuestionOption("A", "first"), new InteractionQuestionOption("B", "second")],
                        MultiSelect: true),
                ],
                TimeSpan.FromSeconds(30)));

        foreach (HarborEvent.InteractionRequested original in new[] { approval, question })
        {
            byte[] bytes = WireCodec.SerializeEventData(HarborEventMapping.ToData(original));
            HarborEventData? data = WireCodec.DeserializeEventData(bytes);
            await Assert.That(data).IsTypeOf<HarborEventInteractionRequested>();
            var decoded = (HarborEvent.InteractionRequested)HarborEventMapping.FromData(data!);
            await Assert.That(decoded.Request.SessionId).IsEqualTo(original.Request.SessionId);
            await Assert.That(decoded.Request.RequestId).IsEqualTo(original.Request.RequestId);
            await Assert.That(decoded.Request.Kind).IsEqualTo(original.Request.Kind);
            await Assert.That(decoded.Request.Permission).IsEqualTo(original.Request.Permission);
            await Assert.That(decoded.Request.Pattern).IsEqualTo(original.Request.Pattern);
            await Assert.That(decoded.Request.ArgsJson).IsEqualTo(original.Request.ArgsJson);
            await Assert.That(decoded.Request.InvocationId).IsEqualTo(original.Request.InvocationId);
            await Assert.That(decoded.Request.Generation).IsEqualTo(original.Request.Generation);
            await Assert.That(decoded.Request.TimeoutMs).IsEqualTo(original.Request.TimeoutMs);
            await Assert.That(decoded.Request.AlwaysOptions ?? Array.Empty<string>())
                .IsEquivalentTo(original.Request.AlwaysOptions ?? Array.Empty<string>());
            await Assert.That(decoded.Request.Questions?.Count ?? 0).IsEqualTo(original.Request.Questions?.Count ?? 0);
            if (decoded.Request.Questions is { Count: > 0 } decodedQuestions
                && original.Request.Questions is { Count: > 0 } originalQuestions)
            {
                await Assert.That(decodedQuestions[0].Id).IsEqualTo(originalQuestions[0].Id);
                await Assert.That(decodedQuestions[0].Question).IsEqualTo(originalQuestions[0].Question);
                await Assert.That(decodedQuestions[0].Header).IsEqualTo(originalQuestions[0].Header);
                await Assert.That(decodedQuestions[0].MultiSelect).IsEqualTo(originalQuestions[0].MultiSelect);
                await Assert.That(decodedQuestions[0].Options?.Count ?? 0)
                    .IsEqualTo(originalQuestions[0].Options?.Count ?? 0);
            }

            byte[] bytes2 = WireCodec.SerializeEventData(HarborEventMapping.ToData(decoded));
            await Assert.That(bytes2.AsSpan().SequenceEqual(bytes)).IsTrue();
        }
    }

    [Test]
    public async Task InteractionReplyAndCodecs_RoundTrip()
    {
        var approvalResult = new InteractionReplyResult(InteractionReplyOutcomes.Accepted, "ok");
        InteractionReplyResult? approvalBack = WireCodec.DeserializeDomain<InteractionReplyResult>(
            WireCodec.SerializeDomain(approvalResult));
        await Assert.That(approvalBack).IsEqualTo(approvalResult);

        var reply = new QuestionReply(
            "s1", "q-1",
            [
                new QuestionReplyAnswer("approach", ["A", "B"], "custom"),
                new QuestionReplyAnswer("free", [], null),
            ]);
        byte[] replyBytes = QuestionReplyCodec.Serialize(reply);
        QuestionReply? replyBack = QuestionReplyCodec.Deserialize(replyBytes);
        await Assert.That(replyBack).IsNotNull();
        await Assert.That(replyBack!.SessionId).IsEqualTo("s1");
        await Assert.That(replyBack.RequestId).IsEqualTo("q-1");
        await Assert.That(replyBack.Aborted).IsFalse();
        await Assert.That(replyBack.Answers.Count).IsEqualTo(2);
        await Assert.That(replyBack.Answers[0].Id).IsEqualTo("approach");
        await Assert.That(replyBack.Answers[0].Selected).IsEquivalentTo(new[] { "A", "B" });
        await Assert.That(replyBack.Answers[0].Custom).IsEqualTo("custom");
        await Assert.That(replyBack.Answers[1].Selected).IsEmpty();
    }

    [Test]
    public async Task ClientDtos_RoundTripThroughTypedCodecs()
    {
        var session = Session.Create("/tmp/test", "code", "openrouter", "m1");
        var page = new SessionPage([session], HasMore: true, NextCursor: "c1");
        SessionPage? pageBack = SessionPageCodec.Deserialize(SessionPageCodec.Serialize(page));
        await Assert.That(pageBack).IsNotNull();
        await Assert.That(pageBack!.Sessions.Count).IsEqualTo(1);
        await Assert.That(pageBack.Sessions[0].Id).IsEqualTo(session.Id);
        await Assert.That(pageBack.HasMore).IsTrue();
        await Assert.That(pageBack.NextCursor).IsEqualTo("c1");

        var metadata = new SessionMetadata(1.25m, 10, 20, 3, 4, 5, 2, TimeSpan.FromSeconds(1), true);
        var stats = new SessionStatsInfo("s1", metadata);
        SessionStatsInfo? statsBack = SessionStatsCodec.Deserialize(SessionStatsCodec.Serialize(stats));
        await Assert.That(statsBack).IsEqualTo(stats);

        var tree = new SessionTreeResult("s1",
        [
            new SessionTreeEntry("s1", null, "Root", 0),
            new SessionTreeEntry("s2", "s1", "Child", 1),
        ]);
        SessionTreeResult? treeBack = SessionTreeCodec.Deserialize(SessionTreeCodec.Serialize(tree));
        await Assert.That(treeBack).IsNotNull();
        await Assert.That(treeBack!.RootSessionId).IsEqualTo("s1");
        await Assert.That(treeBack.Entries.Count).IsEqualTo(2);
        await Assert.That(treeBack.Entries[0]).IsEqualTo(tree.Entries[0]);
        await Assert.That(treeBack.Entries[1]).IsEqualTo(tree.Entries[1]);

        var transcript = new SessionTranscriptResult(
            [TestMessages.User("hello", id: "m1", sessionId: "s1")],
            UnreadableRecordCount: 1,
            IsTailTruncated: true,
            UnclosedToolCallIds: ["tc1"]);
        SessionTranscriptResult? transcriptBack = SessionTranscriptCodec.Deserialize(
            SessionTranscriptCodec.Serialize(transcript));
        await Assert.That(transcriptBack).IsNotNull();
        await Assert.That(transcriptBack!.Messages.Count).IsEqualTo(1);
        await Assert.That(transcriptBack.UnreadableRecordCount).IsEqualTo(1);
        await Assert.That(transcriptBack.IsTailTruncated).IsTrue();
        await Assert.That(transcriptBack.UnclosedToolCallIds).IsEquivalentTo(new[] { "tc1" });

        var binding = new SessionBinding("s1", "code", "m1", "openrouter", "lease-1", 3);
        await Assert.That(WireCodec.DeserializeDomain<SessionBinding>(WireCodec.SerializeDomain(binding)))
            .IsEqualTo(binding);

        var settings = new HarborSettings("openrouter", "m1", "code", true, "jsonl", ["p1"], ["s1"], "{}");
        HarborSettings? settingsBack = WireCodec.DeserializeDomain<HarborSettings>(
            WireCodec.SerializeDomain(settings));
        await Assert.That(settingsBack).IsNotNull();
        await Assert.That(settingsBack!.DefaultProvider).IsEqualTo("openrouter");
        await Assert.That(settingsBack.DefaultModel).IsEqualTo("m1");
        await Assert.That(settingsBack.DefaultAgent).IsEqualTo("code");
        await Assert.That(settingsBack.OnboardingCompleted).IsTrue();
        await Assert.That(settingsBack.StorageBackend).IsEqualTo("jsonl");
        await Assert.That(settingsBack.EnabledPlugins).IsEquivalentTo(new[] { "p1" });
        await Assert.That(settingsBack.EnabledSkills).IsEquivalentTo(new[] { "s1" });
        await Assert.That(settingsBack.PermissionsJson).IsEqualTo("{}");

        var testResult = new ProviderTestResult("openrouter", true, "m1", 12, null);
        await Assert.That(WireCodec.DeserializeDomain<ProviderTestResult>(WireCodec.SerializeDomain(testResult)))
            .IsEqualTo(testResult);

        var panel = new PanelDataResult((int)PanelDataKind.SessionUsage, "{}", "c1", false);
        PanelDataResult? panelBack = WireCodec.DeserializeDomain<PanelDataResult>(
            WireCodec.SerializeDomain(panel));
        await Assert.That(panelBack).IsNotNull();
        await Assert.That(panelBack!.Kind).IsEqualTo(PanelDataKind.SessionUsage);
        await Assert.That(panelBack.DataJson).IsEqualTo("{}");
        await Assert.That(panelBack.Cursor).IsEqualTo("c1");
    }

    [Test]
    public async Task AuthStatus_IsMaskedAndContainsNoRawKeyField()
    {
        const string secret = "sk-auth-secret-sentinel-55555";
        var snapshot = new AuthStatusSnapshot(
        [
            new ProviderAuthStatusInfo("openrouter", Configured: true, MaskedKey: "sk-...55555", KeyLength: 31, Source: "config"),
            new ProviderAuthStatusInfo("ollama", Configured: false, MaskedKey: null, KeyLength: 0, Source: null),
        ]);

        byte[] bytes = AuthStatusCodec.Serialize(snapshot);
        string payload = System.Text.Encoding.UTF8.GetString(bytes);
        await Assert.That(payload).DoesNotContain(secret);

        AuthStatusSnapshot? back = AuthStatusCodec.Deserialize(bytes);
        await Assert.That(back).IsNotNull();
        await Assert.That(back!.Providers.Count).IsEqualTo(2);
        await Assert.That(back.Providers[0]).IsEqualTo(snapshot.Providers[0]);
        await Assert.That(back.Providers[1]).IsEqualTo(snapshot.Providers[1]);

        string[] allowedProperties = ["ProviderId", "Configured", "MaskedKey", "KeyLength", "Source"];
        PropertyInfo[] properties = typeof(ProviderAuthStatusInfo).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (PropertyInfo property in properties)
        {
            await Assert.That(allowedProperties).Contains(property.Name)
                .Because("masked auth status may only expose masked metadata, never a raw key property");
        }
    }

    private static InProcessHarborClient NewInProcess(IServiceProvider sp, bool includeBroker = true) =>
        new(
            sp.GetRequiredService<IAgent>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<IProviderRegistry>(),
            sp.GetRequiredService<IToolRegistry>(),
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<ILogger<InProcessHarborClient>>(),
            operations: sp.GetService<Harbor.Ipc.Operations.HarborDaemonOperations>(),
            broker: includeBroker ? sp.GetService<Harbor.Ipc.Operations.InteractionBroker>() : null);

}
