using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe MessagePack formatter for the <see cref="HarborEventData" />
///     event union. Mirrors the <c>[UnionTag]</c> wire shape (<c>[tag, fields...]</c>)
///     without consulting a resolver or any dynamic enum formatter.
/// </summary>
internal static class HarborEventDataCodec
{
    internal static void Serialize<TWriteBuffer>(ref TWriteBuffer writer, HarborEventData? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(2);
        switch (value)
        {
            case HarborEventAgentStarted e:
                writer.WriteInt32(0);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteBytes(ref writer, e.ModelBytes);
                writer.WriteInt32(e.Kind);
                break;
            case HarborEventMessageUpdate e:
                writer.WriteInt32(1);
                writer.WriteArrayHeader(3);
                DomainWire.WriteBytes(ref writer, e.PartialBytes);
                DomainWire.WriteString(ref writer, e.Delta);
                DomainWire.WriteBytes(ref writer, e.LlmEventBytes);
                break;
            case HarborEventMessageEnd e:
                writer.WriteInt32(2);
                writer.WriteArrayHeader(1);
                DomainWire.WriteBytes(ref writer, e.FinalBytes);
                break;
            case HarborEventToolStart e:
                writer.WriteInt32(3);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.ToolCallId);
                DomainWire.WriteString(ref writer, e.ToolName);
                break;
            case HarborEventToolEnd e:
                writer.WriteInt32(4);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.ToolCallId);
                DomainWire.WriteBytes(ref writer, e.ResultBytes);
                break;
            case HarborEventTurnStart e:
                writer.WriteInt32(5);
                writer.WriteArrayHeader(1);
                writer.WriteInt32(e.Turn);
                break;
            case HarborEventTurnEnd e:
                writer.WriteInt32(6);
                writer.WriteArrayHeader(5);
                writer.WriteInt32(e.Turn);
                DomainWire.WriteBytes(ref writer, e.AssistantBytes);
                DomainWire.WriteBytes(ref writer, e.ToolResultsBytes);
                DomainWire.WriteNullableLong(ref writer, e.DurationTicks);
                DomainWire.WriteString(ref writer, e.SessionId);
                break;
            case HarborEventAgentEnded e:
                writer.WriteInt32(7);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, e.SessionId);
                writer.WriteBoolean(e.Cancelled);
                DomainWire.WriteNullableInt(ref writer, e.Limit);
                break;
            case HarborEventAgentError e:
                writer.WriteInt32(8);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Message);
                DomainWire.WriteString(ref writer, e.Exception);
                break;
            case HarborEventCompactionStarted e:
                writer.WriteInt32(9);
                writer.WriteArrayHeader(1);
                DomainWire.WriteString(ref writer, e.SessionId);
                break;
            case HarborEventCompactionCompleted e:
                writer.WriteInt32(10);
                writer.WriteArrayHeader(5);
                DomainWire.WriteString(ref writer, e.SessionId);
                writer.WriteInt32(e.Pruned);
                writer.WriteInt32(e.Saved);
                DomainWire.WriteString(ref writer, e.Summary);
                DomainWire.WriteNullableLong(ref writer, e.DurationTicks);
                break;
            case HarborEventSessionStats e:
                writer.WriteInt32(11);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteBytes(ref writer, e.MetadataBytes);
                break;
            case HarborEventToolUpdate e:
                writer.WriteInt32(12);
                writer.WriteArrayHeader(5);
                DomainWire.WriteString(ref writer, e.ToolCallId);
                DomainWire.WriteString(ref writer, e.PartialResult);
                DomainWire.WriteNullableInt(ref writer, e.RetryAttempt);
                DomainWire.WriteNullableInt(ref writer, e.RetryMaxAttempts);
                DomainWire.WriteNullableDouble(ref writer, e.RetryBackoffSeconds);
                break;
            case HarborEventCompactionFailed e:
                writer.WriteInt32(13);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteString(ref writer, e.Error);
                break;
            case HarborEventInteractionRequested e:
                writer.WriteInt32(14);
                writer.WriteArrayHeader(11);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteString(ref writer, e.RequestId);
                writer.WriteInt32(e.Kind);
                DomainWire.WriteString(ref writer, e.Permission);
                DomainWire.WriteString(ref writer, e.Pattern);
                DomainWire.WriteString(ref writer, e.ArgsJson);
                WriteNullableStringArray(ref writer, e.AlwaysOptions);
                DomainWire.WriteString(ref writer, e.InvocationId);
                writer.WriteInt32(e.Generation);
                DomainWire.WriteBytes(ref writer, e.QuestionsBytes);
                DomainWire.WriteNullableLong(ref writer, e.TimeoutMs);
                break;
            default:
                throw new MessagePackSerializationException(
                    $"Unsupported HarborEventData subtype {value.GetType().Name}.");
        }
    }

    internal static HarborEventData? Deserialize<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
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
            0 => ReadAgentStarted(ref reader, fields),
            1 => ReadMessageUpdate(ref reader, fields),
            2 => ReadMessageEnd(ref reader, fields),
            3 => ReadToolStart(ref reader, fields),
            4 => ReadToolEnd(ref reader, fields),
            5 => ReadTurnStart(ref reader, fields),
            6 => ReadTurnEnd(ref reader, fields),
            7 => ReadAgentEnded(ref reader, fields),
            8 => ReadAgentError(ref reader, fields),
            9 => ReadCompactionStarted(ref reader, fields),
            10 => ReadCompactionCompleted(ref reader, fields),
            11 => ReadSessionStats(ref reader, fields),
            12 => ReadToolUpdate(ref reader, fields),
            13 => ReadCompactionFailed(ref reader, fields),
            14 => ReadInteractionRequested(ref reader, ref state, fields),
            _ => throw new MessagePackSerializationException($"Unknown HarborEventData tag {tag}.")
        };
    }

    private static void WriteNullableStringArray<TWriteBuffer>(
        ref TWriteBuffer writer,
        string[]? values)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (values is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            DomainWire.WriteString(ref writer, values[i]);
        }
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

    private static HarborEventInteractionRequested ReadInteractionRequested<TReadBuffer>(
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

        return new HarborEventInteractionRequested(
            sessionId,
            requestId,
            kind,
            permission,
            pattern,
            argsJson,
            alwaysOptions,
            invocationId,
            generation,
            questionsBytes,
            timeoutMs);
    }

    private static HarborEventAgentStarted ReadAgentStarted<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? modelBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        int kind = fields > 2 ? reader.ReadInt32() : 0;
        return new HarborEventAgentStarted(sessionId, modelBytes, kind);
    }

    private static HarborEventMessageUpdate ReadMessageUpdate<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        byte[]? partialBytes = fields > 0 ? DomainWire.ReadBytes(ref reader) : null;
        string delta = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? llmEventBytes = fields > 2 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventMessageUpdate(partialBytes, delta, llmEventBytes);
    }

    private static HarborEventMessageEnd ReadMessageEnd<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        byte[]? finalBytes = fields > 0 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventMessageEnd(finalBytes);
    }

    private static HarborEventToolStart ReadToolStart<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string toolName = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        return new HarborEventToolStart(toolCallId, toolName);
    }

    private static HarborEventToolEnd ReadToolEnd<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? resultBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventToolEnd(toolCallId, resultBytes);
    }

    private static HarborEventTurnStart ReadTurnStart<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        return new HarborEventTurnStart(turn);
    }

    private static HarborEventTurnEnd ReadTurnEnd<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        byte[]? assistantBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        byte[]? toolResultsBytes = fields > 2 ? DomainWire.ReadBytes(ref reader) : null;
        long? durationTicks = fields > 3 ? DomainWire.ReadNullableLong(ref reader) : null;
        string? sessionId = fields > 4 ? DomainWire.ReadString(ref reader) : null;
        return new HarborEventTurnEnd(turn, assistantBytes, toolResultsBytes, durationTicks, sessionId);
    }

    private static HarborEventAgentEnded ReadAgentEnded<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        bool cancelled = fields > 1 && reader.ReadBoolean();
        int? limit = fields > 2 ? DomainWire.ReadNullableInt(ref reader) : null;
        return new HarborEventAgentEnded(sessionId, cancelled, limit);
    }

    private static HarborEventAgentError ReadAgentError<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string message = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string? exception = fields > 1 ? DomainWire.ReadString(ref reader) : null;
        return new HarborEventAgentError(message, exception);
    }

    private static HarborEventCompactionStarted ReadCompactionStarted<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        return new HarborEventCompactionStarted(sessionId);
    }

    private static HarborEventCompactionCompleted ReadCompactionCompleted<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        int pruned = fields > 1 ? reader.ReadInt32() : 0;
        int saved = fields > 2 ? reader.ReadInt32() : 0;
        string? summary = fields > 3 ? DomainWire.ReadString(ref reader) : null;
        long? durationTicks = fields > 4 ? DomainWire.ReadNullableLong(ref reader) : null;
        return new HarborEventCompactionCompleted(sessionId, pruned, saved, summary, durationTicks);
    }

    private static HarborEventSessionStats ReadSessionStats<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? metadataBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventSessionStats(sessionId, metadataBytes);
    }

    private static HarborEventToolUpdate ReadToolUpdate<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string partialResult = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        int? retryAttempt = fields > 2 ? DomainWire.ReadNullableInt(ref reader) : null;
        int? retryMaxAttempts = fields > 3 ? DomainWire.ReadNullableInt(ref reader) : null;
        double? retryBackoffSeconds = fields > 4 ? DomainWire.ReadNullableDouble(ref reader) : null;
        return new HarborEventToolUpdate(
            toolCallId, partialResult, retryAttempt, retryMaxAttempts, retryBackoffSeconds);
    }

    private static HarborEventCompactionFailed ReadCompactionFailed<TReadBuffer>(
        ref TReadBuffer reader,
        int fields)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string error = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        return new HarborEventCompactionFailed(sessionId, error);
    }
}
