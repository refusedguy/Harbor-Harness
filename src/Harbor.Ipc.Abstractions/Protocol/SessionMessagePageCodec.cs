using System.Buffers;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using MessagePack;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe MessagePack encoding for a paged history response. The
///     payload is a 3-element array: <c>[messages[], hasEarlier, nextCursor]</c>.
///     Messages use <see cref="AgentMessageMessagePackFormatter" /> directly so
///     no resolver lookup is needed under NativeAOT.
/// </summary>
public static class SessionMessagePageCodec
{
    private static readonly AgentMessageMessagePackFormatter MessageFormatter = new();
    private static readonly MessagePackSerializerOptions FormatterOptions = MessagePackSerializerOptions.Standard;

    /// <summary>Serialize a page to typed MessagePack bytes.</summary>
    public static byte[] Serialize(SessionMessagePage page, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        using var buffer = new PooledSequenceBufferWriter();
        var writer = new MessagePackWriter(buffer) { CancellationToken = ct };
        writer.WriteArrayHeader(3);

        writer.WriteArrayHeader(page.Messages.Count);
        for (int i = 0; i < page.Messages.Count; i++)
        {
            MessageFormatter.Serialize(ref writer, page.Messages[i], FormatterOptions);
        }

        writer.Write(page.HasEarlier);
        DomainWire.WriteString(ref writer, page.NextCursor);
        writer.Flush();
        return buffer.Materialize();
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

        var reader = new MessagePackReader(bytes) { CancellationToken = ct };
        if (reader.TryReadNil())
        {
            return null;
        }

        int fields = reader.ReadArrayHeader();
        if (fields != 3)
        {
            throw new MessagePackSerializationException(
                $"SessionMessagePage payload expects 3 fields, found {fields}.");
        }

        int count = reader.ReadArrayHeader();
        var messages = new List<AgentMessage>(count);
        for (int i = 0; i < count; i++)
        {
            AgentMessage? message = MessageFormatter.Deserialize(ref reader, FormatterOptions);
            if (message is not null)
            {
                messages.Add(message);
            }
        }

        bool hasEarlier = reader.ReadBoolean();
        string? nextCursor = DomainWire.ReadString(ref reader);
        return new SessionMessagePage(messages, hasEarlier, nextCursor);
    }
}
