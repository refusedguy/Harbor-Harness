using System.Buffers;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe MessagePack encoding for a paged history response. The
///     payload is a 3-element array: <c>[messages[], hasEarlier, nextCursor]</c>.
///     Messages use the explicit AOT-safe wire codec so no resolver lookup is
///     needed under NativeAOT.
/// </summary>
public static class SessionMessagePageCodec
{
    /// <summary>Serialize a page to typed MessagePack bytes.</summary>
    public static byte[] Serialize(SessionMessagePage page, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(3);

            buffer.WriteArrayHeader(page.Messages.Count);
            for (int i = 0; i < page.Messages.Count; i++)
            {
                DomainMessageBodies.WriteAgentMessage(ref buffer, page.Messages[i]);
            }

            buffer.WriteBoolean(page.HasEarlier);
            DomainWire.WriteString(ref buffer, page.NextCursor);
            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode a page produced by <see cref="Serialize" />.</summary>
    public static SessionMessagePage? Deserialize(byte[]? bytes, CancellationToken ct = default)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        return Deserialize(new ReadOnlySequence<byte>(bytes), ct);
    }

    /// <summary>
    ///     Decode a page directly from a pooled slice produced by
    ///     <see cref="Serialize" />.
    /// </summary>
    public static SessionMessagePage? Deserialize(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
    {
        if (bytes.Length == 0)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        var reader = new ReadOnlySequenceReadBuffer(bytes);
        try
        {
            var state = new DeserializeState(64, bytes.Length);
            if (reader.TryReadNil())
            {
                return null;
            }

            int fields = reader.ReadArrayHeader(ref state);
            if (fields != 3)
            {
                throw new MessagePackSerializationException(
                    $"SessionMessagePage payload expects 3 fields, found {fields}.");
            }

            int count = reader.ReadArrayHeader(ref state);
            var messages = new List<AgentMessage>(count);
            for (int i = 0; i < count; i++)
            {
                AgentMessage? message = DomainMessageBodies.ReadAgentMessage(ref reader, ref state);
                if (message is not null)
                {
                    messages.Add(message);
                }
            }

            bool hasEarlier = reader.ReadBoolean();
            string? nextCursor = DomainWire.ReadString(ref reader);
            return new SessionMessagePage(messages, hasEarlier, nextCursor);
        }
        finally
        {
            reader.Dispose();
        }
    }
}
