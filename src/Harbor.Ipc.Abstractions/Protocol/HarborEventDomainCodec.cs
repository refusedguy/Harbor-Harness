using System.Buffers;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using MessagePack;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Decodes the explicit AOT-safe <see cref="HarborEventData" /> wire shape
///     directly into domain <see cref="HarborEvent" /> values, passing nested
///     domain payloads as slices of the original MessagePack sequence.
/// </summary>
internal static class HarborEventDomainCodec
{
    internal static HarborEvent? Deserialize(
        ref MessagePackReader reader,
        CancellationToken ct = default)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int depth = reader.Depth + 1;
        if (depth > 64)
        {
            throw new MessagePackSerializationException("HarborEventData payload exceeds maximum nesting depth.");
        }

        reader.Depth = depth;
        try
        {
            int outer = reader.ReadArrayHeader();
            if (outer != 2)
            {
                throw new MessagePackSerializationException(
                    $"HarborEventData payload expects 2 fields, found {outer}.");
            }

            int tag = reader.ReadInt32();
            int fields = reader.ReadArrayHeader();
            return tag switch
            {
                0 => ReadAgentStarted(ref reader, fields, ct),
                1 => ReadMessageUpdate(ref reader, fields, ct),
                2 => ReadMessageEnd(ref reader, fields, ct),
                3 => ReadToolStart(ref reader, fields),
                4 => ReadToolEnd(ref reader, fields, ct),
                5 => ReadTurnStart(ref reader, fields),
                6 => ReadTurnEnd(ref reader, fields, ct),
                7 => ReadAgentEnded(ref reader, fields),
                8 => ReadAgentError(ref reader, fields),
                9 => ReadCompactionStarted(ref reader, fields),
                10 => ReadCompactionCompleted(ref reader, fields),
                11 => ReadSessionStats(ref reader, fields, ct),
                12 => ReadToolUpdate(ref reader, fields),
                13 => ReadCompactionFailed(ref reader, fields),
                _ => throw new MessagePackSerializationException($"Unknown HarborEventData tag {tag}."),
            };
        }
        finally
        {
            reader.Depth--;
        }
    }

    private static HarborEvent ReadAgentStarted(ref MessagePackReader reader, int fields, CancellationToken ct)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        ModelInfo? model = fields > 1 ? ReadDomain<ModelInfo>(ref reader, ct) : null;
        int kind = fields > 2 ? reader.ReadInt32() : 0;
        for (int i = 3; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.AgentStarted(sessionId, model, (SessionKind)kind);
    }

    private static HarborEvent ReadMessageUpdate(ref MessagePackReader reader, int fields, CancellationToken ct)
    {
        AssistantMessage? partial = fields > 0 ? ReadDomain<AssistantMessage>(ref reader, ct) : null;
        string delta = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        LlmEvent? llmEvent = fields > 2 ? ReadDomain<LlmEvent>(ref reader, ct) : null;
        for (int i = 3; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.MessageUpdate(partial!, delta, llmEvent);
    }

    private static HarborEvent ReadMessageEnd(ref MessagePackReader reader, int fields, CancellationToken ct)
    {
        AssistantMessage? final = fields > 0 ? ReadDomain<AssistantMessage>(ref reader, ct) : null;
        for (int i = 1; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.MessageEnd(final!);
    }

    private static HarborEvent ReadToolStart(ref MessagePackReader reader, int fields)
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string toolName = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.ToolStart(toolCallId, toolName);
    }

    private static HarborEvent ReadToolEnd(ref MessagePackReader reader, int fields, CancellationToken ct)
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        ToolResult? result = fields > 1 ? ReadDomain<ToolResult>(ref reader, ct) : null;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.ToolEnd(toolCallId, result!);
    }

    private static HarborEvent ReadTurnStart(ref MessagePackReader reader, int fields)
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        for (int i = 1; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.TurnStart(turn);
    }

    private static HarborEvent ReadTurnEnd(ref MessagePackReader reader, int fields, CancellationToken ct)
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        AssistantMessage? assistant = fields > 1 ? ReadDomain<AssistantMessage>(ref reader, ct) : null;
        IReadOnlyList<ToolResultMessage>? toolResults = fields > 2
            ? ReadDomain<IReadOnlyList<ToolResultMessage>>(ref reader, ct)
            : null;
        long? durationTicks = fields > 3 ? DomainWire.ReadNullableLong(ref reader) : null;
        string? sessionId = fields > 4 ? DomainWire.ReadString(ref reader) : null;
        for (int i = 5; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.TurnEnd(
            turn,
            assistant,
            toolResults,
            durationTicks.HasValue ? TimeSpan.FromTicks(durationTicks.Value) : null,
            sessionId);
    }

    private static HarborEvent ReadAgentEnded(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        bool cancelled = fields > 1 && reader.ReadBoolean();
        int? limit = fields > 2 ? DomainWire.ReadNullableInt(ref reader) : null;
        for (int i = 3; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.AgentEnded(
            sessionId,
            cancelled,
            limit.HasValue ? (RunLimitKind)limit.Value : null);
    }

    private static HarborEvent ReadAgentError(ref MessagePackReader reader, int fields)
    {
        string message = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string? exception = fields > 1 ? DomainWire.ReadString(ref reader) : null;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.AgentError(message, exception);
    }

    private static HarborEvent ReadCompactionStarted(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        for (int i = 1; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.CompactionStarted(sessionId);
    }

    private static HarborEvent ReadCompactionCompleted(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        int pruned = fields > 1 ? reader.ReadInt32() : 0;
        int saved = fields > 2 ? reader.ReadInt32() : 0;
        string? summary = fields > 3 ? DomainWire.ReadString(ref reader) : null;
        long? durationTicks = fields > 4 ? DomainWire.ReadNullableLong(ref reader) : null;
        for (int i = 5; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.CompactionCompleted(
            sessionId,
            pruned,
            saved,
            summary,
            durationTicks.HasValue ? TimeSpan.FromTicks(durationTicks.Value) : null);
    }

    private static HarborEvent ReadSessionStats(ref MessagePackReader reader, int fields, CancellationToken ct)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        SessionMetadata? metadata = fields > 1 ? ReadDomain<SessionMetadata>(ref reader, ct) : null;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.SessionStats(sessionId, metadata ?? SessionMetadata.Empty);
    }

    private static HarborEvent ReadToolUpdate(ref MessagePackReader reader, int fields)
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string partialResult = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        int? retryAttempt = fields > 2 ? DomainWire.ReadNullableInt(ref reader) : null;
        int? retryMaxAttempts = fields > 3 ? DomainWire.ReadNullableInt(ref reader) : null;
        double? retryBackoffSeconds = fields > 4 ? DomainWire.ReadNullableDouble(ref reader) : null;
        for (int i = 5; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.ToolUpdate(
            toolCallId,
            partialResult,
            retryAttempt,
            retryMaxAttempts,
            retryBackoffSeconds);
    }

    private static HarborEvent ReadCompactionFailed(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string error = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.CompactionFailed(sessionId, error);
    }

    private static T? ReadDomain<T>(ref MessagePackReader reader, CancellationToken ct)
        where T : class
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        ReadOnlySequence<byte>? slice = reader.ReadBytes();
        if (!slice.HasValue || slice.Value.Length == 0)
        {
            return null;
        }

        return WireCodec.DeserializeDomain<T>(slice.Value, ct);
    }
}
