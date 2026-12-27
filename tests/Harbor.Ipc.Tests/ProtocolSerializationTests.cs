using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using MessagePack;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Tests that every <see cref="HarborRequest" /> and
///     <see cref="HarborResponse" /> subtype round-trips through
///     MessagePack serialization without losing data. This catches
///     <c>[Key]</c> ordering bugs and missing <c>[UnionTag]</c> tags early
///     — long before they reach a non-.NET client.
/// </summary>
[NotInParallel("ipc")]
    public class ProtocolSerializationTests
{
    /// <summary>
    ///     Every concrete HarborRequest subtype must round-trip through
    ///     MessagePack serialize → deserialize as the abstract base type.
    /// </summary>
    [Test]
    [Arguments(typeof(StartAgentRequest))]
    [Arguments(typeof(AbortAgentRequest))]
    [Arguments(typeof(SendPromptRequest))]
    [Arguments(typeof(CreateSessionRequest))]
    [Arguments(typeof(ListSessionsRequest))]
    [Arguments(typeof(GetSessionRequest))]
    [Arguments(typeof(DeleteSessionRequest))]
    [Arguments(typeof(UpdateSessionRequest))]
    [Arguments(typeof(GetMessagesRequest))]
    [Arguments(typeof(GetMessagesPageRequest))]
    [Arguments(typeof(ListAgentsRequest))]
    [Arguments(typeof(ListProvidersRequest))]
    [Arguments(typeof(ListModelsRequest))]
    [Arguments(typeof(ListToolsRequest))]
    [Arguments(typeof(SubscribeToEventsRequest))]
    [Arguments(typeof(ConnectRequest))]
    [Arguments(typeof(DisconnectRequest))]
    [Arguments(typeof(PskAuthRequest))]
    [Arguments(typeof(RespondApprovalRequest))]
    [Arguments(typeof(RespondQuestionRequest))]
    [Arguments(typeof(SteerAgentRequest))]
    [Arguments(typeof(BindSessionRequest))]
    [Arguments(typeof(ListSessionsPageRequest))]
    [Arguments(typeof(GetSessionStatsRequest))]
    [Arguments(typeof(GetSessionTreeRequest))]
    [Arguments(typeof(ForkSessionRequest))]
    [Arguments(typeof(RewindSessionRequest))]
    [Arguments(typeof(RetitleSessionRequest))]
    [Arguments(typeof(SearchSessionsRequest))]
    [Arguments(typeof(GetTranscriptRequest))]
    [Arguments(typeof(GetSettingsRequest))]
    [Arguments(typeof(UpdateSettingsRequest))]
    [Arguments(typeof(GetAuthStatusRequest))]
    [Arguments(typeof(SetProviderApiKeyRequest))]
    [Arguments(typeof(ClearProviderApiKeyRequest))]
    [Arguments(typeof(TestProviderRequest))]
    [Arguments(typeof(GetPanelDataRequest))]
    public async Task Request_Subtype_RoundTrips_Through_MessagePack(Type requestType)
    {
        // Construct via parameterless or default-arg constructor.
        var request = (HarborRequest?)Activator.CreateInstance(requestType, true)
            ?? throw new InvalidOperationException($"Could not construct {requestType.Name}");

        byte[] bytes = MessagePackSerializer.Serialize((HarborRequest)request);
        HarborRequest deserialized = MessagePackSerializer.Deserialize<HarborRequest>(bytes);

        await Assert.That(deserialized).IsNotNull();
        await Assert.That(deserialized.GetType()).IsEqualTo(requestType);
        await Assert.That(deserialized.RequestId).IsEqualTo(request.RequestId);
    }

    /// <summary>
    ///     Sprint 6 A1/A3: envelope sequence + target addressing survive the
    ///     wire; SubscribeToEventsRequest carries the replay bookkeeping.
    /// </summary>
    [Test]
    public async Task EventEnvelope_Sequence_And_TargetClientId_RoundTrip()
    {
        var envelope = new EventEnvelope
        {
            EventBytes = [1, 2, 3],
            Sequence = 987654321UL,
            TargetClientId = "client-42"
        };

        byte[] bytes = MessagePackSerializer.Serialize((HarborResponse)envelope);
        var back = (EventEnvelope)MessagePackSerializer.Deserialize<HarborResponse>(bytes);

        await Assert.That(back.Sequence).IsEqualTo(987654321UL);
        await Assert.That(back.TargetClientId).IsEqualTo("client-42");
        await Assert.That(back.EventBytes).IsEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [Test]
    public async Task SubscribeToEvents_LastSequence_RoundTrips()
    {
        HarborRequest request = new SubscribeToEventsRequest(12345UL);
        byte[] bytes = MessagePackSerializer.Serialize(request);
        var back = (SubscribeToEventsRequest)MessagePackSerializer.Deserialize<HarborRequest>(bytes);

        await Assert.That(back.LastSequence).IsEqualTo(12345UL);

        byte[] legacyBytes = MessagePackSerializer.Serialize((HarborRequest)new SubscribeToEventsRequest());
        var legacy = (SubscribeToEventsRequest)MessagePackSerializer.Deserialize<HarborRequest>(legacyBytes);
        await Assert.That(legacy.LastSequence).IsNull();
    }

    /// <summary>
    ///     OkResponse with a null payload must round-trip.
    /// </summary>
    [Test]
    public async Task OkResponse_With_Null_Payload_RoundTrips()
    {
        var resp = new OkResponse { RequestId = Guid.NewGuid() };
        byte[] bytes = MessagePackSerializer.Serialize((HarborResponse)resp);
        var deserialized = (OkResponse)MessagePackSerializer.Deserialize<HarborResponse>(bytes);

        await Assert.That(deserialized).IsNotNull();
        await Assert.That(deserialized.RequestId).IsEqualTo(resp.RequestId);
        await Assert.That(deserialized.Payload).IsNull();
    }

    /// <summary>
    ///     ErrorResponse must round-trip with the error message preserved.
    /// </summary>
    [Test]
    public async Task ErrorResponse_RoundTrips_With_Message()
    {
        var resp = new ErrorResponse { RequestId = Guid.NewGuid(), Message = "test error" };
        byte[] bytes = MessagePackSerializer.Serialize((HarborResponse)resp);
        var deserialized = (ErrorResponse)MessagePackSerializer.Deserialize<HarborResponse>(bytes);

        await Assert.That(deserialized).IsNotNull();
        await Assert.That(deserialized.Message).IsEqualTo("test error");
    }

    /// <summary>
    ///     EventEnvelope must round-trip with the event bytes preserved.
    /// </summary>
    [Test]
    public async Task EventEnvelope_RoundTrips_With_EventBytes()
    {
        var evt = new HarborEventAgentStarted("test-session-id");
        byte[] evtBytes = MessagePackSerializer.Serialize((HarborEventData)evt);
        var envelope = new EventEnvelope { EventBytes = evtBytes };
        byte[] bytes = MessagePackSerializer.Serialize((HarborResponse)envelope);
        var deserialized = (EventEnvelope)MessagePackSerializer.Deserialize<HarborResponse>(bytes);

        await Assert.That(deserialized).IsNotNull();
        await Assert.That(deserialized.EventBytes).IsNotNull();
        var evt2 = (HarborEventAgentStarted)MessagePackSerializer.Deserialize<HarborEventData>(deserialized.EventBytes!);
        await Assert.That(evt2.SessionId).IsEqualTo("test-session-id");
    }

    /// <summary>
    ///     Every concrete HarborEventData subtype must round-trip through
    ///     MessagePack serialize → deserialize as the abstract base type.
    /// </summary>
    [Test]
    public async Task EventData_All_Subtypes_RoundTrip()
    {
        HarborEventData[] samples =
        [
            new HarborEventAgentStarted("s1"),
            new HarborEventMessageUpdate(null, "delta"),
            new HarborEventMessageEnd(null),
            new HarborEventToolStart("tc1", "read"),
            new HarborEventToolEnd("tc1", null),
            new HarborEventTurnStart(1),
            new HarborEventTurnEnd(1),
            new HarborEventAgentEnded("s1"),
            new HarborEventAgentError("boom"),
            new HarborEventCompactionStarted("s1"),
            new HarborEventCompactionCompleted("s1", 5, 1000),
            new HarborEventSessionStats("s1", null),
            new HarborEventToolUpdate("tc1", "partial", 1, 3, 0.5),
            new HarborEventCompactionFailed("s1", "tokenizer blew up"),
            new HarborEventInteractionRequested(
                "s1",
                "apr-1",
                0,
                "bash",
                "rm -rf *",
                "{\"command\":\"ls\"}",
                ["always-allow"],
                "inv-1",
                1,
                null,
                null)
        ];

        foreach (var sample in samples)
        {
            byte[] bytes = MessagePackSerializer.Serialize((HarborEventData)sample);
            HarborEventData deserialized = MessagePackSerializer.Deserialize<HarborEventData>(bytes);

            await Assert.That(deserialized).IsNotNull();
            await Assert.That(deserialized.GetType()).IsEqualTo(sample.GetType());

            byte[] explicitBytes = WireCodec.SerializeEventData(sample);
            await Assert.That(bytes.AsSpan().SequenceEqual(explicitBytes)).IsTrue()
                .Because($"{sample.GetType().Name} must keep the v3 union wire shape");
            HarborEventData? explicitBack = WireCodec.DeserializeEventData(explicitBytes);
            await Assert.That(explicitBack).IsNotNull();
            await Assert.That(explicitBack!.GetType()).IsEqualTo(sample.GetType());

            HarborEventData generatedBack = MessagePackSerializer.Deserialize<HarborEventData>(explicitBytes);
            await Assert.That(generatedBack.GetType()).IsEqualTo(sample.GetType());
        }
    }

    /// <summary>
    ///     The explicit event formatter preserves every appended field of the
    ///     event DTOs (nullable enums, lists and null values included) without
    ///     the reflection fallback resolver.
    /// </summary>
    [Test]
    public async Task EventData_Explicit_Codec_RoundTrips_All_Fields()
    {
        var stats = new HarborEventSessionStats("s1", new byte[] { 1, 2, 3 });
        var messageUpdate = new HarborEventMessageUpdate(
            new byte[] { 4, 5 },
            "delta",
            new byte[] { 6, 7 });
        var turnEnd = new HarborEventTurnEnd(2, new byte[] { 8 }, new byte[] { 9 }, 123_456, "s1");
        var toolUpdate = new HarborEventToolUpdate("tc1", "retrying…", 2, 5, 1.5);
        var ended = new HarborEventAgentEnded("s1", Cancelled: true, Limit: (int)RunLimitKind.Timeout);
        var compacted = new HarborEventCompactionCompleted("s1", 3, 50, "summary", 5000);
        var failed = new HarborEventCompactionFailed("s1", "boom");

        HarborEventSessionStats statsBack = (HarborEventSessionStats)WireCodec.DeserializeEventData(
            WireCodec.SerializeEventData(stats))!;
        await Assert.That(statsBack.SessionId).IsEqualTo("s1");
        await Assert.That(statsBack.MetadataBytes).IsEquivalentTo(new byte[] { 1, 2, 3 });

        HarborEventMessageUpdate updateBack = (HarborEventMessageUpdate)WireCodec.DeserializeEventData(
            WireCodec.SerializeEventData(messageUpdate))!;
        await Assert.That(updateBack.PartialBytes).IsEquivalentTo(new byte[] { 4, 5 });
        await Assert.That(updateBack.Delta).IsEqualTo("delta");
        await Assert.That(updateBack.LlmEventBytes).IsEquivalentTo(new byte[] { 6, 7 });

        HarborEventTurnEnd turnBack = (HarborEventTurnEnd)WireCodec.DeserializeEventData(
            WireCodec.SerializeEventData(turnEnd))!;
        await Assert.That(turnBack.Turn).IsEqualTo(2);
        await Assert.That(turnBack.AssistantBytes).IsEquivalentTo(new byte[] { 8 });
        await Assert.That(turnBack.ToolResultsBytes).IsEquivalentTo(new byte[] { 9 });
        await Assert.That(turnBack.DurationTicks).IsEqualTo(123_456);
        await Assert.That(turnBack.SessionId).IsEqualTo("s1");

        HarborEventToolUpdate toolBack = (HarborEventToolUpdate)WireCodec.DeserializeEventData(
            WireCodec.SerializeEventData(toolUpdate))!;
        await Assert.That(toolBack.ToolCallId).IsEqualTo("tc1");
        await Assert.That(toolBack.PartialResult).IsEqualTo("retrying…");
        await Assert.That(toolBack.RetryAttempt).IsEqualTo(2);
        await Assert.That(toolBack.RetryMaxAttempts).IsEqualTo(5);
        await Assert.That(toolBack.RetryBackoffSeconds).IsEqualTo(1.5);

        HarborEventAgentEnded endedBack = (HarborEventAgentEnded)WireCodec.DeserializeEventData(
            WireCodec.SerializeEventData(ended))!;
        await Assert.That(endedBack.Cancelled).IsTrue();
        await Assert.That(endedBack.Limit).IsEqualTo((int)RunLimitKind.Timeout);

        HarborEventCompactionCompleted compactedBack =
            (HarborEventCompactionCompleted)WireCodec.DeserializeEventData(
                WireCodec.SerializeEventData(compacted))!;
        await Assert.That(compactedBack.Summary).IsEqualTo("summary");
        await Assert.That(compactedBack.DurationTicks).IsEqualTo(5000);

        HarborEventCompactionFailed failedBack =
            (HarborEventCompactionFailed)WireCodec.DeserializeEventData(
                WireCodec.SerializeEventData(failed))!;
        await Assert.That(failedBack.SessionId).IsEqualTo("s1");
        await Assert.That(failedBack.Error).IsEqualTo("boom");

        HarborEventData? nullBack = WireCodec.DeserializeEventData(null);
        await Assert.That(nullBack).IsNull();
    }

    /// <summary>
    ///     Non-.NET wire fixture: static MessagePack bytes for every
    ///     <see cref="HarborEventData" /> tag must decode and re-encode
    ///     byte-identically through the explicit AOT-safe codec.
    /// </summary>
    [Test]
    public async Task EventData_NonDotNetWireFixture_DecodesAndReencodesExactly()
    {
        string path = Path.Combine(
            Golden.FixtureDir("ipc"), "harbor-event-data-wire-v1.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        JsonElement entries = document.RootElement.GetProperty("events");

        int count = 0;
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string type = entry.GetProperty("type").GetString()!;
            byte[] bytes = Convert.FromHexString(entry.GetProperty("hex").GetString()!);

            HarborEventData? decoded = WireCodec.DeserializeEventData(bytes);
            await Assert.That(decoded).IsNotNull()
                .Because($"fixture entry {type} must decode through the explicit codec");
            await Assert.That(decoded!.GetType().Name).IsEqualTo(type);

            byte[] reencoded = WireCodec.SerializeEventData(decoded);
            await Assert.That(Convert.ToHexString(reencoded).ToLowerInvariant())
                .IsEqualTo(Convert.ToHexString(bytes).ToLowerInvariant())
                .Because($"fixture entry {type} must re-encode to the exact non-.NET bytes");
            count++;
        }

        await Assert.That(count).IsEqualTo(15)
            .Because("the fixture covers every HarborEventData union tag 0..14");
    }

    [Test]
    public async Task DaemonHandshake_RoundTrips_ExplicitAotSafeMessagePack()
    {
        var handshake = new DaemonHandshakeInfo(4242, "0.5.0.0", 1_765_000_000_000L);

        byte[] bytes = WireCodec.SerializeDaemonHandshake(handshake);
        DaemonHandshakeInfo? back = WireCodec.DeserializeDaemonHandshake(bytes);

        await Assert.That(back).IsEqualTo(handshake);
        await Assert.That(back!.ProtocolVersion).IsEqualTo(HarborProtocol.CurrentVersion);
        await Assert.That(WireCodec.DeserializeDaemonHandshake(null)).IsNull();
        await Assert.That(WireCodec.DeserializeDaemonHandshake([])).IsNull();
    }

    /// <summary>
    ///     The <see cref="WireCodec" /> domain-type serializer/deserializer
    ///     must round-trip a Session instance.
    /// </summary>
    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_Session()
    {
        var session = Harbor.Abstractions.Models.Session.Create(
            "/tmp/test", "code", "ollama", "qwen2.5-coder:7b");

        byte[] bytes = WireCodec.SerializeDomain(session);
        var restored = WireCodec.DeserializeDomain<Harbor.Abstractions.Models.Session>(bytes);

        await Assert.That(restored).IsNotNull();
        await Assert.That(restored!.Id).IsEqualTo(session.Id);
        await Assert.That(restored.Agent).IsEqualTo("code");
    }

    /// <summary>
    ///     The <see cref="WireCodec" /> domain-type serializer/deserializer
    ///     must round-trip a list of sessions.
    /// </summary>
    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_List_Of_Session()
    {
        var sessions = new[]
        {
            Harbor.Abstractions.Models.Session.Create("/tmp/a", "code", "ollama", "m1"),
            Harbor.Abstractions.Models.Session.Create("/tmp/b", "plan", "anthropic", "m2")
        };

        byte[] bytes = WireCodec.SerializeDomain<IReadOnlyList<Harbor.Abstractions.Models.Session>>(sessions);
        var restored = WireCodec.DeserializeDomain<IReadOnlyList<Harbor.Abstractions.Models.Session>>(bytes);

        await Assert.That(restored).IsNotNull();
        await Assert.That(restored!.Count).IsEqualTo(2);
        await Assert.That(restored[0].Id).IsEqualTo(sessions[0].Id);
    }

    private static readonly DateTimeOffset FixedWhen =
        new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static JsonElement OwnedArgs(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static AssistantMessage SampleAssistant() => new(
        "a1",
        "s1",
        FixedWhen,
        new ContentPart[]
        {
            new TextPart("hello"),
            new ThinkingPart("plan"),
            ToolCallPart.Create("tc1", "read", OwnedArgs("""{"path":"src/app.cs"}""")),
            new FilePart("a.txt", "text/plain", 3, new byte[] { 1, 2, 3 })
        },
        StopReason.ToolUse,
        new Usage(10, 20, 3, 4, 5),
        "deepseek/deepseek-chat",
        "u1",
        false,
        "keep-1");

    private static ToolResult SampleToolResult() => new("failed body", true)
    {
        Attachments = new[] { new FileAttachment("out.txt", "text/plain", new byte[] { 7, 8 }) },
        DeferredContexts = new[]
        {
            new DeferredToolContext("ctx", "read", new[] { new DeferredContextMetadata("k", "v") })
        },
        ErrorInfo = new ToolErrorInfo("ToolTimeoutError", "TOOL_TIMEOUT", "deadline"),
        Effect = ToolResultEffect.FileChange
    };

    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_Session_Status_And_Metadata()
    {
        var metadata = new SessionMetadata(
            1.25m, 100, 50, 10, 20, 30, 7, TimeSpan.FromMilliseconds(1234), false);
        var session = Harbor.Abstractions.Models.Session.Rehydrate(
            id: "s1",
            projectId: "p1",
            directory: "/tmp/work",
            title: "Title",
            agent: "code",
            model: "deepseek/deepseek-chat",
            providerId: "deepseek",
            createdAt: FixedWhen,
            updatedAt: FixedWhen.AddMinutes(5),
            metadata: metadata,
            parentSessionId: "parent",
            status: SessionStatus.Working,
            gitBranch: "main",
            gitIsDirty: true,
            kind: SessionKind.User);

        byte[] bytes = WireCodec.SerializeDomain(session);
        Session? back = WireCodec.DeserializeDomain<Session>(bytes);

        await Assert.That(back).IsNotNull();
        await Assert.That(back!.Status).IsEqualTo(SessionStatus.Working);
        await Assert.That(back.GitBranch).IsEqualTo("main");
        await Assert.That(back.GitIsDirty).IsTrue();
        await Assert.That(back.Metadata.Cost).IsEqualTo(1.25m);
        await Assert.That(back.Metadata.TimeCompacting).IsEqualTo(TimeSpan.FromMilliseconds(1234));
        await Assert.That(back.Metadata.IsCostKnown).IsFalse();
    }

    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_AllSessionStatuses_And_NullableMetadata()
    {
        foreach (SessionStatus status in Enum.GetValues<SessionStatus>())
        {
            var metadata = new SessionMetadata(
                0.5m, 10, 20, 30, 40, 50, 6, null, IsCostKnown: true);
            var session = Harbor.Abstractions.Models.Session.Create(
                "/tmp/statuses", "code", "deepseek", "deepseek-chat") with
            {
                Status = status,
                Metadata = metadata
            };

            Session? back = WireCodec.DeserializeDomain<Session>(
                WireCodec.SerializeDomain(session));

            await Assert.That(back).IsNotNull();
            await Assert.That(back!.Status).IsEqualTo(status);
            await Assert.That(back.Metadata.TimeCompacting).IsNull();
            await Assert.That(back.Metadata.TokensCacheWrite).IsEqualTo(50);
            await Assert.That(back.Metadata.IsCostKnown).IsTrue();
        }
    }

    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_AgentMessage_List()
    {
        var user = new UserMessage(
            "u1",
            "s1",
            FixedWhen,
            "hi",
            "code",
            "deepseek/deepseek-chat",
            null,
            new[] { new ImageAttachment("img.png", "image/png", 10, 20, new byte[] { 9, 8 }) });
        AssistantMessage assistant = SampleAssistant();
        var entry = new ToolResultEntry("tc1", "read", "ok", false)
        {
            DeferredContexts = new[]
            {
                new DeferredToolContext("ctx", "read", new[] { new DeferredContextMetadata("k", "v") })
            },
            ErrorInfo = new ToolErrorInfo("ToolError", "CODE", "why")
        };
        var toolMessage = new ToolResultMessage("t1", "s1", FixedWhen, new[] { entry }, "a1");
        IReadOnlyList<AgentMessage> messages = new AgentMessage[] { user, assistant, toolMessage };

        byte[] bytes = WireCodec.SerializeDomain(messages);
        IReadOnlyList<AgentMessage>? back = WireCodec.DeserializeDomain<IReadOnlyList<AgentMessage>>(bytes);

        await Assert.That(back).IsNotNull();
        await Assert.That(back!.Count).IsEqualTo(3);
        var userBack = (UserMessage)back[0];
        await Assert.That(userBack.Attachments![0].Width).IsEqualTo(10);
        await Assert.That(userBack.Attachments![0].Data).IsEquivalentTo(new byte[] { 9, 8 });
        var assistantBack = (AssistantMessage)back[1];
        await Assert.That(assistantBack.Parts.Count).IsEqualTo(4);
        await Assert.That(assistantBack.StopReason).IsEqualTo(StopReason.ToolUse);
        await Assert.That(assistantBack.Usage).IsEqualTo(new Usage(10, 20, 3, 4, 5));
        var call = (ToolCallPart)assistantBack.Parts[2];
        await Assert.That(call.Args.GetRawText()).IsEqualTo("""{"path":"src/app.cs"}""");
        var file = (FilePart)assistantBack.Parts[3];
        await Assert.That(file.Data).IsEquivalentTo(new byte[] { 1, 2, 3 });
        var toolBack = (ToolResultMessage)back[2];
        await Assert.That(toolBack.Results[0].DeferredContexts![0].Metadata![0].Value).IsEqualTo("v");
        await Assert.That(toolBack.Results[0].ErrorInfo!.Code).IsEqualTo("CODE");
    }

    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_Assistant_And_ToolResult()
    {
        AssistantMessage assistant = SampleAssistant();
        AssistantMessage? assistantBack =
            WireCodec.DeserializeDomain<AssistantMessage>(WireCodec.SerializeDomain(assistant));
        await Assert.That(assistantBack).IsNotNull();
        await Assert.That(assistantBack!.Id).IsEqualTo("a1");
        await Assert.That(assistantBack.Parts.Count).IsEqualTo(4);

        ToolResult toolResult = SampleToolResult();
        ToolResult? resultBack =
            WireCodec.DeserializeDomain<ToolResult>(WireCodec.SerializeDomain(toolResult));
        await Assert.That(resultBack).IsNotNull();
        await Assert.That(resultBack!.Effect).IsEqualTo(ToolResultEffect.FileChange);
        await Assert.That(resultBack.ErrorInfo!.Code).IsEqualTo("TOOL_TIMEOUT");
        await Assert.That(resultBack.DeferredContexts![0].Metadata![0].Key).IsEqualTo("k");
        await Assert.That(resultBack.Attachments![0].Data).IsEquivalentTo(new byte[] { 7, 8 });
    }

    [Test]
    public async Task WireCodec_SerializeDomain_RoundTrips_ModelInfo_Providers_And_Tools()
    {
        var models = new ModelInfo[]
        {
            new("m1", "deepseek", "DeepSeek Chat", 64_000, 8_000, true, false, true,
                new Pricing(0.27m, 1.10m, 0.07m, null), "deepseek")
        };
        IReadOnlyList<ModelInfo>? modelsBack = WireCodec.DeserializeDomain<IReadOnlyList<ModelInfo>>(
            WireCodec.SerializeDomain<IReadOnlyList<ModelInfo>>(models));
        await Assert.That(modelsBack).IsNotNull();
        await Assert.That(modelsBack![0].Pricing.InputPerMillion).IsEqualTo(0.27m);
        await Assert.That(modelsBack[0].Pricing.CacheWritePerMillion).IsNull();

        IReadOnlyList<ProviderId> providers = new[] { ProviderId.Create("openrouter"), ProviderId.Create("deepseek") };
        IReadOnlyList<ProviderId>? providersBack = WireCodec.DeserializeDomain<IReadOnlyList<ProviderId>>(
            WireCodec.SerializeDomain(providers));
        await Assert.That(providersBack![1].Value).IsEqualTo("deepseek");

        using JsonDocument schema = JsonDocument.Parse("""{"type":"object"}""");
        IReadOnlyList<ToolDescriptor> tools = new[]
        {
            new ToolDescriptor(
                ToolName.Create("read"),
                "Read",
                "Read a file",
                schema,
                ExecutionMode.Parallel,
                "read snippet",
                new[] { "guideline one" })
        };
        IReadOnlyList<ToolDescriptor>? toolsBack = WireCodec.DeserializeDomain<IReadOnlyList<ToolDescriptor>>(
            WireCodec.SerializeDomain(tools));
        await Assert.That(toolsBack![0].Name.Value).IsEqualTo("read");
        await Assert.That(toolsBack[0].Schema.RootElement.GetRawText()).IsEqualTo("""{"type":"object"}""");
        await Assert.That(toolsBack[0].PromptGuidelines[0]).IsEqualTo("guideline one");
    }

    [Test]
    public async Task Domain_Formatters_Work_Without_StandardResolver()
    {
        var options = new MessagePackSerializerOptions(
            new MessagePackFormatterResolver(new DomainMessagePackFormatterFactory()));

        var session = Harbor.Abstractions.Models.Session.Create("/tmp", "code", "deepseek", "m1")
            with { Status = SessionStatus.Done };
        Session? sessionBack = MessagePackSerializer.Deserialize<Session>(
            MessagePackSerializer.Serialize(session, options), options);
        await Assert.That(sessionBack!.Status).IsEqualTo(SessionStatus.Done);

        AssistantMessage? assistantBack = MessagePackSerializer.Deserialize<AssistantMessage>(
            MessagePackSerializer.Serialize(SampleAssistant(), options), options);
        await Assert.That(assistantBack!.Id).IsEqualTo("a1");

        ToolResult? toolBack = MessagePackSerializer.Deserialize<ToolResult>(
            MessagePackSerializer.Serialize(SampleToolResult(), options), options);
        await Assert.That(toolBack!.Effect).IsEqualTo(ToolResultEffect.FileChange);

        var metadata = new SessionMetadata(
            0.0123m, 10_000, 500, 25, 5_000, 5_000, 2, TimeSpan.FromSeconds(3), IsCostKnown: false);
        SessionMetadata? metadataBack = MessagePackSerializer.Deserialize<SessionMetadata>(
            MessagePackSerializer.Serialize(metadata, options), options);
        await Assert.That(metadataBack!.Cost).IsEqualTo(0.0123m);
        await Assert.That(metadataBack.TokensCacheRead).IsEqualTo(5_000);
        await Assert.That(metadataBack.IsCostKnown).IsFalse();

        ModelInfo? modelBack = MessagePackSerializer.Deserialize<ModelInfo>(
            MessagePackSerializer.Serialize(
                new ModelInfo("m1", "p1", "Model", 100_000, 8_000, true, false, true,
                    new Pricing(1m, 2m, 0.25m, 0.5m), "openai"),
                options),
            options);
        await Assert.That(modelBack!.Pricing.CacheWritePerMillion).IsEqualTo(0.5m);

        LlmEvent[] llmEvents =
        [
            TestEvents.TextStart("t1"),
            TestEvents.TextDelta("t1", "tok"),
            TestEvents.TextEnd("t1", "final"),
            TestEvents.ThinkingStart("h1"),
            TestEvents.ThinkingDelta("h1", "think"),
            TestEvents.ThinkingEnd("h1", "thought"),
            TestEvents.ToolCallStart("c1", "read"),
            TestEvents.ToolCallDelta("c1", "{\"path\":"),
            ToolCallEndEvent.Create("c1", "read", OwnedArgs("""{"path":"a.cs"}""")),
            TestEvents.StepStart(3),
            TestEvents.StepFinish(3, "tool_use", new Usage(11, 22, 3, 4, 5), "provider-model"),
            TestEvents.StepFinish(4, "stop", usage: null, providerModelId: null),
            TestEvents.LlmFinish(),
            (TestEvents.LlmError("rate limited", "trace", ProviderErrorKind.RateLimit, 429)
                with { RetryAfter = TimeSpan.FromSeconds(7) })
        ];

        foreach (LlmEvent llmEvent in llmEvents)
        {
            LlmEvent? back = MessagePackSerializer.Deserialize<LlmEvent>(
                MessagePackSerializer.Serialize<LlmEvent>(llmEvent, options), options);
            await Assert.That(back).IsNotNull();
            await Assert.That(back!.GetType()).IsEqualTo(llmEvent.GetType());
            if (llmEvent is ToolCallEndEvent call && back is ToolCallEndEvent callBack)
            {
                await Assert.That(callBack.Args.GetRawText()).IsEqualTo(call.Args.GetRawText());
            }
            else if (llmEvent is StepFinishEvent step && back is StepFinishEvent stepBack)
            {
                await Assert.That(stepBack.Usage).IsEqualTo(step.Usage);
                await Assert.That(stepBack.ProviderModelId).IsEqualTo(step.ProviderModelId);
            }
            else if (llmEvent is ErrorEvent err && back is ErrorEvent errBack)
            {
                await Assert.That(errBack.Kind).IsEqualTo(err.Kind);
                await Assert.That(errBack.StatusCode).IsEqualTo(err.StatusCode);
                await Assert.That(errBack.RetryAfter).IsEqualTo(err.RetryAfter);
                await Assert.That(errBack.Exception).IsEqualTo(err.Exception);
            }
        }

        ToolResultMessage? toolMessageBack = MessagePackSerializer.Deserialize<ToolResultMessage>(
            MessagePackSerializer.Serialize(
                new ToolResultMessage("t1", "s1", FixedWhen, new[]
                {
                    new ToolResultEntry("tc1", "read", "ok", false)
                }),
                options),
            options);
        await Assert.That(toolMessageBack!.Results[0].Output).IsEqualTo("ok");
    }
}
