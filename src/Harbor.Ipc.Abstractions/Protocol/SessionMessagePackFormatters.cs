using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     MessagePack formatter for <see cref="Session" /> (A1, sprint 5).
///     Domain models are annotated for MemoryPack (the storage path); the IPC
///     wire is MessagePack, so the protocol layer owns this encoding instead
///     of polluting domain records with wire attributes.
/// </summary>
/// <remarks>
///     Field order is a stable contract: both IPC peers ship from the same
///     build, but keep append-only discipline anyway so older payloads stay
///     decodable (<c>kind</c> rides last; 14-field payloads read as
///     <see cref="SessionKind.User" />). <see cref="SessionMetadata" /> has its own formatter;
///     enums are encoded as their underlying int without the dynamic enum
///     resolver, which is not available under NativeAOT.
/// </remarks>
public sealed partial class SessionMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, Session?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, Session? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        SessionMessageBodies.WriteSession(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref Session? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = SessionMessageBodies.ReadSession(ref buffer, ref state);
    }
}

/// <summary>MessagePack encoding for <see cref="SessionMetadata" /> — see <see cref="SessionMessagePackFormatter{TWriteBuffer, TReadBuffer}" />.</summary>
public sealed partial class SessionMetadataMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, SessionMetadata?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, SessionMetadata? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        SessionMessageBodies.WriteSessionMetadata(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref SessionMetadata? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = SessionMessageBodies.ReadSessionMetadata(ref buffer, ref state);
    }
}

/// <summary>Wire encoding for the <c>ProviderId</c> value object (string wrapper).</summary>
public sealed partial class ProviderIdMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, ProviderId?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, ProviderId? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        SessionMessageBodies.WriteProviderId(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref ProviderId? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = SessionMessageBodies.ReadProviderId(ref buffer);
    }
}

/// <summary>Wire encoding for <see cref="ToolDescriptor" /> — schema travels as raw JSON text.</summary>
public sealed partial class ToolDescriptorMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, ToolDescriptor?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, ToolDescriptor? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        SessionMessageBodies.WriteToolDescriptor(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref ToolDescriptor? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = SessionMessageBodies.ReadToolDescriptor(ref buffer, ref state);
    }
}

internal static class SessionMessageBodies
{
    public static void WriteSession<TWriteBuffer>(ref TWriteBuffer writer, Session value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(15);
        DomainWire.WriteString(ref writer, value.Id);
        DomainWire.WriteString(ref writer, value.ProjectId);
        DomainWire.WriteString(ref writer, value.Directory);
        DomainWire.WriteString(ref writer, value.Title);
        DomainWire.WriteString(ref writer, value.Agent);
        DomainWire.WriteString(ref writer, value.Model);
        DomainWire.WriteString(ref writer, value.ProviderId);

        DomainWire.WriteDateTimeOffset(ref writer, value.CreatedAt);
        DomainWire.WriteDateTimeOffset(ref writer, value.UpdatedAt);

        WriteSessionMetadata(ref writer, value.Metadata);

        DomainWire.WriteString(ref writer, value.ParentSessionId);
        writer.WriteInt32((int)value.Status);
        DomainWire.WriteString(ref writer, value.GitBranch);
        writer.WriteBoolean(value.GitIsDirty);
        writer.WriteInt32((int)value.Kind);
    }

    public static Session ReadSession<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 14 && fieldCount != 15)
        {
            throw new MessagePackSerializationException(
                $"Session payload expects 14 or 15 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string projectId = DomainWire.ReadString(ref reader)!;
        string directory = DomainWire.ReadString(ref reader)!;
        string title = DomainWire.ReadString(ref reader)!;
        string agent = DomainWire.ReadString(ref reader)!;
        string model = DomainWire.ReadString(ref reader)!;
        string providerId = DomainWire.ReadString(ref reader)!;

        DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
        DateTimeOffset updatedAt = DomainWire.ReadDateTimeOffset(ref reader);
        SessionMetadata metadata = ReadSessionMetadata(ref reader, ref state)!;

        string? parentSessionId = DomainWire.ReadString(ref reader);
        var status = (SessionStatus)reader.ReadInt32();
        string? gitBranch = DomainWire.ReadString(ref reader);
        bool gitIsDirty = reader.ReadBoolean();
        // Append-only field: pre-kind peers stop at 14 fields.
        var kind = fieldCount == 15 ? (SessionKind)reader.ReadInt32() : SessionKind.User;

        return Session.Rehydrate(
            id: id,
            projectId: projectId,
            directory: directory,
            title: title,
            agent: agent,
            model: model,
            providerId: providerId,
            createdAt: createdAt,
            updatedAt: updatedAt,
            metadata: metadata,
            parentSessionId: parentSessionId,
            status: status,
            gitBranch: gitBranch,
            gitIsDirty: gitIsDirty,
            kind: kind);
    }

    public static void WriteSessionMetadata<TWriteBuffer>(ref TWriteBuffer writer, SessionMetadata value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        // Wire-compatible with v3: the declared array length is 10 even though
        // the historical payload carries these 9 fields.
        writer.WriteArrayHeader(10);
        DomainWire.WriteDecimal(ref writer, value.Cost);
        writer.WriteInt32(value.TokensInput);
        writer.WriteInt32(value.TokensOutput);
        writer.WriteInt32(value.TokensReasoning);
        writer.WriteInt32(value.TokensCacheRead);
        writer.WriteInt32(value.TokensCacheWrite);
        writer.WriteInt32(value.MessageCount);
        writer.WriteBoolean(value.IsCostKnown);
        DomainWire.WriteNullableLong(ref writer, value.TimeCompacting?.Ticks);
    }

    public static SessionMetadata? ReadSessionMetadata<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 10)
        {
            throw new MessagePackSerializationException(
                $"SessionMetadata payload expects 10 fields, found {fieldCount}.");
        }

        decimal cost = DomainWire.ReadDecimal(ref reader);
        int tokensInput = reader.ReadInt32();
        int tokensOutput = reader.ReadInt32();
        int tokensReasoning = reader.ReadInt32();
        int tokensCacheRead = reader.ReadInt32();
        int tokensCacheWrite = reader.ReadInt32();
        int messageCount = reader.ReadInt32();
        bool isCostKnown = reader.ReadBoolean();
        long? ticks = DomainWire.ReadNullableLong(ref reader);
        TimeSpan? timeCompacting = ticks.HasValue ? TimeSpan.FromTicks(ticks.Value) : null;

        return new SessionMetadata(
            cost, tokensInput, tokensOutput, tokensReasoning,
            tokensCacheRead, tokensCacheWrite, messageCount, timeCompacting, isCostKnown);
    }

    public static void WriteProviderId<TWriteBuffer>(ref TWriteBuffer writer, ProviderId value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        DomainWire.WriteString(ref writer, value.Value);
    }

    public static ProviderId? ReadProviderId<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string? raw = DomainWire.ReadString(ref reader);
        return raw is null ? null : ProviderId.Create(raw);
    }

    public static void WriteToolDescriptor<TWriteBuffer>(ref TWriteBuffer writer, ToolDescriptor value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(7);
        DomainWire.WriteString(ref writer, value.Name.Value);
        DomainWire.WriteString(ref writer, value.DisplayName);
        DomainWire.WriteString(ref writer, value.Description);
        writer.WriteString(value.Schema.RootElement.GetRawText());
        writer.WriteInt32((int)value.ExecutionMode);
        DomainWire.WriteString(ref writer, value.PromptSnippet);

        writer.WriteArrayHeader(value.PromptGuidelines.Count);
        foreach (string guideline in value.PromptGuidelines)
        {
            DomainWire.WriteString(ref writer, guideline);
        }
    }

    public static ToolDescriptor ReadToolDescriptor<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 7)
        {
            throw new MessagePackSerializationException(
                $"ToolDescriptor payload expects 7 fields, found {fieldCount}.");
        }

        string name = DomainWire.ReadString(ref reader)!;
        string displayName = DomainWire.ReadString(ref reader)!;
        string description = DomainWire.ReadString(ref reader)!;
        string schemaJson = DomainWire.ReadString(ref reader)!;
        var executionMode = (ExecutionMode)reader.ReadInt32();
        string? promptSnippet = DomainWire.ReadString(ref reader);

        int guidelineCount = reader.ReadArrayHeader(ref state);
        var guidelines = new string[guidelineCount];
        for (int i = 0; i < guidelineCount; i++)
        {
            guidelines[i] = DomainWire.ReadString(ref reader)!;
        }

        return new ToolDescriptor(
            ToolName.Create(name),
            displayName,
            description,
            JsonDocument.Parse(schemaJson),
            executionMode,
            promptSnippet,
            guidelines);
    }
}
