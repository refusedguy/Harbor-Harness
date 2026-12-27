using System.Buffers;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>Explicit AOT-safe encoding for <see cref="SessionPage" />.</summary>
public static class SessionPageCodec
{
    /// <summary>Serialize a session page to typed MessagePack bytes.</summary>
    public static byte[] Serialize(SessionPage page, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(3);
            buffer.WriteArrayHeader(page.Sessions.Count);
            for (int i = 0; i < page.Sessions.Count; i++)
            {
                SessionMessageBodies.WriteSession(ref buffer, page.Sessions[i]);
            }

            buffer.WriteBoolean(page.HasMore);
            DomainWire.WriteString(ref buffer, page.NextCursor);
            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode a session page produced by <see cref="Serialize" />.</summary>
    public static SessionPage? Deserialize(byte[]? bytes, CancellationToken ct = default) =>
        bytes is null || bytes.Length == 0 ? null : Deserialize(new ReadOnlySequence<byte>(bytes), ct);

    /// <summary>Decode a session page directly from a pooled slice.</summary>
    public static SessionPage? Deserialize(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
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
                    $"SessionPage payload expects 3 fields, found {fields}.");
            }

            int count = reader.ReadArrayHeader(ref state);
            var sessions = new List<Session>(count);
            for (int i = 0; i < count; i++)
            {
                Session? session = SessionMessageBodies.ReadSession(ref reader, ref state);
                if (session is not null)
                {
                    sessions.Add(session);
                }
            }

            bool hasMore = reader.ReadBoolean();
            string? nextCursor = DomainWire.ReadString(ref reader);
            return new SessionPage(sessions, hasMore, nextCursor);
        }
        finally
        {
            reader.Dispose();
        }
    }
}

/// <summary>Explicit AOT-safe encoding for <see cref="SessionStatsInfo" />.</summary>
public static class SessionStatsCodec
{
    /// <summary>Serialize session stats.</summary>
    public static byte[] Serialize(SessionStatsInfo stats, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(2);
            DomainWire.WriteString(ref buffer, stats.SessionId);
            SessionMessageBodies.WriteSessionMetadata(ref buffer, stats.Metadata);
            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode session stats.</summary>
    public static SessionStatsInfo? Deserialize(byte[]? bytes, CancellationToken ct = default) =>
        bytes is null || bytes.Length == 0 ? null : Deserialize(new ReadOnlySequence<byte>(bytes), ct);

    /// <summary>Decode session stats from a pooled slice.</summary>
    public static SessionStatsInfo? Deserialize(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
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
            if (fields != 2)
            {
                throw new MessagePackSerializationException(
                    $"SessionStatsInfo payload expects 2 fields, found {fields}.");
            }

            string sessionId = DomainWire.ReadString(ref reader) ?? string.Empty;
            SessionMetadata metadata = SessionMessageBodies.ReadSessionMetadata(ref reader, ref state)
                ?? SessionMetadata.Empty;
            return new SessionStatsInfo(sessionId, metadata);
        }
        finally
        {
            reader.Dispose();
        }
    }
}

/// <summary>Explicit AOT-safe encoding for <see cref="SessionTreeResult" />.</summary>
public static class SessionTreeCodec
{
    /// <summary>Serialize a session tree.</summary>
    public static byte[] Serialize(SessionTreeResult tree, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(2);
            DomainWire.WriteString(ref buffer, tree.RootSessionId);
            buffer.WriteArrayHeader(tree.Entries.Count);
            for (int i = 0; i < tree.Entries.Count; i++)
            {
                SessionTreeEntry entry = tree.Entries[i];
                buffer.WriteArrayHeader(4);
                DomainWire.WriteString(ref buffer, entry.SessionId);
                DomainWire.WriteString(ref buffer, entry.ParentSessionId);
                DomainWire.WriteString(ref buffer, entry.Title);
                buffer.WriteInt32(entry.Depth);
            }

            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode a session tree.</summary>
    public static SessionTreeResult? Deserialize(byte[]? bytes, CancellationToken ct = default) =>
        bytes is null || bytes.Length == 0 ? null : Deserialize(new ReadOnlySequence<byte>(bytes), ct);

    /// <summary>Decode a session tree from a pooled slice.</summary>
    public static SessionTreeResult? Deserialize(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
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
            if (fields != 2)
            {
                throw new MessagePackSerializationException(
                    $"SessionTreeResult payload expects 2 fields, found {fields}.");
            }

            string rootId = DomainWire.ReadString(ref reader) ?? string.Empty;
            int count = reader.ReadArrayHeader(ref state);
            var entries = new List<SessionTreeEntry>(count);
            for (int i = 0; i < count; i++)
            {
                int entryFields = reader.ReadArrayHeader(ref state);
                if (entryFields != 4)
                {
                    throw new MessagePackSerializationException(
                        $"SessionTreeEntry payload expects 4 fields, found {entryFields}.");
                }

                string sessionId = DomainWire.ReadString(ref reader) ?? string.Empty;
                string? parentId = DomainWire.ReadString(ref reader);
                string title = DomainWire.ReadString(ref reader) ?? string.Empty;
                int depth = reader.ReadInt32();
                entries.Add(new SessionTreeEntry(sessionId, parentId, title, depth));
            }

            return new SessionTreeResult(rootId, entries);
        }
        finally
        {
            reader.Dispose();
        }
    }
}

/// <summary>Explicit AOT-safe encoding for <see cref="SessionTranscriptResult" />.</summary>
public static class SessionTranscriptCodec
{
    /// <summary>Serialize a transcript result.</summary>
    public static byte[] Serialize(SessionTranscriptResult transcript, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(4);
            buffer.WriteArrayHeader(transcript.Messages.Count);
            for (int i = 0; i < transcript.Messages.Count; i++)
            {
                DomainMessageBodies.WriteAgentMessage(ref buffer, transcript.Messages[i]);
            }

            buffer.WriteInt32(transcript.UnreadableRecordCount);
            buffer.WriteBoolean(transcript.IsTailTruncated);
            buffer.WriteArrayHeader(transcript.UnclosedToolCallIds.Count);
            for (int i = 0; i < transcript.UnclosedToolCallIds.Count; i++)
            {
                DomainWire.WriteString(ref buffer, transcript.UnclosedToolCallIds[i]);
            }

            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode a transcript result.</summary>
    public static SessionTranscriptResult? Deserialize(byte[]? bytes, CancellationToken ct = default) =>
        bytes is null || bytes.Length == 0 ? null : Deserialize(new ReadOnlySequence<byte>(bytes), ct);

    /// <summary>Decode a transcript result from a pooled slice.</summary>
    public static SessionTranscriptResult? Deserialize(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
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
            if (fields != 4)
            {
                throw new MessagePackSerializationException(
                    $"SessionTranscriptResult payload expects 4 fields, found {fields}.");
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

            int unreadableCount = reader.ReadInt32();
            bool isTailTruncated = reader.ReadBoolean();
            int unclosedCount = reader.ReadArrayHeader(ref state);
            var unclosed = new string[unclosedCount];
            for (int i = 0; i < unclosedCount; i++)
            {
                unclosed[i] = DomainWire.ReadString(ref reader) ?? string.Empty;
            }

            return new SessionTranscriptResult(messages, unreadableCount, isTailTruncated, unclosed);
        }
        finally
        {
            reader.Dispose();
        }
    }
}

/// <summary>Explicit AOT-safe encoding for <see cref="AuthStatusSnapshot" />.</summary>
public static class AuthStatusCodec
{
    /// <summary>Serialize a masked auth status snapshot.</summary>
    public static byte[] Serialize(AuthStatusSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(1);
            buffer.WriteArrayHeader(snapshot.Providers.Count);
            for (int i = 0; i < snapshot.Providers.Count; i++)
            {
                ProviderAuthStatusInfo status = snapshot.Providers[i];
                buffer.WriteArrayHeader(5);
                DomainWire.WriteString(ref buffer, status.ProviderId);
                buffer.WriteBoolean(status.Configured);
                DomainWire.WriteString(ref buffer, status.MaskedKey);
                buffer.WriteInt32(status.KeyLength);
                DomainWire.WriteString(ref buffer, status.Source);
            }

            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode a masked auth status snapshot.</summary>
    public static AuthStatusSnapshot? Deserialize(byte[]? bytes, CancellationToken ct = default) =>
        bytes is null || bytes.Length == 0 ? null : Deserialize(new ReadOnlySequence<byte>(bytes), ct);

    /// <summary>Decode a masked auth status snapshot from a pooled slice.</summary>
    public static AuthStatusSnapshot? Deserialize(ReadOnlySequence<byte> bytes, CancellationToken ct = default)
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
            if (fields != 1)
            {
                throw new MessagePackSerializationException(
                    $"AuthStatusSnapshot payload expects 1 field, found {fields}.");
            }

            int count = reader.ReadArrayHeader(ref state);
            var providers = new List<ProviderAuthStatusInfo>(count);
            for (int i = 0; i < count; i++)
            {
                int statusFields = reader.ReadArrayHeader(ref state);
                if (statusFields != 5)
                {
                    throw new MessagePackSerializationException(
                        $"ProviderAuthStatusInfo payload expects 5 fields, found {statusFields}.");
                }

                string providerId = DomainWire.ReadString(ref reader) ?? string.Empty;
                bool configured = reader.ReadBoolean();
                string? maskedKey = DomainWire.ReadString(ref reader);
                int keyLength = reader.ReadInt32();
                string? source = DomainWire.ReadString(ref reader);
                providers.Add(new ProviderAuthStatusInfo(providerId, configured, maskedKey, keyLength, source));
            }

            return new AuthStatusSnapshot(providers);
        }
        finally
        {
            reader.Dispose();
        }
    }
}
