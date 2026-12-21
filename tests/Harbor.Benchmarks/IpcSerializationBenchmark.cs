using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc.Protocol;
using MessagePack;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the typed MessagePack domain, event, union and session-page
///     codecs used by the IPC wire. Run it on both sides of the v3.1.12 to
///     v4.1.1 migration with the same machine/runtime settings to compare
///     latency and allocations.
///     <para><b>Measurement contract (#408)</b> — what each row includes:</para>
///     <list type="bullet">
///         <item><c>Operation:</c> one <see cref="WireCodec.SerializeDomain{T}" /> /
///         <see cref="WireCodec.DeserializeDomain{T}" /> call over the prepared
///         message or session list; one <see cref="WireCodec.SerializeEventData" /> /
///         <see cref="WireCodec.DeserializeEventData" /> call over a message-update event;
///         one <c>MessagePackSerializer</c> request or response union call; or one
///         <see cref="SessionMessagePageCodec.Serialize" /> /
///         <see cref="SessionMessagePageCodec.Deserialize(byte[], CancellationToken)" />
///         call over the prepared page.</item>
///         <item><c>Payload:</c> <c>MessageCount</c> stands for that many
///         request/response pairs of <see cref="UserMessage" /> +
///         <see cref="AssistantMessage" /> (256-byte user text and a 512-byte text
///         part plus a tool call); the event payload is one
///         <see cref="HarborEventMessageUpdate" /> carrying a serialized assistant
///         message and a 32-byte delta; the session rows carry four
///         <see cref="Session" /> records with metadata; the union rows carry a
///         real <see cref="HarborRequest" /> /
///         <see cref="OkResponse" /> with the serialized page as payload; and the
///         page rows carry the prepared <c>MessageCount</c> message sequence.</item>
///         <item><c>StateReset:</c> none per iteration — the message/session/page
///         graphs and their serialized byte arrays are immutable fixtures built in
///         <c>GlobalSetup</c>; deserialize rows read a fresh buffer view over the
///         prepared array.</item>
///         <item><c>Drain:</c> no queues or pipes are involved; there is nothing to
///         drain between iterations.</item>
///         <item><c>RetainedState:</c> the prepared object graphs and serialized
///         byte arrays stay rooted for the class lifetime.</item>
///         <item><c>AwaitSemantics:</c> every row is synchronous; no task is
///         awaited or left unobserved.</item>
///         <item><c>AllocAttribution:</c> serialize rows allocate the returned
///         MessagePack byte array (and its internal pooled staging); deserialize
///         rows allocate the decoded object graph and strings, not the input
///         bytes.</item>
///     </list>
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class IpcSerializationBenchmark
{
    private static readonly DateTimeOffset Start =
        new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private IReadOnlyList<AgentMessage> _messages = null!;
    private byte[] _messagePayload = null!;
    private IReadOnlyList<Session> _sessions = null!;
    private byte[] _sessionPayload = null!;
    private HarborEventMessageUpdate _eventData = null!;
    private byte[] _eventPayload = null!;
    private SessionMessagePage _page = null!;
    private byte[] _pagePayload = null!;
    private HarborRequest _request = null!;
    private byte[] _requestPayload = null!;
    private HarborResponse _response = null!;
    private byte[] _responsePayload = null!;

    [Params(16, 64)]
    public int MessageCount;

    [GlobalSetup]
    public void Setup()
    {
        JsonElement args = JsonDocument.Parse("""{"path":"src/Program.cs","limit":200}""")
            .RootElement.Clone();
        var messages = new List<AgentMessage>(MessageCount * 2);
        for (int i = 0; i < MessageCount; i++)
        {
            messages.Add(new UserMessage(
                $"u-{i}",
                "s1",
                Start.AddSeconds(i * 2),
                new string('x', 256),
                "code",
                "deepseek-chat"));
            messages.Add(new AssistantMessage(
                $"a-{i}",
                "s1",
                Start.AddSeconds(i * 2 + 1),
                [
                    new TextPart(new string('y', 512)),
                    new ToolCallPart($"tc-{i}", "read", args),
                ],
                StopReason.ToolUse,
                new Usage(120, 40, 10, 20, 5),
                "deepseek-chat"));
        }

        _messages = messages;
        _messagePayload = WireCodec.SerializeDomain(_messages);

        var metadata = new SessionMetadata(
            0.0123m, 10_000, 500, 25, 5_000, 5_000, 12,
            TimeSpan.FromMilliseconds(120), IsCostKnown: true);
        _sessions =
        [
            Session.Create("/tmp/bench-a", "code", "deepseek", "deepseek-chat") with { Metadata = metadata },
            Session.Create("/tmp/bench-b", "code", "deepseek", "deepseek-chat") with { Metadata = metadata },
            Session.Create("/tmp/bench-c", "plan", "ollama", "qwen3") with { Metadata = metadata },
            Session.Create("/tmp/bench-d", "code", "openai", "gpt-5") with { Metadata = metadata },
        ];
        _sessionPayload = WireCodec.SerializeDomain<IReadOnlyList<Session>>(_sessions);

        var assistant = (AssistantMessage)messages[1];
        _eventData = new HarborEventMessageUpdate(
            WireCodec.SerializeDomain(assistant),
            new string('d', 32),
            null);
        _eventPayload = WireCodec.SerializeEventData(_eventData);

        _page = new SessionMessagePage(messages, HasEarlier: true, NextCursor: "a-0");
        _pagePayload = SessionMessagePageCodec.Serialize(_page);

        var requestId = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        _request = new CreateSessionRequest("/tmp/bench", "code", "deepseek", "deepseek-chat")
        {
            RequestId = requestId,
        };
        _requestPayload = MessagePackSerializer.Serialize<HarborRequest>(_request);
        _response = new OkResponse { RequestId = requestId, Payload = _pagePayload };
        _responsePayload = MessagePackSerializer.Serialize<HarborResponse>(_response);
    }

    [Benchmark(Description = "WireCodec.SerializeDomain (AgentMessage list)")]
    public byte[] SerializeDomain_MessageList() => WireCodec.SerializeDomain(_messages);

    [Benchmark(Description = "WireCodec.DeserializeDomain (AgentMessage list)")]
    public int DeserializeDomain_MessageList() =>
        WireCodec.DeserializeDomain<IReadOnlyList<AgentMessage>>(_messagePayload)?.Count ?? 0;

    [Benchmark(Description = "WireCodec.SerializeDomain (Session list)")]
    public byte[] SerializeDomain_SessionList() =>
        WireCodec.SerializeDomain<IReadOnlyList<Session>>(_sessions);

    [Benchmark(Description = "WireCodec.DeserializeDomain (Session list)")]
    public int DeserializeDomain_SessionList() =>
        WireCodec.DeserializeDomain<IReadOnlyList<Session>>(_sessionPayload)?.Count ?? 0;

    [Benchmark(Description = "WireCodec.SerializeEventData (MessageUpdate)")]
    public byte[] SerializeEventData_MessageUpdate() => WireCodec.SerializeEventData(_eventData);

    [Benchmark(Description = "WireCodec.DeserializeEventData (MessageUpdate)")]
    public int DeserializeEventData_MessageUpdate() =>
        WireCodec.DeserializeEventData(_eventPayload) is HarborEventMessageUpdate { PartialBytes: { } bytes }
            ? bytes.Length
            : 0;

    [Benchmark(Description = "SessionMessagePageCodec.Serialize")]
    public byte[] SerializeSessionPage() => SessionMessagePageCodec.Serialize(_page);

    [Benchmark(Description = "SessionMessagePageCodec.Deserialize")]
    public int DeserializeSessionPage() => SessionMessagePageCodec.Deserialize(_pagePayload)?.Messages.Count ?? 0;

    [Benchmark(Description = "MessagePackSerializer.Serialize<HarborRequest>")]
    public byte[] SerializeRequestUnion() => MessagePackSerializer.Serialize<HarborRequest>(_request);

    [Benchmark(Description = "MessagePackSerializer.Deserialize<HarborRequest>")]
    public HarborRequest DeserializeRequestUnion() =>
        MessagePackSerializer.Deserialize<HarborRequest>(_requestPayload)!;

    [Benchmark(Description = "MessagePackSerializer.Serialize<HarborResponse>")]
    public byte[] SerializeResponseUnion() => MessagePackSerializer.Serialize<HarborResponse>(_response);

    [Benchmark(Description = "MessagePackSerializer.Deserialize<HarborResponse>")]
    public HarborResponse DeserializeResponseUnion() =>
        MessagePackSerializer.Deserialize<HarborResponse>(_responsePayload)!;
}
