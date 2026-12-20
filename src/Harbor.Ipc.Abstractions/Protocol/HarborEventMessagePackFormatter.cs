using MessagePack;
using MessagePack.Formatters;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe MessagePack formatter for the <see cref="HarborEventData" />
///     event union. Mirrors the <c>[Union]</c> wire shape (<c>[tag, fields...]</c>)
///     without consulting <see cref="MessagePack.Resolvers.StandardResolver" /> or
///     any dynamic enum formatter.
/// </summary>
public sealed class HarborEventDataMessagePackFormatter : IMessagePackFormatter<HarborEventData?>
{
    public void Serialize(
        ref MessagePackWriter writer,
        HarborEventData? value,
        MessagePackSerializerOptions options)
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
                writer.Write(0);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteBytes(ref writer, e.ModelBytes);
                writer.Write(e.Kind);
                break;
            case HarborEventMessageUpdate e:
                writer.Write(1);
                writer.WriteArrayHeader(3);
                DomainWire.WriteBytes(ref writer, e.PartialBytes);
                DomainWire.WriteString(ref writer, e.Delta);
                DomainWire.WriteBytes(ref writer, e.LlmEventBytes);
                break;
            case HarborEventMessageEnd e:
                writer.Write(2);
                writer.WriteArrayHeader(1);
                DomainWire.WriteBytes(ref writer, e.FinalBytes);
                break;
            case HarborEventToolStart e:
                writer.Write(3);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.ToolCallId);
                DomainWire.WriteString(ref writer, e.ToolName);
                break;
            case HarborEventToolEnd e:
                writer.Write(4);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.ToolCallId);
                DomainWire.WriteBytes(ref writer, e.ResultBytes);
                break;
            case HarborEventTurnStart e:
                writer.Write(5);
                writer.WriteArrayHeader(1);
                writer.Write(e.Turn);
                break;
            case HarborEventTurnEnd e:
                writer.Write(6);
                writer.WriteArrayHeader(5);
                writer.Write(e.Turn);
                DomainWire.WriteBytes(ref writer, e.AssistantBytes);
                DomainWire.WriteBytes(ref writer, e.ToolResultsBytes);
                DomainWire.WriteNullableLong(ref writer, e.DurationTicks);
                DomainWire.WriteString(ref writer, e.SessionId);
                break;
            case HarborEventAgentEnded e:
                writer.Write(7);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, e.SessionId);
                writer.Write(e.Cancelled);
                DomainWire.WriteNullableInt(ref writer, e.Limit);
                break;
            case HarborEventAgentError e:
                writer.Write(8);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Message);
                DomainWire.WriteString(ref writer, e.Exception);
                break;
            case HarborEventCompactionStarted e:
                writer.Write(9);
                writer.WriteArrayHeader(1);
                DomainWire.WriteString(ref writer, e.SessionId);
                break;
            case HarborEventCompactionCompleted e:
                writer.Write(10);
                writer.WriteArrayHeader(5);
                DomainWire.WriteString(ref writer, e.SessionId);
                writer.Write(e.Pruned);
                writer.Write(e.Saved);
                DomainWire.WriteString(ref writer, e.Summary);
                DomainWire.WriteNullableLong(ref writer, e.DurationTicks);
                break;
            case HarborEventSessionStats e:
                writer.Write(11);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteBytes(ref writer, e.MetadataBytes);
                break;
            case HarborEventToolUpdate e:
                writer.Write(12);
                writer.WriteArrayHeader(5);
                DomainWire.WriteString(ref writer, e.ToolCallId);
                DomainWire.WriteString(ref writer, e.PartialResult);
                DomainWire.WriteNullableInt(ref writer, e.RetryAttempt);
                DomainWire.WriteNullableInt(ref writer, e.RetryMaxAttempts);
                DomainWire.WriteNullableDouble(ref writer, e.RetryBackoffSeconds);
                break;
            case HarborEventCompactionFailed e:
                writer.Write(13);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.SessionId);
                DomainWire.WriteString(ref writer, e.Error);
                break;
            default:
                throw new MessagePackSerializationException(
                    $"Unsupported HarborEventData subtype {value.GetType().Name}.");
        }
    }

    public HarborEventData? Deserialize(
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
                _ => throw new MessagePackSerializationException($"Unknown HarborEventData tag {tag}.")
            };
        }
        finally
        {
            reader.Depth--;
        }
    }

    private static HarborEventAgentStarted ReadAgentStarted(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? modelBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        int kind = fields > 2 ? reader.ReadInt32() : 0;
        return new HarborEventAgentStarted(sessionId, modelBytes, kind);
    }

    private static HarborEventMessageUpdate ReadMessageUpdate(ref MessagePackReader reader, int fields)
    {
        byte[]? partialBytes = fields > 0 ? DomainWire.ReadBytes(ref reader) : null;
        string delta = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? llmEventBytes = fields > 2 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventMessageUpdate(partialBytes, delta, llmEventBytes);
    }

    private static HarborEventMessageEnd ReadMessageEnd(ref MessagePackReader reader, int fields)
    {
        byte[]? finalBytes = fields > 0 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventMessageEnd(finalBytes);
    }

    private static HarborEventToolStart ReadToolStart(ref MessagePackReader reader, int fields)
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string toolName = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        return new HarborEventToolStart(toolCallId, toolName);
    }

    private static HarborEventToolEnd ReadToolEnd(ref MessagePackReader reader, int fields)
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? resultBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventToolEnd(toolCallId, resultBytes);
    }

    private static HarborEventTurnStart ReadTurnStart(ref MessagePackReader reader, int fields)
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        return new HarborEventTurnStart(turn);
    }

    private static HarborEventTurnEnd ReadTurnEnd(ref MessagePackReader reader, int fields)
    {
        int turn = fields > 0 ? reader.ReadInt32() : 0;
        byte[]? assistantBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        byte[]? toolResultsBytes = fields > 2 ? DomainWire.ReadBytes(ref reader) : null;
        long? durationTicks = fields > 3 ? DomainWire.ReadNullableLong(ref reader) : null;
        string? sessionId = fields > 4 ? DomainWire.ReadString(ref reader) : null;
        return new HarborEventTurnEnd(turn, assistantBytes, toolResultsBytes, durationTicks, sessionId);
    }

    private static HarborEventAgentEnded ReadAgentEnded(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        bool cancelled = fields > 1 && reader.ReadBoolean();
        int? limit = fields > 2 ? DomainWire.ReadNullableInt(ref reader) : null;
        return new HarborEventAgentEnded(sessionId, cancelled, limit);
    }

    private static HarborEventAgentError ReadAgentError(ref MessagePackReader reader, int fields)
    {
        string message = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string? exception = fields > 1 ? DomainWire.ReadString(ref reader) : null;
        return new HarborEventAgentError(message, exception);
    }

    private static HarborEventCompactionStarted ReadCompactionStarted(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        return new HarborEventCompactionStarted(sessionId);
    }

    private static HarborEventCompactionCompleted ReadCompactionCompleted(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        int pruned = fields > 1 ? reader.ReadInt32() : 0;
        int saved = fields > 2 ? reader.ReadInt32() : 0;
        string? summary = fields > 3 ? DomainWire.ReadString(ref reader) : null;
        long? durationTicks = fields > 4 ? DomainWire.ReadNullableLong(ref reader) : null;
        return new HarborEventCompactionCompleted(sessionId, pruned, saved, summary, durationTicks);
    }

    private static HarborEventSessionStats ReadSessionStats(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        byte[]? metadataBytes = fields > 1 ? DomainWire.ReadBytes(ref reader) : null;
        return new HarborEventSessionStats(sessionId, metadataBytes);
    }

    private static HarborEventToolUpdate ReadToolUpdate(ref MessagePackReader reader, int fields)
    {
        string toolCallId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string partialResult = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        int? retryAttempt = fields > 2 ? DomainWire.ReadNullableInt(ref reader) : null;
        int? retryMaxAttempts = fields > 3 ? DomainWire.ReadNullableInt(ref reader) : null;
        double? retryBackoffSeconds = fields > 4 ? DomainWire.ReadNullableDouble(ref reader) : null;
        return new HarborEventToolUpdate(
            toolCallId, partialResult, retryAttempt, retryMaxAttempts, retryBackoffSeconds);
    }

    private static HarborEventCompactionFailed ReadCompactionFailed(ref MessagePackReader reader, int fields)
    {
        string sessionId = fields > 0 ? DomainWire.ReadString(ref reader)! : string.Empty;
        string error = fields > 1 ? DomainWire.ReadString(ref reader)! : string.Empty;
        return new HarborEventCompactionFailed(sessionId, error);
    }
}
