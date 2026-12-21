using System.Buffers;
using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using MessagePack;
using TUnit.Core;

namespace Harbor.Ipc.Tests;

/// <summary>
///     F7/F8/F9 memory gates: response frames keep the standard MessagePack
///     bytes, bulk byte[] fields are written to the stream without a second
///     copy, domain serialization copies the payload once, and the framed
///     writer does not retain multi-megabyte buffers per thread.
/// </summary>
[NotInParallel]
public class WireCodecMemoryGates
{
    [Test]
    public async Task WriteResponseAsync_MatchesStandardWireBytes_ForOkErrorAndEventEnvelope()
    {
        byte[] small = [1, 2, 3];
        byte[] medium = Enumerable.Range(0, 600).Select(static i => (byte)(i % 251)).ToArray();
        byte[] large = Enumerable.Range(0, 70_000).Select(static i => (byte)(i % 251)).ToArray();
        Guid id = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

        HarborResponse[] responses =
        [
            new OkResponse { RequestId = id, Payload = small },
            new OkResponse { RequestId = id, Payload = medium },
            new OkResponse { RequestId = id, Payload = large },
            new OkResponse { RequestId = id, Payload = [] },
            new OkResponse { RequestId = id },
            new ErrorResponse { RequestId = id, Message = "boom" },
            new EventEnvelope { EventBytes = medium, Sequence = 7, TargetClientId = "client-1" },
            new EventEnvelope { EventBytes = large, Sequence = 8 },
            new EventEnvelope { Sequence = 9 },
        ];

        int index = 0;
        foreach (HarborResponse response in responses)
        {
            byte[] frame = await WriteFrameAsync(response);
            uint declared = BinaryPrimitives.ReadUInt32BigEndian(frame);
            await Assert.That((int)declared).IsEqualTo(frame.Length - WireCodecHeaderProbe())
                .Because($"frame {index} carries its big-endian payload length");

            byte[] actualPayload = frame[4..];
            byte[] expectedPayload = MessagePackSerializer.Serialize(response);
            await Assert.That(actualPayload.AsSpan().SequenceEqual(expectedPayload)).IsTrue()
                .Because($"frame {index} must keep the standard MessagePack wire shape");
            index++;
        }
    }

    [Test]
    public async Task WriteResponseAsync_WritesBulkPayloadsDirectlyFromTheirArrays()
    {
        byte[] payload = Enumerable.Range(0, 128 * 1024).Select(static i => (byte)(i % 251)).ToArray();
        Guid id = Guid.Parse("ffeeddcc-bbaa-9988-7766-554433221100");

        var okStream = new SegmentRecordingStream();
        var okResponse = new OkResponse { RequestId = id, Payload = payload };
        await WireCodec.WriteResponseAsync(okStream, okResponse);
        await Assert.That(okStream.Segments.Any(segment =>
                segment.Array is not null
                && ReferenceEquals(segment.Array, payload)
                && segment.Offset == 0
                && segment.Count == payload.Length)).IsTrue()
            .Because("OkResponse.Payload must reach the stream from the payload array, not a frame copy");
        await Assert.That(okStream.Bytes.AsSpan().SequenceEqual(ExpectedFrame(okResponse))).IsTrue();

        var envelopeStream = new SegmentRecordingStream();
        var envelope = new EventEnvelope
        {
            RequestId = id,
            EventBytes = payload,
            Sequence = 42,
            TargetClientId = "client-7",
        };
        await WireCodec.WriteResponseAsync(envelopeStream, envelope);
        await Assert.That(envelopeStream.Segments.Any(segment =>
                segment.Array is not null
                && ReferenceEquals(segment.Array, payload)
                && segment.Offset == 0
                && segment.Count == payload.Length)).IsTrue()
            .Because("EventEnvelope.EventBytes must reach the stream from the event array, not a frame copy");
        await Assert.That(envelopeStream.Bytes.AsSpan().SequenceEqual(ExpectedFrame(envelope))).IsTrue();
    }

    [Test]
    public async Task SerializeDomain_LargeAgentMessageList_MaterializesWithASinglePayloadCopy()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Tripwire is Linux-only: GC accounting varies across OS runtimes.");
            return;
        }

        const int messageCount = 200;
        const int contentChars = 4_096;
        string content = new('x', contentChars);
        var messages = new List<AgentMessage>(messageCount);
        for (int i = 0; i < messageCount; i++)
        {
            messages.Add(TestMessages.User(content, id: $"m-{i}", sessionId: "s1"));
        }

        IReadOnlyList<AgentMessage> list = messages;
        for (int i = 0; i < 2; i++)
            _ = WireCodec.SerializeDomain(list);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long before = GC.GetAllocatedBytesForCurrentThread();
        byte[] bytes = WireCodec.SerializeDomain(list);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        TestContext.Current?.Output.WriteLine(
            $"serialize-domain-alloc: {allocated} B for a {bytes.Length} B payload "
            + $"(budget {bytes.Length + 128 * 1024} B)");

        await Assert.That(bytes.Length).IsGreaterThan(messageCount * contentChars);
        await Assert.That(allocated).IsGreaterThan(0L);
        await Assert.That(allocated).IsLessThanOrEqualTo(bytes.Length + 128L * 1024L)
            .Because("pooled chunk growth must not allocate a second payload-sized growth buffer");
    }

    [Test]
    public async Task PooledFrameBuffer_DoesNotCacheLargeBuffersOnTheThread()
    {
        Type frameBufferType = typeof(WireCodec).Assembly.GetType(
            "Harbor.Ipc.Protocol.PooledFrameBuffer", throwOnError: true)!;
        FieldInfo cachedField = frameBufferType.GetField(
            "t_cached", BindingFlags.NonPublic | BindingFlags.Static)!;
        MethodInfo rent = frameBufferType.GetMethod(
            "Rent", BindingFlags.Public | BindingFlags.Static)!;

        object large = rent.Invoke(null, null)!;
        try
        {
            var writer = (IBufferWriter<byte>)large;
            writer.GetSpan(64 * 1024);
            writer.Advance(64 * 1024);
        }
        finally
        {
            ((IDisposable)large).Dispose();
        }

        object? cachedAfterLarge = cachedField.GetValue(null);
        await Assert.That(cachedAfterLarge).IsNull()
            .Because("a multi-megabyte frame buffer must go back to ArrayPool, not stay rooted per thread");

        object small = rent.Invoke(null, null)!;
        ((IDisposable)small).Dispose();
        object? cachedAfterSmall = cachedField.GetValue(null);
        await Assert.That(cachedAfterSmall).IsNotNull()
            .Because("small steady-state frames still reuse the bounded per-thread wrapper");
    }

    private static int WireCodecHeaderProbe() => 4;

    private static byte[] ExpectedFrame(HarborResponse response)
    {
        byte[] payload = MessagePackSerializer.Serialize(response);
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)payload.Length);
        payload.CopyTo(frame, 4);
        return frame;
    }

    private static async Task<byte[]> WriteFrameAsync(HarborResponse response)
    {
        using var stream = new MemoryStream();
        await WireCodec.WriteResponseAsync(stream, response);
        byte[] frame = stream.ToArray();
        await Assert.That(frame.Length).IsGreaterThanOrEqualTo(4);
        return frame;
    }

    private sealed class SegmentRecordingStream : Stream
    {
        private readonly MemoryStream _bytes = new();

        public List<(byte[]? Array, int Offset, int Count)> Segments { get; } = [];
        public byte[] Bytes => _bytes.ToArray();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _bytes.Length;
        public override long Position
        {
            get => _bytes.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            _bytes.Write(buffer, offset, count);

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (MemoryMarshal.TryGetArray(buffer, out ArraySegment<byte> segment) && segment.Array is not null)
            {
                Segments.Add((segment.Array, segment.Offset, segment.Count));
            }
            else
            {
                Segments.Add((null, 0, buffer.Length));
            }

            _bytes.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken);
            return Task.CompletedTask;
        }
    }
}
