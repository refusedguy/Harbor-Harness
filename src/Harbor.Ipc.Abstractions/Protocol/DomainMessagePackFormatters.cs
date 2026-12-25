using System.Globalization;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;
using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe primitive encoding for domain payloads. Deliberately
///     never calls a formatter resolver: the dynamic enum and object resolvers
///     in the default chain fail under NativeAOT.
/// </summary>
internal static class DomainWire
{
    public static void WriteString<TWriteBuffer>(ref TWriteBuffer writer, string? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteString(value);
    }

    public static string? ReadString<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return reader.TryReadNil() ? null : reader.ReadString();
    }

    public static void WriteDateTimeOffset<TWriteBuffer>(ref TWriteBuffer writer, DateTimeOffset value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteString(value.ToString("O", CultureInfo.InvariantCulture));
    }

    public static DateTimeOffset ReadDateTimeOffset<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return DateTimeOffset.Parse(
            ReadString(ref reader)!,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
    }

    public static void WriteDecimal<TWriteBuffer>(ref TWriteBuffer writer, decimal value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteString(value.ToString(CultureInfo.InvariantCulture));
    }

    public static decimal ReadDecimal<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return decimal.Parse(ReadString(ref reader)!, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    public static void WriteNullableDecimal<TWriteBuffer>(ref TWriteBuffer writer, decimal? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value.HasValue)
        {
            WriteDecimal(ref writer, value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static decimal? ReadNullableDecimal<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return reader.TryReadNil() ? null : ReadDecimal(ref reader);
    }

    public static void WriteNullableInt<TWriteBuffer>(ref TWriteBuffer writer, int? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value.HasValue)
        {
            writer.WriteInt32(value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static int? ReadNullableInt<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return reader.TryReadNil() ? null : reader.ReadInt32();
    }

    public static void WriteNullableLong<TWriteBuffer>(ref TWriteBuffer writer, long? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value.HasValue)
        {
            writer.WriteInt64(value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static long? ReadNullableLong<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return reader.TryReadNil() ? null : reader.ReadInt64();
    }

    public static void WriteNullableDouble<TWriteBuffer>(ref TWriteBuffer writer, double? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value.HasValue)
        {
            writer.WriteDouble(value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static double? ReadNullableDouble<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        return reader.TryReadNil() ? null : reader.ReadDouble();
    }

    public static void WriteBytes<TWriteBuffer>(ref TWriteBuffer writer, byte[]? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteBinary(value);
    }

    public static byte[]? ReadBytes<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        return reader.ReadBinary();
    }

    public static void WriteJsonElement<TWriteBuffer>(ref TWriteBuffer writer, JsonElement value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteString(value.GetRawText());
    }

    public static JsonElement ReadJsonElement<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return default;
        }

        string json = ReadString(ref reader)!;
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>AOT-safe wire formatter for the polymorphic <see cref="AgentMessage" /> hierarchy.</summary>
public sealed partial class AgentMessageMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, AgentMessage?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, AgentMessage? value)
    {
        DomainMessageBodies.WriteAgentMessage(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref AgentMessage? value)
    {
        value = DomainMessageBodies.ReadAgentMessage(ref buffer, ref state);
    }
}

/// <summary>AOT-safe wire formatter for concrete <see cref="AssistantMessage" /> events.</summary>
public sealed partial class AssistantMessageMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, AssistantMessage?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, AssistantMessage? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteAssistant(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref AssistantMessage? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = DomainMessageBodies.ReadAssistant(ref buffer, ref state);
    }
}

/// <summary>AOT-safe wire formatter for <see cref="ToolResult" /> events.</summary>
public sealed partial class ToolResultMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, ToolResult?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, ToolResult? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteToolResult(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref ToolResult? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = DomainMessageBodies.ReadToolResult(ref buffer, ref state);
    }
}

/// <summary>AOT-safe wire formatter for concrete <see cref="ToolResultMessage" /> events.</summary>
public sealed partial class ToolResultMessageMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, ToolResultMessage?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, ToolResultMessage? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteToolResultMessage(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref ToolResultMessage? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = DomainMessageBodies.ReadToolResultMessage(ref buffer, ref state);
    }
}

/// <summary>
///     AOT-safe wire formatter for the polymorphic <see cref="LlmEvent" /> hierarchy.
///     Every subtype carries an explicit tag and explicit field list; no enum
///     or object resolver is consulted.
/// </summary>
public sealed partial class LlmEventMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, LlmEvent?>
{
    private const int TextStartTag = 0;
    private const int TextDeltaTag = 1;
    private const int TextEndTag = 2;
    private const int ThinkingStartTag = 3;
    private const int ThinkingDeltaTag = 4;
    private const int ThinkingEndTag = 5;
    private const int ToolCallStartTag = 6;
    private const int ToolCallDeltaTag = 7;
    private const int ToolCallEndTag = 8;
    private const int StepStartTag = 9;
    private const int StepFinishTag = 10;
    private const int FinishTag = 11;
    private const int ErrorTag = 12;

    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, LlmEvent? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        buffer.WriteArrayHeader(2);
        switch (value)
        {
            case TextStartEvent e:
                buffer.WriteInt32(TextStartTag);
                buffer.WriteArrayHeader(1);
                DomainWire.WriteString(ref buffer, e.Id);
                return;
            case TextDeltaEvent e:
                buffer.WriteInt32(TextDeltaTag);
                buffer.WriteArrayHeader(2);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.Delta);
                return;
            case TextEndEvent e:
                buffer.WriteInt32(TextEndTag);
                buffer.WriteArrayHeader(2);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.FinalText);
                return;
            case ThinkingStartEvent e:
                buffer.WriteInt32(ThinkingStartTag);
                buffer.WriteArrayHeader(1);
                DomainWire.WriteString(ref buffer, e.Id);
                return;
            case ThinkingDeltaEvent e:
                buffer.WriteInt32(ThinkingDeltaTag);
                buffer.WriteArrayHeader(2);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.Delta);
                return;
            case ThinkingEndEvent e:
                buffer.WriteInt32(ThinkingEndTag);
                buffer.WriteArrayHeader(2);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.FinalText);
                return;
            case ToolCallStartEvent e:
                buffer.WriteInt32(ToolCallStartTag);
                buffer.WriteArrayHeader(2);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.ToolName);
                return;
            case ToolCallDeltaEvent e:
                buffer.WriteInt32(ToolCallDeltaTag);
                buffer.WriteArrayHeader(2);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.ArgsDelta);
                return;
            case ToolCallEndEvent e:
                buffer.WriteInt32(ToolCallEndTag);
                buffer.WriteArrayHeader(3);
                DomainWire.WriteString(ref buffer, e.Id);
                DomainWire.WriteString(ref buffer, e.ToolName);
                DomainWire.WriteJsonElement(ref buffer, e.Args);
                return;
            case StepStartEvent e:
                buffer.WriteInt32(StepStartTag);
                buffer.WriteArrayHeader(1);
                buffer.WriteInt32(e.Index);
                return;
            case StepFinishEvent e:
                buffer.WriteInt32(StepFinishTag);
                buffer.WriteArrayHeader(4);
                buffer.WriteInt32(e.Index);
                DomainWire.WriteString(ref buffer, e.FinishReason);
                if (e.Usage is null)
                {
                    buffer.WriteNil();
                }
                else
                {
                    DomainMessageBodies.WriteUsage(ref buffer, e.Usage);
                }

                DomainWire.WriteString(ref buffer, e.ProviderModelId);
                return;
            case FinishEvent:
                buffer.WriteInt32(FinishTag);
                buffer.WriteArrayHeader(0);
                return;
            case ErrorEvent e:
                buffer.WriteInt32(ErrorTag);
                buffer.WriteArrayHeader(5);
                DomainWire.WriteString(ref buffer, e.Message);
                DomainWire.WriteString(ref buffer, e.Exception);
                buffer.WriteInt32((int)e.Kind);
                DomainWire.WriteNullableInt(ref buffer, e.StatusCode);
                DomainWire.WriteNullableLong(ref buffer, e.RetryAfter?.Ticks);
                return;
        }

        throw new MessagePackSerializationException(
            $"Unsupported LlmEvent subtype {value.GetType().Name}.");
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref LlmEvent? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        int outer = buffer.ReadArrayHeader(ref state);
        if (outer != 2)
        {
            throw new MessagePackSerializationException(
                $"LlmEvent payload expects 2 fields, found {outer}.");
        }

        int tag = buffer.ReadInt32();
        int fieldCount = buffer.ReadArrayHeader(ref state);
        switch (tag)
        {
            case TextStartTag:
                RequireFields(fieldCount, 1, "TextStartEvent");
                value = new TextStartEvent(DomainWire.ReadString(ref buffer)!);
                return;
            case TextDeltaTag:
                RequireFields(fieldCount, 2, "TextDeltaEvent");
                value = new TextDeltaEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!);
                return;
            case TextEndTag:
                RequireFields(fieldCount, 2, "TextEndEvent");
                value = new TextEndEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!);
                return;
            case ThinkingStartTag:
                RequireFields(fieldCount, 1, "ThinkingStartEvent");
                value = new ThinkingStartEvent(DomainWire.ReadString(ref buffer)!);
                return;
            case ThinkingDeltaTag:
                RequireFields(fieldCount, 2, "ThinkingDeltaEvent");
                value = new ThinkingDeltaEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!);
                return;
            case ThinkingEndTag:
                RequireFields(fieldCount, 2, "ThinkingEndEvent");
                value = new ThinkingEndEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!);
                return;
            case ToolCallStartTag:
                RequireFields(fieldCount, 2, "ToolCallStartEvent");
                value = new ToolCallStartEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!);
                return;
            case ToolCallDeltaTag:
                RequireFields(fieldCount, 2, "ToolCallDeltaEvent");
                value = new ToolCallDeltaEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!);
                return;
            case ToolCallEndTag:
                RequireFields(fieldCount, 3, "ToolCallEndEvent");
                value = new ToolCallEndEvent(
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadString(ref buffer)!,
                    DomainWire.ReadJsonElement(ref buffer));
                return;
            case StepStartTag:
                RequireFields(fieldCount, 1, "StepStartEvent");
                value = new StepStartEvent(buffer.ReadInt32());
                return;
            case StepFinishTag:
                RequireFields(fieldCount, 4, "StepFinishEvent");
                value = new StepFinishEvent(
                    buffer.ReadInt32(),
                    DomainWire.ReadString(ref buffer)!,
                    buffer.TryReadNil() ? null : DomainMessageBodies.ReadUsage(ref buffer, ref state),
                    DomainWire.ReadString(ref buffer));
                return;
            case FinishTag:
                RequireFields(fieldCount, 0, "FinishEvent");
                value = new FinishEvent();
                return;
            case ErrorTag:
                RequireFields(fieldCount, 5, "ErrorEvent");
                {
                    string message = DomainWire.ReadString(ref buffer)!;
                    string? exception = DomainWire.ReadString(ref buffer);
                    var kind = (ProviderErrorKind)buffer.ReadInt32();
                    int? statusCode = DomainWire.ReadNullableInt(ref buffer);
                    long? retryAfterTicks = DomainWire.ReadNullableLong(ref buffer);
                    TimeSpan? retryAfter = retryAfterTicks.HasValue
                        ? TimeSpan.FromTicks(retryAfterTicks.Value)
                        : null;
                    value = new ErrorEvent(message, exception, kind, statusCode, retryAfter);
                    return;
                }
            default:
                throw new MessagePackSerializationException($"Unknown LlmEvent tag {tag}.");
        }
    }

    private static void RequireFields(int actual, int expected, string type)
    {
        if (actual != expected)
        {
            throw new MessagePackSerializationException(
                $"{type} payload expects {expected} fields, found {actual}.");
        }
    }
}

/// <summary>AOT-safe wire formatter for <see cref="ModelInfo" />.</summary>
public sealed partial class ModelInfoMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, ModelInfo?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, ModelInfo? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteModelInfo(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref ModelInfo? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = DomainMessageBodies.ReadModelInfo(ref buffer, ref state);
    }
}

/// <summary>AOT-safe wire formatter for <see cref="AgentDefinition" />.</summary>
public sealed partial class AgentDefinitionMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, AgentDefinition?>
{
    public void Initialize(MessagePackFormatterResolver resolver)
    {
    }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, AgentDefinition? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteAgentDefinition(ref buffer, value);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref AgentDefinition? value)
    {
        if (buffer.TryReadNil())
        {
            value = null;
            return;
        }

        value = DomainMessageBodies.ReadAgentDefinition(ref buffer, ref state);
    }
}

internal static class DomainMessageBodies
{
    public static void WriteAgentMessage<TWriteBuffer>(ref TWriteBuffer writer, AgentMessage? value)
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
            case UserMessage user:
                writer.WriteInt32(0);
                WriteUser(ref writer, user);
                break;
            case AssistantMessage assistant:
                writer.WriteInt32(1);
                WriteAssistant(ref writer, assistant);
                break;
            case ToolResultMessage result:
                writer.WriteInt32(2);
                WriteToolResultMessage(ref writer, result);
                break;
            default:
                throw new MessagePackSerializationException(
                    $"Unsupported AgentMessage subtype {value.GetType().Name}.");
        }
    }

    public static AgentMessage? ReadAgentMessage<TReadBuffer>(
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
                $"AgentMessage payload expects 2 fields, found {outer}.");
        }

        int tag = reader.ReadInt32();
        return tag switch
        {
            0 => ReadUser(ref reader, ref state),
            1 => ReadAssistant(ref reader, ref state),
            2 => ReadToolResultMessage(ref reader, ref state),
            _ => throw new MessagePackSerializationException($"Unknown AgentMessage tag {tag}.")
        };
    }

    public static void WriteUser<TWriteBuffer>(ref TWriteBuffer writer, UserMessage value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(8);
        DomainWire.WriteString(ref writer, value.Id);
        DomainWire.WriteString(ref writer, value.SessionId);
        DomainWire.WriteDateTimeOffset(ref writer, value.CreatedAt);
        DomainWire.WriteString(ref writer, value.Content);
        DomainWire.WriteString(ref writer, value.Agent);
        DomainWire.WriteString(ref writer, value.Model);
        DomainWire.WriteString(ref writer, value.ParentId);
        if (value.Attachments is null)
        {
            writer.WriteNil();
        }
        else
        {
            writer.WriteArrayHeader(value.Attachments.Count);
            foreach (ImageAttachment attachment in value.Attachments)
            {
                WriteImageAttachment(ref writer, attachment);
            }
        }
    }

    public static UserMessage ReadUser<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 8)
        {
            throw new MessagePackSerializationException(
                $"UserMessage payload expects 8 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string sessionId = DomainWire.ReadString(ref reader)!;
        DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
        string content = DomainWire.ReadString(ref reader)!;
        string agent = DomainWire.ReadString(ref reader)!;
        string model = DomainWire.ReadString(ref reader)!;
        string? parentId = DomainWire.ReadString(ref reader);
        IReadOnlyList<ImageAttachment>? attachments = null;
        if (!reader.TryReadNil())
        {
            int count = reader.ReadArrayHeader(ref state);
            var list = new List<ImageAttachment>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(ReadImageAttachment(ref reader, ref state));
            }

            attachments = list;
        }

        return new UserMessage(id, sessionId, createdAt, content, agent, model, parentId, attachments);
    }

    public static void WriteAssistant<TWriteBuffer>(ref TWriteBuffer writer, AssistantMessage value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(10);
        DomainWire.WriteString(ref writer, value.Id);
        DomainWire.WriteString(ref writer, value.SessionId);
        DomainWire.WriteDateTimeOffset(ref writer, value.CreatedAt);
        IReadOnlyList<ContentPart> parts = value.Parts;
        writer.WriteArrayHeader(parts.Count);
        foreach (ContentPart part in parts)
        {
            WriteContentPart(ref writer, part);
        }

        writer.WriteInt32((int)value.StopReason);
        WriteUsage(ref writer, value.Usage);
        DomainWire.WriteString(ref writer, value.Model);
        DomainWire.WriteString(ref writer, value.ParentId);
        writer.WriteBoolean(value.IsSummary);
        DomainWire.WriteString(ref writer, value.SummaryFirstKeptId);
    }

    public static AssistantMessage ReadAssistant<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 10)
        {
            throw new MessagePackSerializationException(
                $"AssistantMessage payload expects 10 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string sessionId = DomainWire.ReadString(ref reader)!;
        DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
        int partCount = reader.ReadArrayHeader(ref state);
        var parts = new ContentPart[partCount];
        for (int i = 0; i < partCount; i++)
        {
            parts[i] = ReadContentPart(ref reader, ref state);
        }

        var stopReason = (StopReason)reader.ReadInt32();
        Usage usage = ReadUsage(ref reader, ref state);
        string model = DomainWire.ReadString(ref reader)!;
        string? parentId = DomainWire.ReadString(ref reader);
        bool isSummary = reader.ReadBoolean();
        string? summaryFirstKeptId = DomainWire.ReadString(ref reader);
        return new AssistantMessage(
            id,
            sessionId,
            createdAt,
            parts,
            stopReason,
            usage,
            model,
            parentId,
            isSummary,
            summaryFirstKeptId);
    }

    public static void WriteToolResultMessage<TWriteBuffer>(ref TWriteBuffer writer, ToolResultMessage value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(5);
        DomainWire.WriteString(ref writer, value.Id);
        DomainWire.WriteString(ref writer, value.SessionId);
        DomainWire.WriteDateTimeOffset(ref writer, value.CreatedAt);
        IReadOnlyList<ToolResultEntry> results = value.Results;
        writer.WriteArrayHeader(results.Count);
        foreach (ToolResultEntry entry in results)
        {
            WriteToolResultEntry(ref writer, entry);
        }

        DomainWire.WriteString(ref writer, value.ParentId);
    }

    public static ToolResultMessage ReadToolResultMessage<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 5)
        {
            throw new MessagePackSerializationException(
                $"ToolResultMessage payload expects 5 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string sessionId = DomainWire.ReadString(ref reader)!;
        DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
        int count = reader.ReadArrayHeader(ref state);
        var results = new ToolResultEntry[count];
        for (int i = 0; i < count; i++)
        {
            results[i] = ReadToolResultEntry(ref reader, ref state);
        }

        string? parentId = DomainWire.ReadString(ref reader);
        return new ToolResultMessage(id, sessionId, createdAt, results, parentId);
    }

    private static void WriteContentPart<TWriteBuffer>(ref TWriteBuffer writer, ContentPart part)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(2);
        switch (part)
        {
            case TextPart text:
                writer.WriteInt32(0);
                writer.WriteArrayHeader(1);
                DomainWire.WriteString(ref writer, text.Text);
                break;
            case ThinkingPart thinking:
                writer.WriteInt32(1);
                writer.WriteArrayHeader(1);
                DomainWire.WriteString(ref writer, thinking.Text);
                break;
            case ToolCallPart call:
                writer.WriteInt32(2);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, call.Id);
                DomainWire.WriteString(ref writer, call.ToolName);
                DomainWire.WriteJsonElement(ref writer, call.Args);
                break;
            case FilePart file:
                writer.WriteInt32(3);
                writer.WriteArrayHeader(4);
                DomainWire.WriteString(ref writer, file.Path);
                DomainWire.WriteString(ref writer, file.MimeType);
                writer.WriteInt64(file.SizeBytes);
                DomainWire.WriteBytes(ref writer, file.Data);
                break;
            default:
                throw new MessagePackSerializationException(
                    $"Unsupported ContentPart subtype {part.GetType().Name}.");
        }
    }

    private static ContentPart ReadContentPart<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int outer = reader.ReadArrayHeader(ref state);
        if (outer != 2)
        {
            throw new MessagePackSerializationException(
                $"ContentPart payload expects 2 fields, found {outer}.");
        }

        int tag = reader.ReadInt32();
        int fieldCount = reader.ReadArrayHeader(ref state);
        switch (tag)
        {
            case 0:
                if (fieldCount != 1) throw new MessagePackSerializationException("TextPart expects 1 field.");
                return new TextPart(DomainWire.ReadString(ref reader)!);
            case 1:
                if (fieldCount != 1) throw new MessagePackSerializationException("ThinkingPart expects 1 field.");
                return new ThinkingPart(DomainWire.ReadString(ref reader)!);
            case 2:
                if (fieldCount != 3) throw new MessagePackSerializationException("ToolCallPart expects 3 fields.");
                {
                    string id = DomainWire.ReadString(ref reader)!;
                    string toolName = DomainWire.ReadString(ref reader)!;
                    JsonElement args = DomainWire.ReadJsonElement(ref reader);
                    return new ToolCallPart(id, toolName, args);
                }
            case 3:
                if (fieldCount != 4) throw new MessagePackSerializationException("FilePart expects 4 fields.");
                {
                    string path = DomainWire.ReadString(ref reader)!;
                    string mime = DomainWire.ReadString(ref reader)!;
                    long size = reader.ReadInt64();
                    byte[]? data = DomainWire.ReadBytes(ref reader);
                    return new FilePart(path, mime, size, data);
                }
            default:
                throw new MessagePackSerializationException($"Unknown ContentPart tag {tag}.");
        }
    }

    public static void WriteUsage<TWriteBuffer>(ref TWriteBuffer writer, Usage value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(5);
        writer.WriteInt32(value.InputTokens);
        writer.WriteInt32(value.OutputTokens);
        DomainWire.WriteNullableInt(ref writer, value.ReasoningTokens);
        DomainWire.WriteNullableInt(ref writer, value.CacheReadTokens);
        DomainWire.WriteNullableInt(ref writer, value.CacheWriteTokens);
    }

    public static Usage ReadUsage<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 5)
        {
            throw new MessagePackSerializationException(
                $"Usage payload expects 5 fields, found {fieldCount}.");
        }

        int input = reader.ReadInt32();
        int output = reader.ReadInt32();
        int? reasoning = DomainWire.ReadNullableInt(ref reader);
        int? cacheRead = DomainWire.ReadNullableInt(ref reader);
        int? cacheWrite = DomainWire.ReadNullableInt(ref reader);
        return new Usage(input, output, reasoning, cacheRead, cacheWrite);
    }

    private static void WriteToolResultEntry<TWriteBuffer>(ref TWriteBuffer writer, ToolResultEntry value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(6);
        DomainWire.WriteString(ref writer, value.ToolCallId);
        DomainWire.WriteString(ref writer, value.ToolName);
        DomainWire.WriteString(ref writer, value.Output);
        writer.WriteBoolean(value.IsError);
        WriteNullableDeferredList(ref writer, value.DeferredContexts);
        WriteNullableToolError(ref writer, value.ErrorInfo);
    }

    private static ToolResultEntry ReadToolResultEntry<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 6)
        {
            throw new MessagePackSerializationException(
                $"ToolResultEntry payload expects 6 fields, found {fieldCount}.");
        }

        string toolCallId = DomainWire.ReadString(ref reader)!;
        string toolName = DomainWire.ReadString(ref reader)!;
        string output = DomainWire.ReadString(ref reader)!;
        bool isError = reader.ReadBoolean();
        IReadOnlyList<DeferredToolContext>? deferred = ReadNullableDeferredList(ref reader, ref state);
        ToolErrorInfo? errorInfo = ReadNullableToolError(ref reader, ref state);
        return new ToolResultEntry(toolCallId, toolName, output, isError)
        {
            DeferredContexts = deferred,
            ErrorInfo = errorInfo
        };
    }

    public static void WriteToolResult<TWriteBuffer>(ref TWriteBuffer writer, ToolResult value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(6);
        DomainWire.WriteString(ref writer, value.Output);
        writer.WriteBoolean(value.IsError);
        if (value.Attachments is null)
        {
            writer.WriteNil();
        }
        else
        {
            writer.WriteArrayHeader(value.Attachments.Count);
            foreach (FileAttachment attachment in value.Attachments)
            {
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, attachment.Path);
                DomainWire.WriteString(ref writer, attachment.MimeType);
                DomainWire.WriteBytes(ref writer, attachment.Data);
            }
        }

        WriteNullableDeferredList(ref writer, value.DeferredContexts);
        WriteNullableToolError(ref writer, value.ErrorInfo);
        writer.WriteInt32((int)value.Effect);
    }

    public static ToolResult ReadToolResult<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 6)
        {
            throw new MessagePackSerializationException(
                $"ToolResult payload expects 6 fields, found {fieldCount}.");
        }

        string output = DomainWire.ReadString(ref reader)!;
        bool isError = reader.ReadBoolean();
        IReadOnlyList<FileAttachment>? attachments = null;
        if (!reader.TryReadNil())
        {
            int count = reader.ReadArrayHeader(ref state);
            var list = new List<FileAttachment>(count);
            for (int i = 0; i < count; i++)
            {
                int attachmentFields = reader.ReadArrayHeader(ref state);
                if (attachmentFields != 3)
                {
                    throw new MessagePackSerializationException(
                        $"FileAttachment payload expects 3 fields, found {attachmentFields}.");
                }

                list.Add(new FileAttachment(
                    DomainWire.ReadString(ref reader)!,
                    DomainWire.ReadString(ref reader)!,
                    DomainWire.ReadBytes(ref reader) ?? Array.Empty<byte>()));
            }

            attachments = list;
        }

        IReadOnlyList<DeferredToolContext>? deferred = ReadNullableDeferredList(ref reader, ref state);
        ToolErrorInfo? errorInfo = ReadNullableToolError(ref reader, ref state);
        var effect = (ToolResultEffect)reader.ReadInt32();
        return new ToolResult(output, isError)
        {
            Attachments = attachments,
            DeferredContexts = deferred,
            ErrorInfo = errorInfo,
            Effect = effect
        };
    }

    private static void WriteNullableDeferredList<TWriteBuffer>(
        ref TWriteBuffer writer,
        IReadOnlyList<DeferredToolContext>? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(value.Count);
        foreach (DeferredToolContext context in value)
        {
            writer.WriteArrayHeader(3);
            DomainWire.WriteString(ref writer, context.Content);
            DomainWire.WriteString(ref writer, context.Source);
            if (context.Metadata is null)
            {
                writer.WriteNil();
            }
            else
            {
                writer.WriteArrayHeader(context.Metadata.Count);
                foreach (DeferredContextMetadata metadata in context.Metadata)
                {
                    writer.WriteArrayHeader(2);
                    DomainWire.WriteString(ref writer, metadata.Key);
                    DomainWire.WriteString(ref writer, metadata.Value);
                }
            }
        }
    }

    private static IReadOnlyList<DeferredToolContext>? ReadNullableDeferredList<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int count = reader.ReadArrayHeader(ref state);
        var list = new List<DeferredToolContext>(count);
        for (int i = 0; i < count; i++)
        {
            int fields = reader.ReadArrayHeader(ref state);
            if (fields != 3)
            {
                throw new MessagePackSerializationException(
                    $"DeferredToolContext payload expects 3 fields, found {fields}.");
            }

            string content = DomainWire.ReadString(ref reader)!;
            string source = DomainWire.ReadString(ref reader)!;
            IReadOnlyList<DeferredContextMetadata>? metadata = null;
            if (!reader.TryReadNil())
            {
                int metaCount = reader.ReadArrayHeader(ref state);
                var metaList = new List<DeferredContextMetadata>(metaCount);
                for (int m = 0; m < metaCount; m++)
                {
                    int metaFields = reader.ReadArrayHeader(ref state);
                    if (metaFields != 2)
                    {
                        throw new MessagePackSerializationException(
                            $"DeferredContextMetadata payload expects 2 fields, found {metaFields}.");
                    }

                    metaList.Add(new DeferredContextMetadata(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!));
                }

                metadata = metaList;
            }

            list.Add(new DeferredToolContext(content, source, metadata));
        }

        return list;
    }

    private static void WriteNullableToolError<TWriteBuffer>(
        ref TWriteBuffer writer,
        ToolErrorInfo? value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(3);
        DomainWire.WriteString(ref writer, value.Name);
        DomainWire.WriteString(ref writer, value.Code);
        DomainWire.WriteString(ref writer, value.Reason);
    }

    private static ToolErrorInfo? ReadNullableToolError<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int fields = reader.ReadArrayHeader(ref state);
        if (fields != 3)
        {
            throw new MessagePackSerializationException(
                $"ToolErrorInfo payload expects 3 fields, found {fields}.");
        }

        string name = DomainWire.ReadString(ref reader)!;
        string code = DomainWire.ReadString(ref reader)!;
        string? reason = DomainWire.ReadString(ref reader);
        return new ToolErrorInfo(name, code, reason);
    }

    private static void WriteImageAttachment<TWriteBuffer>(ref TWriteBuffer writer, ImageAttachment value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(5);
        DomainWire.WriteString(ref writer, value.Path);
        DomainWire.WriteString(ref writer, value.MimeType);
        writer.WriteInt32(value.Width);
        writer.WriteInt32(value.Height);
        DomainWire.WriteBytes(ref writer, value.Data);
    }

    private static ImageAttachment ReadImageAttachment<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fields = reader.ReadArrayHeader(ref state);
        if (fields != 5)
        {
            throw new MessagePackSerializationException(
                $"ImageAttachment payload expects 5 fields, found {fields}.");
        }

        string path = DomainWire.ReadString(ref reader)!;
        string mime = DomainWire.ReadString(ref reader)!;
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        byte[] data = DomainWire.ReadBytes(ref reader) ?? Array.Empty<byte>();
        return new ImageAttachment(path, mime, width, height, data);
    }

    public static void WritePricing<TWriteBuffer>(ref TWriteBuffer writer, Pricing value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(4);
        DomainWire.WriteDecimal(ref writer, value.InputPerMillion);
        DomainWire.WriteDecimal(ref writer, value.OutputPerMillion);
        DomainWire.WriteNullableDecimal(ref writer, value.CacheReadPerMillion);
        DomainWire.WriteNullableDecimal(ref writer, value.CacheWritePerMillion);
    }

    public static Pricing ReadPricing<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fields = reader.ReadArrayHeader(ref state);
        if (fields != 4)
        {
            throw new MessagePackSerializationException(
                $"Pricing payload expects 4 fields, found {fields}.");
        }

        decimal input = DomainWire.ReadDecimal(ref reader);
        decimal output = DomainWire.ReadDecimal(ref reader);
        decimal? cacheRead = DomainWire.ReadNullableDecimal(ref reader);
        decimal? cacheWrite = DomainWire.ReadNullableDecimal(ref reader);
        return new Pricing(input, output, cacheRead, cacheWrite);
    }

    public static void WriteModelInfo<TWriteBuffer>(ref TWriteBuffer writer, ModelInfo value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(10);
        DomainWire.WriteString(ref writer, value.Id);
        DomainWire.WriteString(ref writer, value.ProviderId);
        DomainWire.WriteString(ref writer, value.DisplayName);
        writer.WriteInt32(value.ContextWindow);
        writer.WriteInt32(value.MaxOutputTokens);
        writer.WriteBoolean(value.SupportsReasoning);
        writer.WriteBoolean(value.SupportsVision);
        writer.WriteBoolean(value.SupportsToolUse);
        WritePricing(ref writer, value.Pricing);
        DomainWire.WriteString(ref writer, value.PromptTemplate);
    }

    public static ModelInfo ReadModelInfo<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 10)
        {
            throw new MessagePackSerializationException(
                $"ModelInfo payload expects 10 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string providerId = DomainWire.ReadString(ref reader)!;
        string displayName = DomainWire.ReadString(ref reader)!;
        int contextWindow = reader.ReadInt32();
        int maxOutputTokens = reader.ReadInt32();
        bool supportsReasoning = reader.ReadBoolean();
        bool supportsVision = reader.ReadBoolean();
        bool supportsToolUse = reader.ReadBoolean();
        Pricing pricing = ReadPricing(ref reader, ref state);
        string promptTemplate = DomainWire.ReadString(ref reader)!;
        return new ModelInfo(
            id,
            providerId,
            displayName,
            contextWindow,
            maxOutputTokens,
            supportsReasoning,
            supportsVision,
            supportsToolUse,
            pricing,
            promptTemplate);
    }

    public static void WriteAgentDefinition<TWriteBuffer>(ref TWriteBuffer writer, AgentDefinition value)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(17);
        DomainWire.WriteString(ref writer, value.Name.Value);
        DomainWire.WriteString(ref writer, value.DisplayName);
        DomainWire.WriteString(ref writer, value.Description);
        DomainWire.WriteString(ref writer, value.Model);
        DomainWire.WriteString(ref writer, value.ProviderId);
        writer.WriteInt32(value.MaxSteps);
        DomainWire.WriteNullableDecimal(ref writer, value.Temperature);
        DomainWire.WriteNullableInt(ref writer, value.ReasoningEffort is { } effort ? (int?)effort : null);
        DomainWire.WriteString(ref writer, value.SystemPromptAppend);
        writer.WriteBoolean(value.IsSubAgent);
        writer.WriteBoolean(value.Hidden);
        DomainWire.WriteNullableInt(ref writer, value.ToolTimeoutSeconds);
        writer.WriteInt32(value.RepeatToolThreshold);
        writer.WriteBoolean(value.Budget is not null);
        DomainWire.WriteNullableInt(ref writer, value.Budget?.MaxTokens);
        DomainWire.WriteNullableDecimal(ref writer, value.Budget?.MaxCostUsd);
        DomainWire.WriteNullableLong(ref writer, value.Budget?.MaxOutputBytes);
    }

    public static AgentDefinition ReadAgentDefinition<TReadBuffer>(
        ref TReadBuffer reader,
        ref DeserializeState state)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fieldCount = reader.ReadArrayHeader(ref state);
        if (fieldCount != 17)
        {
            throw new MessagePackSerializationException(
                $"AgentDefinition payload expects 17 fields, found {fieldCount}.");
        }

        string nameValue = DomainWire.ReadString(ref reader)!;
        string displayName = DomainWire.ReadString(ref reader)!;
        string description = DomainWire.ReadString(ref reader)!;
        string model = DomainWire.ReadString(ref reader)!;
        string providerId = DomainWire.ReadString(ref reader)!;
        int maxSteps = reader.ReadInt32();
        decimal? temperature = DomainWire.ReadNullableDecimal(ref reader);
        int? reasoningCode = DomainWire.ReadNullableInt(ref reader);
        ReasoningEffort? reasoning = reasoningCode switch
        {
            0 => ReasoningEffort.Low,
            1 => ReasoningEffort.Medium,
            2 => ReasoningEffort.High,
            3 => ReasoningEffort.Max,
            _ => null,
        };
        string? systemPromptAppend = DomainWire.ReadString(ref reader);
        bool isSubAgent = reader.ReadBoolean();
        bool hidden = reader.ReadBoolean();
        int? toolTimeoutSeconds = DomainWire.ReadNullableInt(ref reader);
        int repeatToolThreshold = reader.ReadInt32();
        bool hasBudget = reader.ReadBoolean();
        int? maxTokens = DomainWire.ReadNullableInt(ref reader);
        decimal? maxCostUsd = DomainWire.ReadNullableDecimal(ref reader);
        long? maxOutputBytes = DomainWire.ReadNullableLong(ref reader);

        Result<AgentName> parsed = AgentName.TryCreate(nameValue);
        AgentName name = parsed.IsSuccess ? parsed.Value : AgentName.Create(AgentName.Fallback);
        RunBudgetCaps? budget = hasBudget ? new RunBudgetCaps(maxTokens, maxCostUsd, maxOutputBytes) : null;
        return new AgentDefinition(
            name,
            displayName,
            description,
            model,
            providerId,
            PermissionRuleset.Default,
            maxSteps,
            temperature,
            reasoning,
            systemPromptAppend,
            isSubAgent,
            hidden,
            toolTimeoutSeconds,
            budget)
        {
            RepeatToolThreshold = repeatToolThreshold,
        };
    }
}
