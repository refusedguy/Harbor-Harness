using System.IO.Pipelines;
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc.Protocol;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the real typed <see cref="WireCodec" /> framing round-trip
///     over a persistent in-process <see cref="PipeStream" />: request write +
///     read, <see cref="OkResponse" /> write + read with a 50-message page
///     payload, and <see cref="EventEnvelope" /> write + read. This joins the
///     typed serialization rows with the framing/splice path without socket
///     syscalls or connection setup. A real Unix-domain-socket daemon RPC loop
///     remains a manual/nightly measurement (see <c>docs/BENCHMARKS.md</c>).
///     <para><b>Measurement contract (#408)</b> — what each row includes:</para>
///     <list type="bullet">
///         <item><c>Operation:</c> one <see cref="WireCodec.WriteRequestAsync" /> +
///         <see cref="WireCodec.ReadRequestAsync" /> pair, one
///         <see cref="WireCodec.WriteResponseAsync" /> +
///         <see cref="WireCodec.ReadResponseAsync" /> pair, or one
///         <see cref="WireCodec.WriteResponseAsync" /> + read pair over an
///         <see cref="EventEnvelope" />.</item>
///         <item><c>Payload:</c> a deterministic
///         <see cref="GetMessagesPageRequest" />; an <see cref="OkResponse" />
///         whose <c>Payload</c> is a serialized 50-message
///         <see cref="SessionMessagePage" />; and an <see cref="EventEnvelope" />
///         carrying a serialized tool-end <see cref="HarborEventData" /> with
///         sequence and target-client metadata.</item>
///         <item><c>StateReset:</c> none per iteration — the <see cref="Pipe" />,
///         <see cref="PipeStream" />, and <see cref="PipeReader" /> persist across
///         iterations; connection setup is excluded. <c>DrainPipe</c> empties any
///         leftover bytes between iterations.</item>
///         <item><c>Drain:</c> <c>DrainPipe</c> (<c>[IterationCleanup]</c>) advances the
///         reader past any residue so each iteration starts on an empty pipe.</item>
///         <item><c>RetainedState:</c> the pipe's pooled segments between drains and
///         the read-only request/response/event fixtures.</item>
///         <item><c>AwaitSemantics:</c> every row awaits both the framed write and the
///         framed read; the read completes before the row returns.</item>
///         <item><c>AllocAttribution:</c> write/read rows allocate the framed
///         MessagePack payloads and the decoded request/response/event object graphs;
///         the framing buffers themselves stay pooled.</item>
///     </list>
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class IpcTypedFramingBenchmark
{
    private Pipe _pipe = null!;
    private PipeStream _stream = null!;
    private PipeReader _reader = null!;
    private HarborRequest _pageRequest = null!;
    private HarborResponse _okResponse = null!;
    private HarborResponse _eventEnvelope = null!;

    [GlobalSetup]
    public void Setup()
    {
        _pipe = new Pipe(new PipeOptions(
            pauseWriterThreshold: 4 * 1024 * 1024,
            resumeWriterThreshold: 2 * 1024 * 1024,
            useSynchronizationContext: false));
        _stream = new PipeStream(_pipe);
        _reader = PipeReader.Create(_stream, new StreamPipeReaderOptions(leaveOpen: true));

        _pageRequest = new GetMessagesPageRequest("session-1", 50, "u-950")
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
        };

        SessionMessagePage page = IpcBenchmarkFixtures.BuildPage(50);
        _okResponse = new OkResponse
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
            Payload = SessionMessagePageCodec.Serialize(page),
        };

        HarborEventData toolEnd = new HarborEventToolEnd(
            "tc-001",
            WireCodec.SerializeDomain(new Harbor.Abstractions.Models.ToolResult(
                "Read 42 lines from src/Program.cs",
                IsError: false)));
        _eventEnvelope = new EventEnvelope
        {
            RequestId = IpcBenchmarkFixtures.FixedRequestId,
            EventBytes = WireCodec.SerializeEventData(toolEnd),
            Sequence = 42,
            TargetClientId = "client-7",
        };
    }

    [IterationCleanup]
    public void DrainPipe()
    {
        while (_pipe.Reader.TryRead(out ReadResult result))
        {
            _pipe.Reader.AdvanceTo(result.Buffer.End);
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _reader.Complete();
        _stream.Dispose();
    }

    [Benchmark(Description = "WireCodec typed request roundtrip (GetMessagesPageRequest)")]
    public async Task<HarborRequest?> Roundtrip_Request()
    {
        await WireCodec.WriteRequestAsync(_stream, _pageRequest).ConfigureAwait(false);
        return await WireCodec.ReadRequestAsync(_reader).ConfigureAwait(false);
    }

    [Benchmark(Description = "WireCodec typed OkResponse roundtrip (50-message page payload)")]
    public async Task<HarborResponse?> Roundtrip_OkResponse()
    {
        await WireCodec.WriteResponseAsync(_stream, _okResponse).ConfigureAwait(false);
        return await WireCodec.ReadResponseAsync(_reader).ConfigureAwait(false);
    }

    [Benchmark(Description = "WireCodec typed EventEnvelope roundtrip (spliced event bytes)")]
    public async Task<HarborResponse?> Roundtrip_EventEnvelope()
    {
        await WireCodec.WriteResponseAsync(_stream, _eventEnvelope).ConfigureAwait(false);
        return await WireCodec.ReadResponseAsync(_reader).ConfigureAwait(false);
    }
}
