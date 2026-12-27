using System.Buffers;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Decodes the explicit AOT-safe <see cref="HarborEventData" /> wire shape
///     directly into domain <see cref="HarborEvent" /> values, passing nested
///     domain payloads as slices of the original MessagePack sequence.
/// </summary>
internal static class HarborEventDomainCodec
{
    internal static HarborEvent? Deserialize<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        CancellationToken ct = default)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int outer = reader.ReadArrayHeader(ref state);
        if (outer != 2)
        {
            throw new MessagePackSerializationException(
                $"HarborEventData payload expects 2 fields, found {outer}.");
        }

        int tag = reader.ReadInt32();
        int fields = reader.ReadArrayHeader(ref state);
        return tag switch
        {
            0 => ReadAgentStarted(ref reader, ref state, source, fields, ct),
            1 => ReadMessageUpdate(ref reader, ref state, source, fields, ct),
            2 => ReadMessageEnd(ref reader, ref state, source, fields, ct),
            3 => ReadToolStart(ref reader, fields),
            4 => ReadToolEnd(ref reader, ref state, source, fields, ct),
            5 => ReadTurnStart(ref reader, fields),
            6 => ReadTurnEnd(ref reader, ref state, source, fields, ct),
            7 => ReadAgentEnded(ref reader, fields),
            8 => ReadAgentError(ref reader, fields),
            9 => ReadCompactionStarted(ref reader, fields),
            10 => ReadCompactionCompleted(ref reader, fields),
            11 => ReadSessionStats(ref reader, ref state, source, fields, ct),
            12 => ReadToolUpdate(ref reader, fields),
            13 => ReadCompactionFailed(ref reader, fields),
            14 => ReadInteractionRequested(ref reader, ref state, fields),
            _ => throw new MessagePackSerializationException($"Unknown HarborEventData tag {tag}."),
        };
    }

    private static HarborEvent ReadInteractionRequested<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string requestId = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        int kind = fields > 2 ? reader.ReadInt32() : 0;
        string? permission = fields > 3 ? DomainWire.ReadString(ref reader) : null;
        string? pattern = fields > 4 ? DomainWire.ReadString(ref reader) : null;
        string? argsJson = fields > 5 ? DomainWire.ReadString(ref reader) : null;
        string[]? alwaysOptions = fields > 6 ? ReadNullableStringArray(ref reader, ref state) : null;
        string? invocationId = fields > 7 ? DomainWire.ReadString(ref reader) : null;
        int generation = fields > 8 ? reader.ReadInt32() : 1;
        byte[]? questionsBytes = fields > 9 ? DomainWire.ReadBytes(ref reader) : null;
        long? timeoutMs = fields > 10 ? DomainWire.ReadNullableLong(ref reader) : null;
        for (int i = 11; i < fields; i++)
        {
            reader.Skip();
        }

        var request = new InteractionRequest(
            sessionId,
            requestId,
            (InteractionRequestKind)kind,
            permission,
            pattern,
            argsJson,
            alwaysOptions,
            invocationId,
            generation,
            questionsBytes is null ? null : InteractionQuestionCodec.Deserialize(questionsBytes),
            timeoutMs);
        return new HarborEvent.InteractionRequested(request);
    }

    private static string[]? ReadNullableStringArray<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int count = reader.ReadArrayHeader(ref state);
        var values = new string[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = DomainWire.ReadString(ref reader) ?? string.Empty;
        }

        return values;
    }

    private static HarborEvent ReadAgentStarted<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        int fields,
        CancellationToken ct)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        ModelInfo? model = fields > 1 ? ReadDomain<ModelInfo, TReadBuffer>(ref reader, ref state, source, ct) : null;
        int kind = fields > 2 ? reader.ReadInt32() : 0;
        for (int i = 3; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.AgentStarted(sessionId, model, (SessionKind)kind);
    }

    private static HarborEvent ReadMessageUpdate<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        int fields,
        CancellationToken ct)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        AssistantMessage? partial = fields > 0 ? ReadDomain<AssistantMessage, TReadBuffer>(ref reader, ref state, source, ct) : null;
        string delta = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        LlmEvent? llmEvent = fields > 2 ? ReadDomain<LlmEvent, TReadBuffer>(ref reader, ref state, source, ct) : null;
        for (int i = 3; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.MessageUpdate(partial!, delta, llmEvent);
    }

    private static HarborEvent ReadMessageEnd<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        int fields,
        CancellationToken ct)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        AssistantMessage? final = fields > 0 ? ReadDomain<AssistantMessage, TReadBuffer>(ref reader, ref state, source, ct) : null;
        for (int i = 1; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.MessageEnd(final!);
    }

    private static HarborEvent ReadToolStart<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string toolName = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.ToolStart(toolCallId, toolName);
    }

    private static HarborEvent ReadToolEnd<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        int fields,
        CancellationToken ct)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        ToolResult? result = fields > 1 ? ReadDomain<ToolResult, TReadBuffer>(ref reader, ref state, source, ct) : null;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.ToolEnd(toolCallId, result!);
    }

    private static HarborEvent ReadTurnStart<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        for (int i = 1; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.TurnStart(turn);
    }

    private static HarborEvent ReadTurnEnd<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        int fields,
        CancellationToken ct)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        AssistantMessage? assistant = fields > 1 ? ReadDomain<AssistantMessage, TReadBuffer>(ref reader, ref state, source, ct) : null;
        IReadOnlyList<ToolResultMessage>? toolResults = fields > 2
            ? ReadDomain<IReadOnlyList<ToolResultMessage>, TReadBuffer>(ref reader, ref state, source, ct)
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

    private static HarborEvent ReadAgentEnded<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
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

    private static HarborEvent ReadAgentError<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string message = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string? exception = fields > 1 ? DomainWire.ReadString(ref reader) : null;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.AgentError(message, exception);
    }

    private static HarborEvent ReadCompactionStarted<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        for (int i = 1; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.CompactionStarted(sessionId);
    }

    private static HarborEvent ReadCompactionCompleted<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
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

    private static HarborEvent ReadSessionStats<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        int fields,
        CancellationToken ct)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        SessionMetadata? metadata = fields > 1 ? ReadDomain<SessionMetadata, TReadBuffer>(ref reader, ref state, source, ct) : null;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.SessionStats(sessionId, metadata ?? SessionMetadata.Empty);
    }

    private static HarborEvent ReadToolUpdate<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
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

    private static HarborEvent ReadCompactionFailed<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        string error = fields > 1 ? DomainWire.ReadString(ref reader) ?? string.Empty : string.Empty;
        for (int i = 2; i < fields; i++)
        {
            reader.Skip();
        }

        return new HarborEvent.CompactionFailed(sessionId, error);
    }

    private static T? ReadDomain<T, TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state,
        ReadOnlySequence<byte> source,
        CancellationToken ct)
        where T : class
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int length = reader.ReadBinHeader();
        if (length == 0)
        {
            return null;
        }

        long offset = reader.BytesConsumed;
        ReadOnlySequence<byte> slice = source.Slice(offset, length);
        reader.Advance(length);
        return WireCodec.DeserializeDomain<T>(slice, ct);
    }
}
