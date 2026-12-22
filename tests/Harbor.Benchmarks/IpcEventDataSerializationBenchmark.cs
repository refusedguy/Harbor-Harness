using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the explicit AOT-safe <see cref="WireCodec.SerializeEventData" />
///     and <see cref="WireCodec.DeserializeEventData" /> path over the
///     deterministic <see cref="HarborEventData" /> variants a real turn emits:
///     turn start, streaming text/tool-call delta, message end, tool start,
///     tool end with a serialized result, and turn end with the assistant and
///     tool-result payloads. The payloads are built once from the real wire
///     DTOs and the shared <see cref="TestMessages" /> builders.
///     <para><b>Measurement contract (#408)</b> — what each row includes:</para>
///     <list type="bullet">
///         <item><c>Operation:</c> one <see cref="WireCodec.SerializeEventData" />
///         call or one <see cref="WireCodec.DeserializeEventData" /> call over
///         the prepared event DTO.</item>
///         <item><c>Payload:</c> six deterministic events: <see cref="HarborEventTurnStart" />,
///         <see cref="HarborEventMessageUpdate" /> (serialized assistant partial plus
///         a 32-character delta), <see cref="HarborEventMessageEnd" /> (final assistant),
///         <see cref="HarborEventToolStart" />, <see cref="HarborEventToolEnd" />
///         (serialized tool result), and <see cref="HarborEventTurnEnd" /> (assistant
///         plus tool-result message bytes).</item>
///         <item><c>StateReset:</c> none per iteration — every DTO and its serialized
///         byte array are immutable fixtures created once in <c>GlobalSetup</c>.</item>
///         <item><c>Drain:</c> none — the codec is synchronous and has no queue, pipe,
///         or background writer.</item>
///         <item><c>RetainedState:</c> the prepared DTO object graphs and byte arrays
///         stay rooted for the class lifetime.</item>
///         <item><c>AwaitSemantics:</c> every row is synchronous; no task is awaited.</item>
///         <item><c>AllocAttribution:</c> serialize rows allocate the returned MessagePack
///         byte array and the codec's pooled staging; deserialize rows allocate the
///         decoded event record and its field strings/byte arrays, not the input bytes.</item>
///     </list>
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class IpcEventDataSerializationBenchmark
{
    private HarborEventTurnStart _turnStart = null!;
    private byte[] _turnStartBytes = null!;
    private HarborEventMessageUpdate _messageUpdate = null!;
    private byte[] _messageUpdateBytes = null!;
    private HarborEventMessageEnd _messageEnd = null!;
    private byte[] _messageEndBytes = null!;
    private HarborEventToolStart _toolStart = null!;
    private byte[] _toolStartBytes = null!;
    private HarborEventToolEnd _toolEnd = null!;
    private byte[] _toolEndBytes = null!;
    private HarborEventTurnEnd _turnEnd = null!;
    private byte[] _turnEndBytes = null!;

    [GlobalSetup]
    public void Setup()
    {
        DateTimeOffset start = IpcBenchmarkFixtures.Start;
        JsonElement args = JsonElement.Parse("""{"path":"src/Program.cs","limit":200}""");
        AssistantMessage assistant = TestMessages.AssistantParts(
            [
                new TextPart("Partial assistant reply: " + new string('a', 384)),
                new ToolCallPart("tc-001", "read", args),
            ],
            id: "a-1",
            sessionId: "s1",
            createdAt: start,
            stopReason: StopReason.ToolUse,
            usage: new Usage(120, 40, 10, 20, 5),
            model: "deepseek-chat");
        byte[] assistantBytes = WireCodec.SerializeDomain(assistant);

        ToolResult toolResult = new("Read 42 lines from src/Program.cs", IsError: false);
        byte[] toolResultBytes = WireCodec.SerializeDomain(toolResult);
        ToolResultMessage toolResultMessage = TestMessages.ToolResult(
            [new ToolResultEntry("tc-001", "read", "Read 42 lines from src/Program.cs", false)],
            id: "tr-1",
            sessionId: "s1",
            createdAt: start.AddSeconds(1));
        byte[] toolResultMessagesBytes =
            WireCodec.SerializeDomain<IReadOnlyList<ToolResultMessage>>([toolResultMessage]);

        _turnStart = new HarborEventTurnStart(3);
        _messageUpdate = new HarborEventMessageUpdate(
            assistantBytes,
            new string('d', 32));
        _messageEnd = new HarborEventMessageEnd(assistantBytes);
        _toolStart = new HarborEventToolStart("tc-001", "read");
        _toolEnd = new HarborEventToolEnd("tc-001", toolResultBytes);
        _turnEnd = new HarborEventTurnEnd(
            3,
            assistantBytes,
            toolResultMessagesBytes,
            TimeSpan.FromMilliseconds(120).Ticks,
            "s1");

        _turnStartBytes = WireCodec.SerializeEventData(_turnStart);
        _messageUpdateBytes = WireCodec.SerializeEventData(_messageUpdate);
        _messageEndBytes = WireCodec.SerializeEventData(_messageEnd);
        _toolStartBytes = WireCodec.SerializeEventData(_toolStart);
        _toolEndBytes = WireCodec.SerializeEventData(_toolEnd);
        _turnEndBytes = WireCodec.SerializeEventData(_turnEnd);
    }

    [Benchmark(Description = "SerializeEventData (TurnStart)")]
    public byte[] SerializeEventData_TurnStart() => WireCodec.SerializeEventData(_turnStart);

    [Benchmark(Description = "DeserializeEventData (TurnStart)")]
    public int DeserializeEventData_TurnStart() =>
        WireCodec.DeserializeEventData(_turnStartBytes) is HarborEventTurnStart e ? e.Turn : -1;

    [Benchmark(Description = "SerializeEventData (MessageUpdate text delta)")]
    public byte[] SerializeEventData_MessageUpdate() => WireCodec.SerializeEventData(_messageUpdate);

    [Benchmark(Description = "DeserializeEventData (MessageUpdate text delta)")]
    public int DeserializeEventData_MessageUpdate() =>
        WireCodec.DeserializeEventData(_messageUpdateBytes) is HarborEventMessageUpdate e
            ? e.Delta.Length + (e.PartialBytes?.Length ?? 0)
            : -1;

    [Benchmark(Description = "SerializeEventData (MessageEnd)")]
    public byte[] SerializeEventData_MessageEnd() => WireCodec.SerializeEventData(_messageEnd);

    [Benchmark(Description = "DeserializeEventData (MessageEnd)")]
    public int DeserializeEventData_MessageEnd() =>
        WireCodec.DeserializeEventData(_messageEndBytes) is HarborEventMessageEnd e
            ? e.FinalBytes?.Length ?? 0
            : -1;

    [Benchmark(Description = "SerializeEventData (ToolStart)")]
    public byte[] SerializeEventData_ToolStart() => WireCodec.SerializeEventData(_toolStart);

    [Benchmark(Description = "DeserializeEventData (ToolStart)")]
    public int DeserializeEventData_ToolStart() =>
        WireCodec.DeserializeEventData(_toolStartBytes) is HarborEventToolStart e
            ? e.ToolName.Length + e.ToolCallId.Length
            : -1;

    [Benchmark(Description = "SerializeEventData (ToolEnd result)")]
    public byte[] SerializeEventData_ToolEnd() => WireCodec.SerializeEventData(_toolEnd);

    [Benchmark(Description = "DeserializeEventData (ToolEnd result)")]
    public int DeserializeEventData_ToolEnd() =>
        WireCodec.DeserializeEventData(_toolEndBytes) is HarborEventToolEnd e
            ? e.ResultBytes?.Length ?? 0
            : -1;

    [Benchmark(Description = "SerializeEventData (TurnEnd payloads)")]
    public byte[] SerializeEventData_TurnEnd() => WireCodec.SerializeEventData(_turnEnd);

    [Benchmark(Description = "DeserializeEventData (TurnEnd payloads)")]
    public int DeserializeEventData_TurnEnd() =>
        WireCodec.DeserializeEventData(_turnEndBytes) is HarborEventTurnEnd e
            ? e.Turn + (e.AssistantBytes?.Length ?? 0) + (e.ToolResultsBytes?.Length ?? 0)
            : -1;
}
