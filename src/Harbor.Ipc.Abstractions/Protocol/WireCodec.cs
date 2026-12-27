using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Length-prefixed MessagePack framing for a bidirectional pipe/socket
///     stream. Used by both <c>MessagePackRpcServer</c> and
///     <c>MessagePackRpcClient</c>.
/// </summary>
/// <remarks>
///     <para>
///         <b>Frame layout:</b>
///     </para>
///     <list type="number">
///         <item>
///             <c>uint32 BE length</c> — the number of bytes in the payload
///             that follows. Capped at <see cref="MaxFrameBytes" /> to bound
///             memory allocation under adversarial input.
///         </item>
///         <item>
///             <c>byte[length] payload</c> — MessagePack-serialized
///             <see cref="HarborRequest" /> or <see cref="HarborResponse" />.
///         </item>
///     </list>
///     <para>
///         <b>Zero-alloc framing (perf sprint):</b> the write path serializes
///         into a pooled <c>IBufferWriter</c> rented from
///         <see cref="ArrayPool{T}.Shared" />. Bulk byte[] fields already
///         carry MessagePack bytes, so responses splice them straight from
///         their arrays instead of copying them through another serialization
///         pass. The read path frames through <see cref="PipeReader" /> and
///         deserializes straight from the pipe's buffer — no intermediate
///         <c>byte[]</c> is ever allocated for a frame. On a warm connection
///         the framing layer is allocation-free; only the MessagePack object
///         graph itself allocates.
///     </para>
/// </remarks>
public static class WireCodec
{
    /// <summary>
    ///     Hard cap on a single frame's payload size. 64 MiB — generous enough
    ///     for any plausible message history (10k messages × ~6 KB each) while
    ///     still bounded.
    /// </summary>
    public const int MaxFrameBytes = 64 * 1024 * 1024;

    /// <summary>Length-prefix header size in bytes.</summary>
    internal const int HeaderLength = 4;

    /// <summary>
    ///     Hardened MessagePack options shared by every codec operation.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Security:</b> deliberately typed serialization without a
    ///         type-emitting resolver. The type-emitting (assembly-qualified-name)
    ///         resolver was removed from this codec: it let any local process that
    ///         could reach the socket instantiate arbitrary types by name from the
    ///         wire stream — a classic deserialization-gadget RCE surface. With
    ///         typed serialization the concrete target of every
    ///         <c>Deserialize</c> call is fixed at compile time by the
    ///         generic parameter, so a hostile frame can never name its own
    ///         types. Domain payloads (<see cref="OkResponse.Payload" />,
    ///         <see cref="EventEnvelope.EventBytes" />, event DTO fields)
    ///         flow through <see cref="SerializeDomain{T}" /> /
    ///         <see cref="DeserializeDomain{T}" /> which are typed the same
    ///         way; only the known contract + domain POCO shapes may be
    ///         passed there.
    ///     </para>
    ///     <para>
    ///         The options use the AOT-safe default chain plus Harbor's explicit
    ///         domain formatters, and keep v3's permissive nullable/required
    ///         handling so older payloads stay readable.
    ///     </para>
    /// </remarks>
    private static readonly MessagePackSerializerOptions WireOptions =
        new(new MessagePackFormatterResolver(
            MessagePackFormatterFactory.Combine(
                new DomainMessagePackFormatterFactory(),
                MessagePackFormatterFactory.DefaultAot))
        {
            ValidateNullableAnnotations = false,
            ValidateRequiredMembers = false,
        });

    // ── Write path (pooled, single write) ──────────────────────────────────

    /// <summary>
    ///     Serialize and frame-write a <see cref="HarborResponse" /> to the
    ///     given stream. Flushes the stream after writing so server-pushed
    ///     events reach the client promptly.
    /// </summary>
    public static async Task WriteResponseAsync(
        Stream stream,
        HarborResponse response,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // Bulk byte[] fields (domain payloads and event bytes) are already
        // MessagePack-encoded. Splice them straight into the frame instead of
        // copying them through a second MessagePack pass into PooledFrameBuffer.
        if (response is OkResponse { Payload: { } payload } ok
            && await TryWriteOkResponseSplicedAsync(stream, ok.RequestId, payload, ct).ConfigureAwait(false))
        {
            return;
        }

        if (response is EventEnvelope { EventBytes: { } eventBytes } envelope
            && await TryWriteEventEnvelopeSplicedAsync(stream, envelope, eventBytes, ct).ConfigureAwait(false))
        {
            return;
        }

        using PooledFrameBuffer frame = PooledFrameBuffer.Rent();
        frame.Begin();
        MessagePackSerializer.Serialize(frame, response, WireOptions);
        await WriteFrameBufferAsync(stream, frame, ct).ConfigureAwait(false);
    }

    private const byte MessagePackNil = 0xc0;

    private static int BinHeaderLength(int payloadLength) =>
        payloadLength <= byte.MaxValue ? 2
        : payloadLength <= ushort.MaxValue ? 3
        : 5;

    private static void WriteBinHeader(Span<byte> destination, int payloadLength)
    {
        if (payloadLength <= byte.MaxValue)
        {
            destination[0] = 0xc4;
            destination[1] = (byte)payloadLength;
            return;
        }

        if (payloadLength <= ushort.MaxValue)
        {
            destination[0] = 0xc5;
            BinaryPrimitives.WriteUInt16BigEndian(destination[1..], (ushort)payloadLength);
            return;
        }

        destination[0] = 0xc6;
        BinaryPrimitives.WriteUInt32BigEndian(destination[1..], (uint)payloadLength);
    }

    private static async Task<bool> TryWriteOkResponseSplicedAsync(
        Stream stream,
        Guid requestId,
        byte[] payload,
        CancellationToken ct)
    {
        using PooledFrameBuffer template = PooledFrameBuffer.Rent();
        template.Clear();
        HarborResponse templateResponse = new OkResponse { RequestId = requestId };
        MessagePackSerializer.Serialize(template, templateResponse, WireOptions);

        ReadOnlyMemory<byte> templateBytes = template.WrittenMemory;
        if (templateBytes.Length == 0 || templateBytes.Span[^1] != MessagePackNil)
            return false;

        int prefixLength = templateBytes.Length - 1;
        int binHeaderLength = BinHeaderLength(payload.Length);
        long framePayloadLength = (long)prefixLength + binHeaderLength + payload.Length;
        if (framePayloadLength > MaxFrameBytes)
        {
            throw new InvalidOperationException(
                $"Frame payload {framePayloadLength} bytes exceeds cap {MaxFrameBytes}");
        }

        int prefixBytes = HeaderLength + prefixLength + binHeaderLength;
        byte[] staging = ArrayPool<byte>.Shared.Rent(prefixBytes);
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(staging, (uint)framePayloadLength);
            templateBytes.Span[..prefixLength].CopyTo(staging.AsSpan(HeaderLength));
            WriteBinHeader(staging.AsSpan(HeaderLength + prefixLength), payload.Length);

            await stream.WriteAsync(staging.AsMemory(0, prefixBytes), ct).ConfigureAwait(false);
            if (payload.Length > 0)
            {
                await stream.WriteAsync(payload.AsMemory(), ct).ConfigureAwait(false);
            }

            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(staging);
        }

        return true;
    }

    private static async Task<bool> TryWriteEventEnvelopeSplicedAsync(
        Stream stream,
        EventEnvelope envelope,
        byte[] eventBytes,
        CancellationToken ct)
    {
        using PooledFrameBuffer template = PooledFrameBuffer.Rent();
        template.Clear();
        HarborResponse templateResponse = new EventEnvelope
        {
            RequestId = envelope.RequestId,
            EventBytes = null,
            Sequence = envelope.Sequence,
            TargetClientId = envelope.TargetClientId,
        };
        MessagePackSerializer.Serialize(template, templateResponse, WireOptions);

        using PooledFrameBuffer tail = PooledFrameBuffer.Rent();
        tail.Clear();
        var tailBuffer = new BufferWriterWriteBuffer(tail);
        try
        {
            tailBuffer.WriteUInt64(envelope.Sequence);
            DomainWire.WriteString(ref tailBuffer, envelope.TargetClientId);
            tailBuffer.Flush();
        }
        finally
        {
            tailBuffer.Dispose();
        }

        ReadOnlyMemory<byte> templateBytes = template.WrittenMemory;
        ReadOnlyMemory<byte> tailBytes = tail.WrittenMemory;
        int nilOffset = templateBytes.Length - tailBytes.Length - 1;
        if (nilOffset < 0
            || templateBytes.Span[nilOffset] != MessagePackNil
            || !templateBytes.Span[(nilOffset + 1)..].SequenceEqual(tailBytes.Span))
        {
            return false;
        }

        int binHeaderLength = BinHeaderLength(eventBytes.Length);
        long framePayloadLength =
            (long)nilOffset + binHeaderLength + eventBytes.Length + tailBytes.Length;
        if (framePayloadLength > MaxFrameBytes)
        {
            throw new InvalidOperationException(
                $"Frame payload {framePayloadLength} bytes exceeds cap {MaxFrameBytes}");
        }

        int prefixBytes = HeaderLength + nilOffset + binHeaderLength;
        byte[] staging = ArrayPool<byte>.Shared.Rent(prefixBytes);
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(staging, (uint)framePayloadLength);
            templateBytes.Span[..nilOffset].CopyTo(staging.AsSpan(HeaderLength));
            WriteBinHeader(staging.AsSpan(HeaderLength + nilOffset), eventBytes.Length);

            await stream.WriteAsync(staging.AsMemory(0, prefixBytes), ct).ConfigureAwait(false);
            if (eventBytes.Length > 0)
            {
                await stream.WriteAsync(eventBytes.AsMemory(), ct).ConfigureAwait(false);
            }

            if (tailBytes.Length > 0)
            {
                await stream.WriteAsync(tailBytes, ct).ConfigureAwait(false);
            }

            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(staging);
        }

        return true;
    }

    /// <summary>
    ///     Serialize and frame-write a <see cref="HarborRequest" /> to the
    ///     given stream.
    /// </summary>
    public static async Task WriteRequestAsync(
        Stream stream,
        HarborRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using PooledFrameBuffer frame = PooledFrameBuffer.Rent();
        frame.Begin();
        MessagePackSerializer.Serialize(frame, request, WireOptions);
        await WriteFrameBufferAsync(stream, frame, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     Frame-write a raw payload: header + payload are copied into one
    ///     pooled buffer and emitted with a single <see cref="Stream.WriteAsync" />.
    ///     Steady-state allocation: zero (the buffer is rented and returned).
    /// </summary>
    public static async ValueTask WriteFrameAsync(
        Stream stream,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct = default)
    {
        if (payload.Length > MaxFrameBytes)
        {
            throw new InvalidOperationException(
                $"Frame payload {payload.Length} bytes exceeds cap {MaxFrameBytes}");
        }

        int total = HeaderLength + payload.Length;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(total);
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)payload.Length);
            payload.Span.CopyTo(buffer.AsSpan(HeaderLength));
            await stream.WriteAsync(buffer.AsMemory(0, total), ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async ValueTask WriteFrameBufferAsync(
        Stream stream,
        PooledFrameBuffer frame,
        CancellationToken ct)
    {
        if (frame.PayloadLength > MaxFrameBytes)
        {
            throw new InvalidOperationException(
                $"Frame payload {frame.PayloadLength} bytes exceeds cap {MaxFrameBytes}");
        }

        frame.Finish();
        await stream.WriteAsync(frame.FrameMemory, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    // ── Read path (PipeReader, zero-copy) ──────────────────────────────────

    /// <summary>
    ///     Frame-level read: waits for one complete frame and returns its
    ///     payload slice <b>without consuming it</b> — the caller must call
    ///     <c>reader.AdvanceTo(payload.End)</c> (or complete the reader)
    ///     before the next <see cref="ReadFrameAsync" /> call, and must finish
    ///     reading the slice before then as well. Returns
    ///     <see langword="null" /> on clean EOF at a frame boundary.
    /// </summary>
    public static async ValueTask<ReadOnlySequence<byte>?> ReadFrameAsync(
        PipeReader reader,
        CancellationToken ct = default)
    {
        while (true)
        {
            ReadResult result = await reader.ReadAsync(ct).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;

            if (buffer.Length < HeaderLength)
            {
                // Clean EOF at a frame boundary (or with a partial header,
                // which the Stream-based codec also treated as a clean close).
                if (result.IsCompleted)
                {
                    reader.AdvanceTo(buffer.End);
                    return null;
                }

                reader.AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            uint length = ReadHeaderLength(buffer);
            if (length > MaxFrameBytes)
            {
                reader.AdvanceTo(buffer.Start, buffer.End);
                throw new InvalidOperationException(
                    $"Incoming frame length {length} exceeds cap {MaxFrameBytes}");
            }

            if (buffer.Length < HeaderLength + length)
            {
                if (result.IsCompleted)
                {
                    reader.AdvanceTo(buffer.End);
                    throw new EndOfStreamException("Peer closed connection mid-frame");
                }

                reader.AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            return buffer.Slice(HeaderLength, length);
        }
    }

    /// <summary>
    ///     Read one framed <see cref="HarborRequest" /> from a persistent
    ///     <see cref="PipeReader" />. Returns <see langword="null" /> when the
    ///     peer has closed the connection cleanly at a frame boundary.
    /// </summary>
    /// <remarks>
    ///     <paramref name="reader" /> must be owned by the caller and persist
    ///     across calls (one per connection) — a per-call reader would discard
    ///     any bytes over-read past the current frame. Deserialization reads
    ///     directly from the pipe's pooled buffer; no payload copy is made.
    /// </remarks>
    public static async Task<HarborRequest?> ReadRequestAsync(
        PipeReader reader,
        CancellationToken ct = default)
        => await ReadFramedAsync<HarborRequest>(reader, ct).ConfigureAwait(false);

    /// <summary>
    ///     Read one framed <see cref="HarborResponse" /> from a persistent
    ///     <see cref="PipeReader" />. Returns <see langword="null" /> when the
    ///     peer has closed the connection cleanly at a frame boundary.
    /// </summary>
    /// <remarks>
    ///     <paramref name="reader" /> must be owned by the caller and persist
    ///     across calls (one per connection). Deserialization reads directly
    ///     from the pipe's pooled buffer; no payload copy is made.
    /// </remarks>
    public static async Task<HarborResponse?> ReadResponseAsync(
        PipeReader reader,
        CancellationToken ct = default)
        => await ReadFramedAsync<HarborResponse>(reader, ct).ConfigureAwait(false);

    /// <summary>
    ///     Read one framed response without materializing its
    ///     <see cref="OkResponse.Payload" /> or <see cref="EventEnvelope.EventBytes" />
    ///     into a <c>byte[]</c>. The returned slices borrow the reader's buffer;
    ///     the caller decodes them and then calls
    ///     <c>reader.AdvanceTo(frame.Frame.End)</c>.
    /// </summary>
    public static async ValueTask<WireResponseFrame?> ReadResponseFrameAsync(
        PipeReader reader,
        CancellationToken ct = default)
    {
        ReadOnlySequence<byte>? frame = await ReadFrameAsync(reader, ct).ConfigureAwait(false);
        return frame is null ? null : ParseResponseFrame(frame.Value);
    }

    private static WireResponseFrame ParseResponseFrame(ReadOnlySequence<byte> frame)
    {
        var reader = new ReadOnlySequenceReadBuffer(frame);
        try
        {
            int outer = reader.ReadArrayHeader();
            if (outer != 2)
            {
                throw new MessagePackSerializationException(
                    $"HarborResponse payload expects 2 fields, found {outer}.");
            }

            int tag = reader.ReadInt32();
            int fieldCount = reader.ReadArrayHeader();
            Guid requestId = MessagePackSerializer.Deserialize<ReadOnlySequenceReadBuffer, Guid>(
                ref reader, WireOptions);
            switch (tag)
            {
                case 0:
                {
                    ReadOnlySequence<byte> payload = default;
                    bool hasPayload = false;
                    if (fieldCount > 1 && !reader.TryReadNil())
                    {
                        int length = reader.ReadBinHeader();
                        long offset = reader.BytesConsumed;
                        payload = frame.Slice(offset, length);
                        reader.Advance(length);
                        hasPayload = true;
                    }

                    for (int i = 2; i < fieldCount; i++)
                    {
                        reader.Skip();
                    }

                    return new WireResponseFrame(
                        WireResponseKind.Ok,
                        requestId,
                        frame,
                        payload,
                        hasPayload,
                        null,
                        0,
                        null);
                }
                case 1:
                {
                    string message = fieldCount > 1
                        ? DomainWire.ReadString(ref reader) ?? string.Empty
                        : string.Empty;
                    for (int i = 2; i < fieldCount; i++)
                    {
                        reader.Skip();
                    }

                    return new WireResponseFrame(
                        WireResponseKind.Error,
                        requestId,
                        frame,
                        default,
                        false,
                        message,
                        0,
                        null);
                }
                case 2:
                {
                    ReadOnlySequence<byte> eventBytes = default;
                    bool hasEventBytes = false;
                    if (fieldCount > 1 && !reader.TryReadNil())
                    {
                        int length = reader.ReadBinHeader();
                        long offset = reader.BytesConsumed;
                        eventBytes = frame.Slice(offset, length);
                        reader.Advance(length);
                        hasEventBytes = true;
                    }

                    ulong sequence = fieldCount > 2 ? reader.ReadUInt64() : 0;
                    string? targetClientId = fieldCount > 3 ? DomainWire.ReadString(ref reader) : null;
                    for (int i = 4; i < fieldCount; i++)
                    {
                        reader.Skip();
                    }

                    return new WireResponseFrame(
                        WireResponseKind.Event,
                        requestId,
                        frame,
                        eventBytes,
                        hasEventBytes,
                        null,
                        sequence,
                        targetClientId);
                }
                default:
                    throw new MessagePackSerializationException($"Unknown HarborResponse tag {tag}.");
            }
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>
    ///     Read one framed <see cref="HarborRequest" /> /
    ///     <see cref="HarborResponse" /> — the shared framing core: wait for a
    ///     complete frame via <see cref="ReadFrameAsync" />, deserialize
    ///     straight from the pipe buffer, then consume the frame.
    /// </summary>
    private static async Task<T?> ReadFramedAsync<T>(PipeReader reader, CancellationToken ct)
        where T : class
    {
        ReadOnlySequence<byte>? payload = await ReadFrameAsync(reader, ct).ConfigureAwait(false);
        if (payload is null)
        {
            return null;
        }

        ReadOnlySequence<byte> payloadSlice = payload.Value;
        T value;
        try
        {
            ct.ThrowIfCancellationRequested();
            value = MessagePackSerializer.Deserialize<T>(payloadSlice, WireOptions);
        }
        catch
        {
            // Consume the frame so the stream stays in sync — mirrors the
            // Stream-based codec, which had always fully read the payload
            // before deserializing.
            reader.AdvanceTo(payloadSlice.End);
            throw;
        }

        reader.AdvanceTo(payloadSlice.End);
        return value;
    }

    /// <summary>
    ///     Decode the big-endian length header. Fast path: the header lives in
    ///     one segment. The cross-segment case (≤ 3 continuation bytes) is a
    ///     rare fallback that never allocates.
    /// </summary>
    private static uint ReadHeaderLength(in ReadOnlySequence<byte> buffer)
    {
        ReadOnlySequence<byte> header = buffer.Slice(0, HeaderLength);
        if (header.IsSingleSegment)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(header.FirstSpan);
        }

        uint value = 0;
        foreach (ReadOnlyMemory<byte> segment in header)
        {
            foreach (byte b in segment.Span)
            {
                value = (value << 8) | b;
            }
        }

        return value;
    }

    /// <summary>
    ///     Decode one framed request payload produced by
    ///     <see cref="WriteRequestAsync" /> from a rented buffer slice.
    /// </summary>
    public static HarborRequest? DeserializeRequest(
        ReadOnlySpan<byte> payload,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return MessagePackSerializer.Deserialize<HarborRequest>(payload, WireOptions);
    }

    /// <summary>
    ///     Serialize a domain object (e.g. <c>Session</c>, <c>AgentMessage</c>,
    ///     <c>ToolResult</c>, or a list of them) to typed MessagePack bytes for
    ///     use as a response <see cref="OkResponse.Payload" /> or an event
    ///     field. The wire form carries NO type metadata — the caller supplies
    ///     the concrete type via the generic parameter.
    /// </summary>
    /// <remarks>
    ///     Only known contract/domain POCO types should flow through this
    ///     helper; see <see cref="WireOptions" /> for the threat model this
    ///     closes. Signature and call sites are unchanged from the previous
    ///     (type-metadata-emitting) implementation — only the bytes on the
    ///     wire differ, and both IPC peers ship from the same build.
    /// </remarks>
    public static byte[] SerializeDomain<T>(T value, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (typeof(T) == typeof(IReadOnlyList<Session>))
        {
            return SerializeReadOnlyList((IReadOnlyList<Session>?)(object?)value, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<AgentMessage>))
        {
            return SerializeReadOnlyList((IReadOnlyList<AgentMessage>?)(object?)value, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ToolResultMessage>))
        {
            return SerializeReadOnlyList((IReadOnlyList<ToolResultMessage>?)(object?)value, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<AgentDefinition>))
        {
            return SerializeReadOnlyList((IReadOnlyList<AgentDefinition>?)(object?)value, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ProviderId>))
        {
            return SerializeReadOnlyList((IReadOnlyList<ProviderId>?)(object?)value, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ModelInfo>))
        {
            return SerializeReadOnlyList((IReadOnlyList<ModelInfo>?)(object?)value, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ToolDescriptor>))
        {
            return SerializeReadOnlyList((IReadOnlyList<ToolDescriptor>?)(object?)value, ct);
        }

        return MessagePackSerializer.Serialize(value, WireOptions);
    }

    /// <summary>
    ///     Serialize the daemon liveness handshake attached to a
    ///     <see cref="ConnectRequest" /> reply using explicit AOT-safe MessagePack
    ///     encoding. Never consults a resolver.
    /// </summary>
    public static byte[] SerializeDaemonHandshake(DaemonHandshakeInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(5);
            buffer.WriteInt32(info.Pid);
            DomainWire.WriteString(ref buffer, info.Version);
            buffer.WriteInt64(info.StartedUnixMs);
            buffer.WriteInt32(info.ProtocolVersion);
            if (info.Capabilities is null)
            {
                buffer.WriteNil();
            }
            else
            {
                buffer.WriteArrayHeader(info.Capabilities.Length);
                for (int i = 0; i < info.Capabilities.Length; i++)
                {
                    DomainWire.WriteString(ref buffer, info.Capabilities[i]);
                }
            }

            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>
    ///     Decode a daemon handshake payload produced by
    ///     <see cref="SerializeDaemonHandshake" />. Returns <see langword="null" />
    ///     for a missing payload or a pre-handshake server that returned none.
    /// </summary>
    public static DaemonHandshakeInfo? DeserializeDaemonHandshake(byte[]? payload)
    {
        if (payload is null || payload.Length == 0)
        {
            return null;
        }

        var reader = new ReadOnlySpanReadBuffer(payload);
        try
        {
            if (reader.TryReadNil())
            {
                return null;
            }

            int count = reader.ReadArrayHeader();
            if (count < 2)
            {
                throw new MessagePackSerializationException(
                    $"Daemon handshake payload expects at least 2 fields, found {count}.");
            }

            int pid = reader.ReadInt32();
            string version = DomainWire.ReadString(ref reader) ?? string.Empty;
            long startedUnixMs = count > 2 ? reader.ReadInt64() : 0;
            int protocolVersion = count > 3 ? reader.ReadInt32() : 0;
            string[]? capabilities = null;
            if (count > 4 && !reader.TryReadNil())
            {
                int capCount = reader.ReadArrayHeader();
                capabilities = new string[capCount];
                for (int i = 0; i < capCount; i++)
                {
                    capabilities[i] = DomainWire.ReadString(ref reader) ?? string.Empty;
                }
            }

            return new DaemonHandshakeInfo(pid, version, startedUnixMs, protocolVersion, capabilities);
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>
    ///     Serialize a <see cref="HarborEventData" /> wire DTO using the explicit
    ///     AOT-safe event codec. Never consults a resolver.
    /// </summary>
    public static byte[] SerializeEventData(HarborEventData value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            HarborEventDataCodec.Serialize(ref buffer, value);
            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>
    ///     Deserialize a <see cref="HarborEventData" /> wire DTO using the explicit
    ///     AOT-safe event codec. Never consults a resolver.
    /// </summary>
    public static HarborEventData? DeserializeEventData(byte[]? bytes, CancellationToken ct = default)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return default;
        }

        ct.ThrowIfCancellationRequested();
        var reader = new ReadOnlySpanReadBuffer(bytes);
        try
        {
            var state = new DeserializeState(64, bytes.Length);
            return HarborEventDataCodec.Deserialize(ref reader, ref state);
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>
    ///     Decode a framed event payload straight into the domain
    ///     <see cref="Harbor.Ipc.HarborEvent" /> union from a pooled slice, with no
    ///     intermediate <c>byte[]</c> for the event or its nested domain payloads.
    /// </summary>
    public static Harbor.Ipc.HarborEvent? DeserializeEvent(
        ReadOnlySequence<byte> bytes,
        CancellationToken ct = default)
    {
        if (bytes.Length == 0)
        {
            return default;
        }

        ct.ThrowIfCancellationRequested();
        var reader = new ReadOnlySequenceReadBuffer(bytes);
        try
        {
            var state = new DeserializeState(64, bytes.Length);
            return HarborEventDomainCodec.Deserialize(ref reader, ref state, bytes, ct);
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>
    ///     Deserialize typed MessagePack bytes produced by
    ///     <see cref="SerializeDomain{T}" /> back into an instance of
    ///     <typeparamref name="T" />.
    /// </summary>
    /// <remarks>
    ///     Because the target type is fixed at compile time, deserialization
    ///     can never instantiate a type named by the stream — even if the
    ///     peer is hostile.
    /// </remarks>
    public static T? DeserializeDomain<T>(byte[]? bytes, CancellationToken ct = default)
    {
        if (bytes is null || bytes.Length == 0) return default;
        return DeserializeDomain<T>(new ReadOnlySequence<byte>(bytes), ct);
    }

    /// <summary>
    ///     Decode a typed domain payload directly from a pooled
    ///     <see cref="ReadOnlySequence{T}" /> slice.
    /// </summary>
    public static T? DeserializeDomain<T>(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
    {
        if (bytes.Length == 0) return default;
        ct.ThrowIfCancellationRequested();

        if (typeof(T) == typeof(IReadOnlyList<Session>))
        {
            return (T?)(object?)DeserializeReadOnlyList<Session>(bytes, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<AgentMessage>))
        {
            return (T?)(object?)DeserializeReadOnlyList<AgentMessage>(bytes, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ToolResultMessage>))
        {
            return (T?)(object?)DeserializeReadOnlyList<ToolResultMessage>(bytes, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<AgentDefinition>))
        {
            return (T?)(object?)DeserializeReadOnlyList<AgentDefinition>(bytes, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ProviderId>))
        {
            return (T?)(object?)DeserializeReadOnlyList<ProviderId>(bytes, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ModelInfo>))
        {
            return (T?)(object?)DeserializeReadOnlyList<ModelInfo>(bytes, ct);
        }

        if (typeof(T) == typeof(IReadOnlyList<ToolDescriptor>))
        {
            return (T?)(object?)DeserializeReadOnlyList<ToolDescriptor>(bytes, ct);
        }

        ReadOnlySequence<byte> sequence = bytes;
        return MessagePackSerializer.Deserialize<T>(sequence, WireOptions);
    }

    private static byte[] SerializeReadOnlyList<TItem>(
        IReadOnlyList<TItem>? value,
        CancellationToken ct)
        where TItem : class
    {
        ct.ThrowIfCancellationRequested();
        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            if (value is null)
            {
                buffer.WriteNil();
            }
            else
            {
                buffer.WriteArrayHeader(value.Count);
                for (int i = 0; i < value.Count; i++)
                {
                    WriteListDomainItem<TItem, BufferWriterWriteBuffer>(ref buffer, value[i]);
                }
            }

            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    private static IReadOnlyList<TItem>? DeserializeReadOnlyList<TItem>(
        ReadOnlySequence<byte> bytes,
        CancellationToken ct)
        where TItem : class
    {
        ct.ThrowIfCancellationRequested();
        var reader = new ReadOnlySequenceReadBuffer(bytes);
        try
        {
            var state = new DeserializeState(64, bytes.Length);
            if (reader.TryReadNil())
            {
                return null;
            }

            int count = reader.ReadArrayHeader(ref state);
            var items = new List<TItem>(count);
            for (int i = 0; i < count; i++)
            {
                TItem? item = ReadListDomainItem<TItem, ReadOnlySequenceReadBuffer>(ref reader, ref state);
                if (item is not null)
                {
                    items.Add(item);
                }
            }

            return items;
        }
        finally
        {
            reader.Dispose();
        }
    }

    private static void WriteListDomainItem<TItem, TWriteBuffer>(
        ref TWriteBuffer writer,
        TItem? item)
        where TItem : class
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (item is null)
        {
            writer.WriteNil();
            return;
        }

        if (typeof(TItem) == typeof(Session))
        {
            SessionMessageBodies.WriteSession(ref writer, (Session)(object)item);
        }
        else if (typeof(TItem) == typeof(AgentMessage))
        {
            DomainMessageBodies.WriteAgentMessage(ref writer, (AgentMessage)(object)item);
        }
        else if (typeof(TItem) == typeof(ToolResultMessage))
        {
            DomainMessageBodies.WriteToolResultMessage(ref writer, (ToolResultMessage)(object)item);
        }
        else if (typeof(TItem) == typeof(AgentDefinition))
        {
            DomainMessageBodies.WriteAgentDefinition(ref writer, (AgentDefinition)(object)item);
        }
        else if (typeof(TItem) == typeof(ProviderId))
        {
            SessionMessageBodies.WriteProviderId(ref writer, (ProviderId)(object)item);
        }
        else if (typeof(TItem) == typeof(ModelInfo))
        {
            DomainMessageBodies.WriteModelInfo(ref writer, (ModelInfo)(object)item);
        }
        else if (typeof(TItem) == typeof(ToolDescriptor))
        {
            SessionMessageBodies.WriteToolDescriptor(ref writer, (ToolDescriptor)(object)item);
        }
        else
        {
            throw new InvalidOperationException($"Unsupported IPC list item type {typeof(TItem).Name}.");
        }
    }

    private static TItem? ReadListDomainItem<TItem, TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TItem : class
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        if (typeof(TItem) == typeof(Session))
        {
            return (TItem?)(object?)SessionMessageBodies.ReadSession(ref reader, ref state);
        }

        if (typeof(TItem) == typeof(AgentMessage))
        {
            return (TItem?)(object?)DomainMessageBodies.ReadAgentMessage(ref reader, ref state);
        }

        if (typeof(TItem) == typeof(ToolResultMessage))
        {
            return (TItem?)(object?)DomainMessageBodies.ReadToolResultMessage(ref reader, ref state);
        }

        if (typeof(TItem) == typeof(AgentDefinition))
        {
            return (TItem?)(object?)DomainMessageBodies.ReadAgentDefinition(ref reader, ref state);
        }

        if (typeof(TItem) == typeof(ProviderId))
        {
            return (TItem?)(object?)SessionMessageBodies.ReadProviderId(ref reader);
        }

        if (typeof(TItem) == typeof(ModelInfo))
        {
            return (TItem?)(object?)DomainMessageBodies.ReadModelInfo(ref reader, ref state);
        }

        if (typeof(TItem) == typeof(ToolDescriptor))
        {
            return (TItem?)(object?)SessionMessageBodies.ReadToolDescriptor(ref reader, ref state);
        }

        throw new InvalidOperationException($"Unsupported IPC list item type {typeof(TItem).Name}.");
    }
}

/// <summary>
///     A single frame buffer rented from <see cref="ArrayPool{T}.Shared" />:
///     <c>[4-byte BE header][payload]</c>. Doubles as an
///     <see cref="IBufferWriter{T}" /> so MessagePack serializes directly
///     into the rented array — no intermediate output allocation. Grows by
///     re-renting a larger pooled array when the payload outgrows the current
///     one. The wrapper object itself is recycled through a per-thread
///     single-slot cache so the steady-state write path is allocation-free.
/// </summary>
internal sealed class PooledFrameBuffer : IBufferWriter<byte>, IDisposable
{
    private const int InitialCapacity = 1024;

    /// <summary>
    ///     Largest buffer kept alive in the per-thread instance cache. Larger
    ///     buffers go back to <see cref="ArrayPool{T}.Shared" /> instead of
    ///     staying rooted on the thread that wrote one big frame.
    /// </summary>
    private const int MaxCachedBufferBytes = 16 * 1024;

    // Recycle cache is a separate static class: the analyzer forbids
    // instance-method writes to static fields (S2696).
    [ThreadStatic]
    private static PooledFrameBuffer? t_cached;

    private static PooledFrameBuffer? RentCached()
    {
        PooledFrameBuffer? cached = t_cached;
        t_cached = null;
        return cached;
    }

    private static void RecycleCached(PooledFrameBuffer instance) => t_cached ??= instance;

    private byte[] _buffer;
    private int _count;
    private bool _returned;

    private PooledFrameBuffer() => _buffer = ArrayPool<byte>.Shared.Rent(InitialCapacity);

    /// <summary>Rents a frame buffer (recycled instance when available).</summary>
    public static PooledFrameBuffer Rent()
    {
        PooledFrameBuffer? cached = RentCached();
        if (cached is not null)
        {
            cached._returned = false;
            return cached;
        }

        return new PooledFrameBuffer();
    }

    /// <summary>
    ///     Reserves the header bytes. Must be called once, before any payload
    ///     serialization, so header and payload end up contiguous.
    /// </summary>
    public void Begin() => _count = WireCodec.HeaderLength;

    /// <summary>Restarts writing at offset zero (used for small templates).</summary>
    public void Clear() => _count = 0;

    /// <summary>Payload bytes serialized so far.</summary>
    public int PayloadLength => _count - WireCodec.HeaderLength;

    /// <summary>The whole frame (header + payload) as one contiguous memory.</summary>
    public Memory<byte> FrameMemory => _buffer.AsMemory(0, _count);

    /// <summary>Everything written since <see cref="Begin" /> or <see cref="Clear" />.</summary>
    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _count);

    /// <summary>Writes the payload length into the reserved header.</summary>
    public void Finish() => BinaryPrimitives.WriteUInt32BigEndian(_buffer, (uint)PayloadLength);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_returned)
        {
            return;
        }

        _returned = true;
        _count = 0;
        if (_buffer.Length > MaxCachedBufferBytes)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = Array.Empty<byte>();
            return;
        }

        RecycleCached(this);
    }

    /// <inheritdoc />
    public Memory<byte> GetMemory(int sizeHint = 0) => EnsureCapacity(sizeHint).AsMemory(_count);

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0) => EnsureCapacity(sizeHint).AsSpan(_count);

    /// <inheritdoc />
    public void Advance(int count) => _count += count;

    private byte[] EnsureCapacity(int sizeHint)
    {
        int needed = sizeHint <= 0 ? 256 : sizeHint;
        if (_count + needed <= _buffer.Length)
        {
            return _buffer;
        }

        int target = _buffer.Length;
        while (target < _count + needed)
        {
            target *= 2;
        }

        byte[] bigger = ArrayPool<byte>.Shared.Rent(target);
        _buffer.AsSpan(0, _count).CopyTo(bigger);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = bigger;
        return _buffer;
    }
}

/// <summary>
///     Segment-growing <see cref="IBufferWriter{T}" /> over pooled arrays. Each
///     chunk is rented from <see cref="ArrayPool{T}.Shared" /> and filled once;
///     <see cref="Materialize" /> copies every chunk directly into the exact
///     result array, so a large payload is copied once instead of on every
///     ArrayBufferWriter growth.
/// </summary>
internal sealed class PooledSequenceBufferWriter : IBufferWriter<byte>, IDisposable
{
    private const int DefaultChunkBytes = 4096;

    private readonly List<Segment> _segments = [];
    private byte[]? _current;
    private int _currentWritten;
    private int _total;
    private int _nextChunkBytes = DefaultChunkBytes;
    private bool _disposed;

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _current.AsMemory(_currentWritten);
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    public void Advance(int count)
    {
        if (_current is null || count < 0 || _currentWritten + count > _current.Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        _currentWritten += count;
        _total += count;
    }

    /// <summary>Allocate the exact result and copy each filled chunk once.</summary>
    public byte[] Materialize()
    {
        var result = new byte[_total];
        int offset = 0;
        foreach (Segment segment in _segments)
        {
            segment.Buffer.AsSpan(0, segment.Length).CopyTo(result.AsSpan(offset));
            offset += segment.Length;
        }

        if (_current is not null && _currentWritten > 0)
        {
            _current.AsSpan(0, _currentWritten).CopyTo(result.AsSpan(offset));
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (Segment segment in _segments)
            ArrayPool<byte>.Shared.Return(segment.Buffer);
        _segments.Clear();

        if (_current is not null)
        {
            ArrayPool<byte>.Shared.Return(_current);
            _current = null;
        }

        _currentWritten = 0;
        _total = 0;
    }

    private void Ensure(int sizeHint)
    {
        int needed = sizeHint <= 0 ? 256 : sizeHint;
        if (_current is not null && _current.Length - _currentWritten >= needed)
            return;

        if (_current is not null)
        {
            if (_currentWritten > 0)
            {
                _segments.Add(new Segment(_current, _currentWritten));
            }
            else
            {
                ArrayPool<byte>.Shared.Return(_current);
            }

            _current = null;
            _currentWritten = 0;
        }

        int capacity = Math.Max(DefaultChunkBytes, _nextChunkBytes);
        while (capacity < needed)
            capacity *= 2;
        _current = ArrayPool<byte>.Shared.Rent(capacity);
        if (capacity <= int.MaxValue / 2)
        {
            _nextChunkBytes = capacity * 2;
        }
    }

    private readonly record struct Segment(byte[] Buffer, int Length);
}
