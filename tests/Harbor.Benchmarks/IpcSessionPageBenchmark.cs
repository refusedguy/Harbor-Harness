using System.Buffers;
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc.Protocol;
using MessagePack;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the typed history-page payload at realistic sizes (50 and 500
///     messages) on both the array overload and the pooled
///     <see cref="ReadOnlySequence{T}" /> path the server/client read, plus the
///     <see cref="OkResponse" /> union carrying that page as <c>Payload</c>.
///     Compare this with <see cref="IpcSerializationBenchmark" />, whose
///     <c>MessageCount=16/64</c> rows keep the v3/v4 migration comparison.
///     <para><b>Measurement contract (#408)</b> — what each row includes:</para>
///     <list type="bullet">
///         <item><c>Operation:</c> one <see cref="SessionMessagePageCodec.Serialize" />
///         call, one <see cref="SessionMessagePageCodec.Deserialize(byte[], CancellationToken)" />
///         call, one <see cref="SessionMessagePageCodec.Deserialize(ReadOnlySequence{byte}, CancellationToken)" />
///         call, or one <c>MessagePackSerializer</c> serialize/deserialize of the
///         <see cref="HarborResponse" /> union carrying an <see cref="OkResponse" />.</item>
///         <item><c>Payload:</c> a deterministic page of <c>MessageCount</c>
///         alternating user/assistant messages; each user message has 192
///         deterministic characters, each assistant message has a 384-character
///         text part plus a real tool call, and the page carries a cursor and
///         <c>HasEarlier = true</c>.</item>
///         <item><c>StateReset:</c> none per iteration — the page graph, serialized
///         page bytes and prepared response bytes are immutable fixtures built in
///         <c>GlobalSetup</c>; deserialize rows read over the same prepared array.</item>
///         <item><c>Drain:</c> no queue, pipe, or async writer is involved.</item>
///         <item><c>RetainedState:</c> the prepared page, its message graph, and the
///         serialized page/response byte arrays stay rooted for the class lifetime.</item>
///         <item><c>AwaitSemantics:</c> every row is synchronous; no task is awaited.</item>
///         <item><c>AllocAttribution:</c> serialize rows allocate the returned byte array
///         and pooled encoder staging; deserialize rows allocate the decoded page/message
///         graph and its strings, not the input buffer.</item>
///     </list>
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class IpcSessionPageBenchmark
{
    private SessionMessagePage _page = null!;
    private byte[] _pagePayload = null!;
    private HarborResponse _response = null!;
    private byte[] _responsePayload = null!;

    [Params(50, 500)]
    public int MessageCount;

    [GlobalSetup]
    public void Setup()
    {
        _page = IpcBenchmarkFixtures.BuildPage(MessageCount);
        _pagePayload = SessionMessagePageCodec.Serialize(_page);
        _response = new OkResponse
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
            Payload = _pagePayload,
        };
        _responsePayload = MessagePackSerializer.Serialize<HarborResponse>(_response);
    }

    [Benchmark(Description = "SessionMessagePageCodec.Serialize")]
    public byte[] SerializeSessionPage() => SessionMessagePageCodec.Serialize(_page);

    [Benchmark(Description = "SessionMessagePageCodec.Deserialize (byte[], production page)")]
    public int DeserializeSessionPage_Array() =>
        SessionMessagePageCodec.Deserialize(_pagePayload)?.Messages.Count ?? 0;

    [Benchmark(Description = "SessionMessagePageCodec.Deserialize (ReadOnlySequence slice)")]
    public int DeserializeSessionPage_Sequence() =>
        SessionMessagePageCodec.Deserialize(new ReadOnlySequence<byte>(_pagePayload))?.Messages.Count ?? 0;

    [Benchmark(Description = "MessagePackSerializer.Serialize<HarborResponse> (OkResponse page)")]
    public byte[] SerializeOkResponse() => MessagePackSerializer.Serialize<HarborResponse>(_response);

    [Benchmark(Description = "MessagePackSerializer.Deserialize<HarborResponse> (OkResponse page)")]
    public int DeserializeOkResponse()
    {
        HarborResponse? response = MessagePackSerializer.Deserialize<HarborResponse>(_responsePayload);
        return response is OkResponse { Payload: { } payload } ? payload.Length : 0;
    }
}
