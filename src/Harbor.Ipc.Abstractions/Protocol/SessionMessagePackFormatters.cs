using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using MessagePack;
using MessagePack.Formatters;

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
public sealed class SessionMessagePackFormatter : IMessagePackFormatter<Session?>
{
    private static readonly SessionMetadataMessagePackFormatter MetadataFormatter = new();

    public void Serialize(
        ref MessagePackWriter writer,
        Session? value,
        MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(15);
        writer.Write(value.Id);
        writer.Write(value.ProjectId);
        writer.Write(value.Directory);
        writer.Write(value.Title);
        writer.Write(value.Agent);
        writer.Write(value.Model);
        writer.Write(value.ProviderId);

        DomainWire.WriteDateTimeOffset(ref writer, value.CreatedAt);
        DomainWire.WriteDateTimeOffset(ref writer, value.UpdatedAt);

        MetadataFormatter.Serialize(ref writer, value.Metadata, options);

        DomainWire.WriteString(ref writer, value.ParentSessionId);
        writer.Write((int)value.Status);
        DomainWire.WriteString(ref writer, value.GitBranch);
        writer.Write(value.GitIsDirty);
        writer.Write((int)value.Kind);
    }

    public Session? Deserialize(
        ref MessagePackReader reader,
        MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        options.Security.DepthStep(ref reader);
        try
        {
            int fieldCount = reader.ReadArrayHeader();
            if (fieldCount != 14 && fieldCount != 15)
            {
                throw new MessagePackSerializationException(
                    $"Session payload expects 14 or 15 fields, found {fieldCount}.");
            }

            string id = reader.ReadString()!;
            string projectId = reader.ReadString()!;
            string directory = reader.ReadString()!;
            string title = reader.ReadString()!;
            string agent = reader.ReadString()!;
            string model = reader.ReadString()!;
            string providerId = reader.ReadString()!;

            DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
            DateTimeOffset updatedAt = DomainWire.ReadDateTimeOffset(ref reader);
            SessionMetadata metadata = MetadataFormatter.Deserialize(ref reader, options)!;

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
        finally
        {
            reader.Depth--;
        }
    }
}

/// <summary>MessagePack encoding for <see cref="SessionMetadata" /> — see <see cref="SessionMessagePackFormatter" />.</summary>
public sealed class SessionMetadataMessagePackFormatter : IMessagePackFormatter<SessionMetadata?>
{
    public void Serialize(
        ref MessagePackWriter writer,
        SessionMetadata? value,
        MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(10);
        DomainWire.WriteDecimal(ref writer, value.Cost);
        writer.WriteInt32(value.TokensInput);
        writer.WriteInt32(value.TokensOutput);
        writer.WriteInt32(value.TokensReasoning);
        writer.WriteInt32(value.TokensCacheRead);
        writer.WriteInt32(value.TokensCacheWrite);
        writer.WriteInt32(value.MessageCount);
        writer.Write(value.IsCostKnown);
        DomainWire.WriteNullableLong(ref writer, value.TimeCompacting?.Ticks);
    }

    public SessionMetadata? Deserialize(
        ref MessagePackReader reader,
        MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        options.Security.DepthStep(ref reader);
        try
        {
            int fieldCount = reader.ReadArrayHeader();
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
        finally
        {
            reader.Depth--;
        }
    }
}

/// <summary>Wire encoding for the <c>ProviderId</c> value object (string wrapper).</summary>
public sealed class ProviderIdMessagePackFormatter : IMessagePackFormatter<ProviderId?>
{
    public void Serialize(ref MessagePackWriter writer, ProviderId? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.Write(value.Value);
    }

    public ProviderId? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        string raw = reader.ReadString()!;
        return ProviderId.Create(raw);
    }
}

/// <summary>Wire encoding for <see cref="ToolDescriptor" /> — schema travels as raw JSON text.</summary>
public sealed class ToolDescriptorMessagePackFormatter : IMessagePackFormatter<ToolDescriptor?>
{
    public void Serialize(ref MessagePackWriter writer, ToolDescriptor? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(7);
        writer.Write(value.Name.Value);
        writer.Write(value.DisplayName);
        writer.Write(value.Description);
        writer.Write(value.Schema.RootElement.GetRawText());
        writer.WriteInt32((int)value.ExecutionMode);
        DomainWire.WriteString(ref writer, value.PromptSnippet);

        writer.WriteArrayHeader(value.PromptGuidelines.Count);
        foreach (string guideline in value.PromptGuidelines)
        {
            writer.Write(guideline);
        }
    }

    public ToolDescriptor? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        options.Security.DepthStep(ref reader);
        try
        {
            int fieldCount = reader.ReadArrayHeader();
            if (fieldCount != 7)
            {
                throw new MessagePackSerializationException(
                    $"ToolDescriptor payload expects 7 fields, found {fieldCount}.");
            }

            string name = reader.ReadString()!;
            string displayName = reader.ReadString()!;
            string description = reader.ReadString()!;
            string schemaJson = reader.ReadString()!;
            var executionMode = (ExecutionMode)reader.ReadInt32();
            string? promptSnippet = DomainWire.ReadString(ref reader);

            int guidelineCount = reader.ReadArrayHeader();
            var guidelines = new string[guidelineCount];
            for (int i = 0; i < guidelineCount; i++)
            {
                guidelines[i] = reader.ReadString()!;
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
        finally
        {
            reader.Depth--;
        }
    }
}
