using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Protocol;
using MessagePack;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the remaining real <see cref="HarborRequest" /> and
///     <see cref="HarborResponse" /> union shapes used by paging and event
///     streaming: a <see cref="GetMessagesPageRequest" />, an
///     <see cref="EventEnvelope" /> carrying a serialized tool-end
///     <see cref="HarborEventData" />, and an <see cref="ErrorResponse" />.
///     <see cref="IpcSerializationBenchmark" /> already covers
///     <see cref="CreateSessionRequest" /> and an <see cref="OkResponse" />.
///     <para><b>Measurement contract (#408)</b> — what each row includes:</para>
///     <list type="bullet">
///         <item><c>Operation:</c> one <c>MessagePackSerializer.Serialize</c> or
///         <c>MessagePackSerializer.Deserialize</c> call over the prepared
///         <see cref="HarborRequest" /> or <see cref="HarborResponse" /> union.</item>
///         <item><c>Payload:</c> a deterministic
///         <see cref="GetMessagesPageRequest" /> with a 50-message cursor; an
///         <see cref="EventEnvelope" /> carrying a real serialized tool-end event
///         with a tool result and sequence/target metadata; and an
///         <see cref="ErrorResponse" /> with a session-not-found message.</item>
///         <item><c>StateReset:</c> none per iteration — the request/response
///         objects and their serialized byte arrays are built once in
///         <c>GlobalSetup</c>.</item>
///         <item><c>Drain:</c> none — the unions are serialized/deserialized
///         in-process with no stream or queue.</item>
///         <item><c>RetainedState:</c> the prepared objects and byte arrays stay
///         rooted for the class lifetime.</item>
///         <item><c>AwaitSemantics:</c> every row is synchronous; no task is awaited.</item>
///         <item><c>AllocAttribution:</c> serialize rows allocate the returned
///         MessagePack byte array and the event bytes already stored on the
///         envelope; deserialize rows allocate the decoded union object and its
///         strings/byte arrays, not the input bytes.</item>
///     </list>
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class IpcRequestResponseBenchmark
{
    private HarborRequest _pageRequest = null!;
    private byte[] _pageRequestPayload = null!;
    private HarborResponse _eventResponse = null!;
    private byte[] _eventResponsePayload = null!;
    private HarborResponse _errorResponse = null!;
    private byte[] _errorResponsePayload = null!;

    [GlobalSetup]
    public void Setup()
    {
        _pageRequest = new GetMessagesPageRequest("session-1", 50, "u-950")
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
        };
        _pageRequestPayload = MessagePackSerializer.Serialize<HarborRequest>(_pageRequest);

        HarborEventData toolEnd = new HarborEventToolEnd(
            "tc-001",
            WireCodec.SerializeDomain(new ToolResult("Read 42 lines from src/Program.cs", IsError: false)));
        _eventResponse = new EventEnvelope
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
            EventBytes = WireCodec.SerializeEventData(toolEnd),
            Sequence = 42,
            TargetClientId = "client-7",
        };
        _eventResponsePayload = MessagePackSerializer.Serialize<HarborResponse>(_eventResponse);

        _errorResponse = new ErrorResponse
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
            Message = "Session 'session-1' was not found.",
        };
        _errorResponsePayload = MessagePackSerializer.Serialize<HarborResponse>(_errorResponse);
    }

    [Benchmark(Description = "MessagePackSerializer.Serialize<HarborRequest> (GetMessagesPageRequest)")]
    public byte[] SerializePageRequest() =>
        MessagePackSerializer.Serialize<HarborRequest>(_pageRequest);

    [Benchmark(Description = "MessagePackSerializer.Deserialize<HarborRequest> (GetMessagesPageRequest)")]
    public int DeserializePageRequest() =>
        MessagePackSerializer.Deserialize<HarborRequest>(_pageRequestPayload) is GetMessagesPageRequest request
            ? request.Limit + (request.BeforeMessageId?.Length ?? 0)
            : -1;

    [Benchmark(Description = "MessagePackSerializer.Serialize<HarborResponse> (EventEnvelope)")]
    public byte[] SerializeEventEnvelope() =>
        MessagePackSerializer.Serialize<HarborResponse>(_eventResponse);

    [Benchmark(Description = "MessagePackSerializer.Deserialize<HarborResponse> (EventEnvelope)")]
    public int DeserializeEventEnvelope()
    {
        HarborResponse? response = MessagePackSerializer.Deserialize<HarborResponse>(_eventResponsePayload);
        return response is EventEnvelope envelope
            ? (int)envelope.Sequence + (envelope.EventBytes?.Length ?? 0)
            : -1;
    }

    [Benchmark(Description = "MessagePackSerializer.Serialize<HarborResponse> (ErrorResponse)")]
    public byte[] SerializeErrorResponse() =>
        MessagePackSerializer.Serialize<HarborResponse>(_errorResponse);

    [Benchmark(Description = "MessagePackSerializer.Deserialize<HarborResponse> (ErrorResponse)")]
    public int DeserializeErrorResponse() =>
        MessagePackSerializer.Deserialize<HarborResponse>(_errorResponsePayload) is ErrorResponse error
            ? error.Message.Length
            : -1;
}
