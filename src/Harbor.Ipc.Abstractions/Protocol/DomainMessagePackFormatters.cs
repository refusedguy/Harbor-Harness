using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using MessagePack;
using MessagePack.Formatters;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe primitive encoding for domain payloads. Deliberately
///     never calls <see cref="IFormatterResolver" />: the dynamic enum and
///     object resolvers in <c>StandardResolver</c> fail under NativeAOT.
/// </summary>
internal static class DomainWire
{
    public static void WriteString(ref MessagePackWriter writer, string? value)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.Write(value);
    }

    public static string? ReadString(ref MessagePackReader reader)
    {
        return reader.TryReadNil() ? null : reader.ReadString();
    }

    public static void WriteDateTimeOffset(ref MessagePackWriter writer, DateTimeOffset value)
    {
        writer.Write(value.ToString("O", CultureInfo.InvariantCulture));
    }

    public static DateTimeOffset ReadDateTimeOffset(ref MessagePackReader reader)
    {
        return DateTimeOffset.Parse(
            reader.ReadString()!,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
    }

    public static void WriteDecimal(ref MessagePackWriter writer, decimal value)
    {
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    public static decimal ReadDecimal(ref MessagePackReader reader)
    {
        return decimal.Parse(reader.ReadString()!, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    public static void WriteNullableDecimal(ref MessagePackWriter writer, decimal? value)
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

    public static decimal? ReadNullableDecimal(ref MessagePackReader reader)
    {
        return reader.TryReadNil() ? null : ReadDecimal(ref reader);
    }

    public static void WriteNullableInt(ref MessagePackWriter writer, int? value)
    {
        if (value.HasValue)
        {
            writer.Write(value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static int? ReadNullableInt(ref MessagePackReader reader)
    {
        return reader.TryReadNil() ? null : reader.ReadInt32();
    }

    public static void WriteNullableLong(ref MessagePackWriter writer, long? value)
    {
        if (value.HasValue)
        {
            writer.Write(value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static long? ReadNullableLong(ref MessagePackReader reader)
    {
        return reader.TryReadNil() ? null : reader.ReadInt64();
    }

    public static void WriteNullableDouble(ref MessagePackWriter writer, double? value)
    {
        if (value.HasValue)
        {
            writer.Write(value.Value);
        }
        else
        {
            writer.WriteNil();
        }
    }

    public static double? ReadNullableDouble(ref MessagePackReader reader)
    {
        return reader.TryReadNil() ? null : reader.ReadDouble();
    }

    public static void WriteBytes(ref MessagePackWriter writer, byte[]? value)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.Write(value.AsSpan());
    }

    public static byte[]? ReadBytes(ref MessagePackReader reader)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        ReadOnlySequence<byte>? sequence = reader.ReadBytes();
        return sequence.HasValue ? sequence.Value.ToArray() : null;
    }

    public static void WriteJsonElement(ref MessagePackWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            writer.WriteNil();
            return;
        }

        writer.Write(value.GetRawText());
    }

    public static JsonElement ReadJsonElement(ref MessagePackReader reader)
    {
        if (reader.TryReadNil())
        {
            return default;
        }

        string json = reader.ReadString()!;
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>AOT-safe wire formatter for the polymorphic <see cref="AgentMessage" /> hierarchy.</summary>
public sealed class AgentMessageMessagePackFormatter : IMessagePackFormatter<AgentMessage?>
{
    public void Serialize(ref MessagePackWriter writer, AgentMessage? value, MessagePackSerializerOptions options)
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
                writer.Write(0);
                DomainMessageBodies.WriteUser(ref writer, user);
                break;
            case AssistantMessage assistant:
                writer.Write(1);
                DomainMessageBodies.WriteAssistant(ref writer, assistant);
                break;
            case ToolResultMessage result:
                writer.Write(2);
                DomainMessageBodies.WriteToolResultMessage(ref writer, result);
                break;
            default:
                throw new MessagePackSerializationException(
                    $"Unsupported AgentMessage subtype {value.GetType().Name}.");
        }
    }

    public AgentMessage? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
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
                    $"AgentMessage payload expects 2 fields, found {outer}.");
            }

            int tag = reader.ReadInt32();
            return tag switch
            {
                0 => DomainMessageBodies.ReadUser(ref reader),
                1 => DomainMessageBodies.ReadAssistant(ref reader),
                2 => DomainMessageBodies.ReadToolResultMessage(ref reader),
                _ => throw new MessagePackSerializationException($"Unknown AgentMessage tag {tag}.")
            };
        }
        finally
        {
            reader.Depth--;
        }
    }
}

/// <summary>AOT-safe wire formatter for concrete <see cref="AssistantMessage" /> events.</summary>
public sealed class AssistantMessageMessagePackFormatter : IMessagePackFormatter<AssistantMessage?>
{
    public void Serialize(ref MessagePackWriter writer, AssistantMessage? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteAssistant(ref writer, value);
    }

    public AssistantMessage? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        options.Security.DepthStep(ref reader);
        try
        {
            return DomainMessageBodies.ReadAssistant(ref reader);
        }
        finally
        {
            reader.Depth--;
        }
    }
}

/// <summary>AOT-safe wire formatter for <see cref="ToolResult" /> events.</summary>
public sealed class ToolResultMessagePackFormatter : IMessagePackFormatter<ToolResult?>
{
    public void Serialize(ref MessagePackWriter writer, ToolResult? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteToolResult(ref writer, value);
    }

    public ToolResult? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        options.Security.DepthStep(ref reader);
        try
        {
            return DomainMessageBodies.ReadToolResult(ref reader);
        }
        finally
        {
            reader.Depth--;
        }
    }
}

/// <summary>AOT-safe wire formatter for concrete <see cref="ToolResultMessage" /> events.</summary>
public sealed class ToolResultMessageMessagePackFormatter : IMessagePackFormatter<ToolResultMessage?>
{
    public void Serialize(ref MessagePackWriter writer, ToolResultMessage? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        DomainMessageBodies.WriteToolResultMessage(ref writer, value);
    }

    public ToolResultMessage? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        options.Security.DepthStep(ref reader);
        try
        {
            return DomainMessageBodies.ReadToolResultMessage(ref reader);
        }
        finally
        {
            reader.Depth--;
        }
    }
}

/// <summary>
///     AOT-safe wire formatter for the polymorphic <see cref="LlmEvent" /> hierarchy.
///     Every subtype carries an explicit tag and explicit field list; no enum
///     or object resolver is consulted.
/// </summary>
public sealed class LlmEventMessagePackFormatter : IMessagePackFormatter<LlmEvent?>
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

    public void Serialize(ref MessagePackWriter writer, LlmEvent? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(2);
        switch (value)
        {
            case TextStartEvent e:
                writer.Write(TextStartTag);
                writer.WriteArrayHeader(1);
                DomainWire.WriteString(ref writer, e.Id);
                return;
            case TextDeltaEvent e:
                writer.Write(TextDeltaTag);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.Delta);
                return;
            case TextEndEvent e:
                writer.Write(TextEndTag);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.FinalText);
                return;
            case ThinkingStartEvent e:
                writer.Write(ThinkingStartTag);
                writer.WriteArrayHeader(1);
                DomainWire.WriteString(ref writer, e.Id);
                return;
            case ThinkingDeltaEvent e:
                writer.Write(ThinkingDeltaTag);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.Delta);
                return;
            case ThinkingEndEvent e:
                writer.Write(ThinkingEndTag);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.FinalText);
                return;
            case ToolCallStartEvent e:
                writer.Write(ToolCallStartTag);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.ToolName);
                return;
            case ToolCallDeltaEvent e:
                writer.Write(ToolCallDeltaTag);
                writer.WriteArrayHeader(2);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.ArgsDelta);
                return;
            case ToolCallEndEvent e:
                writer.Write(ToolCallEndTag);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, e.Id);
                DomainWire.WriteString(ref writer, e.ToolName);
                DomainWire.WriteJsonElement(ref writer, e.Args);
                return;
            case StepStartEvent e:
                writer.Write(StepStartTag);
                writer.WriteArrayHeader(1);
                writer.Write(e.Index);
                return;
            case StepFinishEvent e:
                writer.Write(StepFinishTag);
                writer.WriteArrayHeader(4);
                writer.Write(e.Index);
                DomainWire.WriteString(ref writer, e.FinishReason);
                if (e.Usage is null)
                {
                    writer.WriteNil();
                }
                else
                {
                    DomainMessageBodies.WriteUsage(ref writer, e.Usage);
                }

                DomainWire.WriteString(ref writer, e.ProviderModelId);
                return;
            case FinishEvent:
                writer.Write(FinishTag);
                writer.WriteArrayHeader(0);
                return;
            case ErrorEvent e:
                writer.Write(ErrorTag);
                writer.WriteArrayHeader(5);
                DomainWire.WriteString(ref writer, e.Message);
                DomainWire.WriteString(ref writer, e.Exception);
                writer.Write((int)e.Kind);
                DomainWire.WriteNullableInt(ref writer, e.StatusCode);
                DomainWire.WriteNullableLong(ref writer, e.RetryAfter?.Ticks);
                return;
        }

        throw new MessagePackSerializationException(
            $"Unsupported LlmEvent subtype {value.GetType().Name}.");
    }

    public LlmEvent? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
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
                    $"LlmEvent payload expects 2 fields, found {outer}.");
            }

            int tag = reader.ReadInt32();
            int fieldCount = reader.ReadArrayHeader();
            switch (tag)
            {
                case TextStartTag:
                    RequireFields(fieldCount, 1, "TextStartEvent");
                    return new TextStartEvent(DomainWire.ReadString(ref reader)!);
                case TextDeltaTag:
                    RequireFields(fieldCount, 2, "TextDeltaEvent");
                    return new TextDeltaEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!);
                case TextEndTag:
                    RequireFields(fieldCount, 2, "TextEndEvent");
                    return new TextEndEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!);
                case ThinkingStartTag:
                    RequireFields(fieldCount, 1, "ThinkingStartEvent");
                    return new ThinkingStartEvent(DomainWire.ReadString(ref reader)!);
                case ThinkingDeltaTag:
                    RequireFields(fieldCount, 2, "ThinkingDeltaEvent");
                    return new ThinkingDeltaEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!);
                case ThinkingEndTag:
                    RequireFields(fieldCount, 2, "ThinkingEndEvent");
                    return new ThinkingEndEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!);
                case ToolCallStartTag:
                    RequireFields(fieldCount, 2, "ToolCallStartEvent");
                    return new ToolCallStartEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!);
                case ToolCallDeltaTag:
                    RequireFields(fieldCount, 2, "ToolCallDeltaEvent");
                    return new ToolCallDeltaEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!);
                case ToolCallEndTag:
                    RequireFields(fieldCount, 3, "ToolCallEndEvent");
                    return new ToolCallEndEvent(
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadString(ref reader)!,
                        DomainWire.ReadJsonElement(ref reader));
                case StepStartTag:
                    RequireFields(fieldCount, 1, "StepStartEvent");
                    return new StepStartEvent(reader.ReadInt32());
                case StepFinishTag:
                    RequireFields(fieldCount, 4, "StepFinishEvent");
                    return new StepFinishEvent(
                        reader.ReadInt32(),
                        DomainWire.ReadString(ref reader)!,
                        reader.TryReadNil() ? null : DomainMessageBodies.ReadUsage(ref reader),
                        DomainWire.ReadString(ref reader));
                case FinishTag:
                    RequireFields(fieldCount, 0, "FinishEvent");
                    return new FinishEvent();
                case ErrorTag:
                    RequireFields(fieldCount, 5, "ErrorEvent");
                    {
                        string message = DomainWire.ReadString(ref reader)!;
                        string? exception = DomainWire.ReadString(ref reader);
                        var kind = (ProviderErrorKind)reader.ReadInt32();
                        int? statusCode = DomainWire.ReadNullableInt(ref reader);
                        long? retryAfterTicks = DomainWire.ReadNullableLong(ref reader);
                        TimeSpan? retryAfter = retryAfterTicks.HasValue
                            ? TimeSpan.FromTicks(retryAfterTicks.Value)
                            : null;
                        return new ErrorEvent(message, exception, kind, statusCode, retryAfter);
                    }
                default:
                    throw new MessagePackSerializationException($"Unknown LlmEvent tag {tag}.");
            }
        }
        finally
        {
            reader.Depth--;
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
public sealed class ModelInfoMessagePackFormatter : IMessagePackFormatter<ModelInfo?>
{
    public void Serialize(ref MessagePackWriter writer, ModelInfo? value, MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(10);
        DomainWire.WriteString(ref writer, value.Id);
        DomainWire.WriteString(ref writer, value.ProviderId);
        DomainWire.WriteString(ref writer, value.DisplayName);
        writer.Write(value.ContextWindow);
        writer.Write(value.MaxOutputTokens);
        writer.Write(value.SupportsReasoning);
        writer.Write(value.SupportsVision);
        writer.Write(value.SupportsToolUse);
        DomainMessageBodies.WritePricing(ref writer, value.Pricing);
        DomainWire.WriteString(ref writer, value.PromptTemplate);
    }

    public ModelInfo? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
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
            Pricing pricing = DomainMessageBodies.ReadPricing(ref reader);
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
        finally
        {
            reader.Depth--;
        }
    }
}

internal static class DomainMessageBodies
{
    public static void WriteUser(ref MessagePackWriter writer, UserMessage value)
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

    public static UserMessage ReadUser(ref MessagePackReader reader)
    {
        int fieldCount = reader.ReadArrayHeader();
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
            int count = reader.ReadArrayHeader();
            var list = new List<ImageAttachment>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(ReadImageAttachment(ref reader));
            }

            attachments = list;
        }

        return new UserMessage(id, sessionId, createdAt, content, agent, model, parentId, attachments);
    }

    public static void WriteAssistant(ref MessagePackWriter writer, AssistantMessage value)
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

        writer.Write((int)value.StopReason);
        WriteUsage(ref writer, value.Usage);
        DomainWire.WriteString(ref writer, value.Model);
        DomainWire.WriteString(ref writer, value.ParentId);
        writer.Write(value.IsSummary);
        DomainWire.WriteString(ref writer, value.SummaryFirstKeptId);
    }

    public static AssistantMessage ReadAssistant(ref MessagePackReader reader)
    {
        int fieldCount = reader.ReadArrayHeader();
        if (fieldCount != 10)
        {
            throw new MessagePackSerializationException(
                $"AssistantMessage payload expects 10 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string sessionId = DomainWire.ReadString(ref reader)!;
        DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
        int partCount = reader.ReadArrayHeader();
        var parts = new ContentPart[partCount];
        for (int i = 0; i < partCount; i++)
        {
            parts[i] = ReadContentPart(ref reader);
        }

        var stopReason = (StopReason)reader.ReadInt32();
        Usage usage = ReadUsage(ref reader);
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

    public static void WriteToolResultMessage(ref MessagePackWriter writer, ToolResultMessage value)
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

    public static ToolResultMessage ReadToolResultMessage(ref MessagePackReader reader)
    {
        int fieldCount = reader.ReadArrayHeader();
        if (fieldCount != 5)
        {
            throw new MessagePackSerializationException(
                $"ToolResultMessage payload expects 5 fields, found {fieldCount}.");
        }

        string id = DomainWire.ReadString(ref reader)!;
        string sessionId = DomainWire.ReadString(ref reader)!;
        DateTimeOffset createdAt = DomainWire.ReadDateTimeOffset(ref reader);
        int count = reader.ReadArrayHeader();
        var results = new ToolResultEntry[count];
        for (int i = 0; i < count; i++)
        {
            results[i] = ReadToolResultEntry(ref reader);
        }

        string? parentId = DomainWire.ReadString(ref reader);
        return new ToolResultMessage(id, sessionId, createdAt, results, parentId);
    }

    private static void WriteContentPart(ref MessagePackWriter writer, ContentPart part)
    {
        writer.WriteArrayHeader(2);
        switch (part)
        {
            case TextPart text:
                writer.Write(0);
                writer.WriteArrayHeader(1);
                writer.Write(text.Text);
                break;
            case ThinkingPart thinking:
                writer.Write(1);
                writer.WriteArrayHeader(1);
                writer.Write(thinking.Text);
                break;
            case ToolCallPart call:
                writer.Write(2);
                writer.WriteArrayHeader(3);
                DomainWire.WriteString(ref writer, call.Id);
                DomainWire.WriteString(ref writer, call.ToolName);
                DomainWire.WriteJsonElement(ref writer, call.Args);
                break;
            case FilePart file:
                writer.Write(3);
                writer.WriteArrayHeader(4);
                DomainWire.WriteString(ref writer, file.Path);
                DomainWire.WriteString(ref writer, file.MimeType);
                writer.Write(file.SizeBytes);
                DomainWire.WriteBytes(ref writer, file.Data);
                break;
            default:
                throw new MessagePackSerializationException(
                    $"Unsupported ContentPart subtype {part.GetType().Name}.");
        }
    }

    private static ContentPart ReadContentPart(ref MessagePackReader reader)
    {
        int outer = reader.ReadArrayHeader();
        if (outer != 2)
        {
            throw new MessagePackSerializationException(
                $"ContentPart payload expects 2 fields, found {outer}.");
        }

        int tag = reader.ReadInt32();
        int fieldCount = reader.ReadArrayHeader();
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

    public static void WriteUsage(ref MessagePackWriter writer, Usage value)
    {
        writer.WriteArrayHeader(5);
        writer.Write(value.InputTokens);
        writer.Write(value.OutputTokens);
        DomainWire.WriteNullableInt(ref writer, value.ReasoningTokens);
        DomainWire.WriteNullableInt(ref writer, value.CacheReadTokens);
        DomainWire.WriteNullableInt(ref writer, value.CacheWriteTokens);
    }

    public static Usage ReadUsage(ref MessagePackReader reader)
    {
        int fieldCount = reader.ReadArrayHeader();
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

    private static void WriteToolResultEntry(ref MessagePackWriter writer, ToolResultEntry value)
    {
        writer.WriteArrayHeader(6);
        DomainWire.WriteString(ref writer, value.ToolCallId);
        DomainWire.WriteString(ref writer, value.ToolName);
        DomainWire.WriteString(ref writer, value.Output);
        writer.Write(value.IsError);
        WriteNullableDeferredList(ref writer, value.DeferredContexts);
        WriteNullableToolError(ref writer, value.ErrorInfo);
    }

    private static ToolResultEntry ReadToolResultEntry(ref MessagePackReader reader)
    {
        int fieldCount = reader.ReadArrayHeader();
        if (fieldCount != 6)
        {
            throw new MessagePackSerializationException(
                $"ToolResultEntry payload expects 6 fields, found {fieldCount}.");
        }

        string toolCallId = DomainWire.ReadString(ref reader)!;
        string toolName = DomainWire.ReadString(ref reader)!;
        string output = DomainWire.ReadString(ref reader)!;
        bool isError = reader.ReadBoolean();
        IReadOnlyList<DeferredToolContext>? deferred = ReadNullableDeferredList(ref reader);
        ToolErrorInfo? errorInfo = ReadNullableToolError(ref reader);
        return new ToolResultEntry(toolCallId, toolName, output, isError)
        {
            DeferredContexts = deferred,
            ErrorInfo = errorInfo
        };
    }

    public static void WriteToolResult(ref MessagePackWriter writer, ToolResult value)
    {
        writer.WriteArrayHeader(6);
        DomainWire.WriteString(ref writer, value.Output);
        writer.Write(value.IsError);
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
        writer.Write((int)value.Effect);
    }

    public static ToolResult ReadToolResult(ref MessagePackReader reader)
    {
        int fieldCount = reader.ReadArrayHeader();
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
            int count = reader.ReadArrayHeader();
            var list = new List<FileAttachment>(count);
            for (int i = 0; i < count; i++)
            {
                int attachmentFields = reader.ReadArrayHeader();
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

        IReadOnlyList<DeferredToolContext>? deferred = ReadNullableDeferredList(ref reader);
        ToolErrorInfo? errorInfo = ReadNullableToolError(ref reader);
        var effect = (ToolResultEffect)reader.ReadInt32();
        return new ToolResult(output, isError)
        {
            Attachments = attachments,
            DeferredContexts = deferred,
            ErrorInfo = errorInfo,
            Effect = effect
        };
    }

    private static void WriteNullableDeferredList(
        ref MessagePackWriter writer,
        IReadOnlyList<DeferredToolContext>? value)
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

    private static IReadOnlyList<DeferredToolContext>? ReadNullableDeferredList(ref MessagePackReader reader)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int count = reader.ReadArrayHeader();
        var list = new List<DeferredToolContext>(count);
        for (int i = 0; i < count; i++)
        {
            int fields = reader.ReadArrayHeader();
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
                int metaCount = reader.ReadArrayHeader();
                var metaList = new List<DeferredContextMetadata>(metaCount);
                for (int m = 0; m < metaCount; m++)
                {
                    int metaFields = reader.ReadArrayHeader();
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

    private static void WriteNullableToolError(ref MessagePackWriter writer, ToolErrorInfo? value)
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

    private static ToolErrorInfo? ReadNullableToolError(ref MessagePackReader reader)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        int fields = reader.ReadArrayHeader();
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

    private static void WriteImageAttachment(ref MessagePackWriter writer, ImageAttachment value)
    {
        writer.WriteArrayHeader(5);
        DomainWire.WriteString(ref writer, value.Path);
        DomainWire.WriteString(ref writer, value.MimeType);
        writer.Write(value.Width);
        writer.Write(value.Height);
        DomainWire.WriteBytes(ref writer, value.Data);
    }

    private static ImageAttachment ReadImageAttachment(ref MessagePackReader reader)
    {
        int fields = reader.ReadArrayHeader();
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

    public static void WritePricing(ref MessagePackWriter writer, Pricing value)
    {
        writer.WriteArrayHeader(4);
        DomainWire.WriteDecimal(ref writer, value.InputPerMillion);
        DomainWire.WriteDecimal(ref writer, value.OutputPerMillion);
        DomainWire.WriteNullableDecimal(ref writer, value.CacheReadPerMillion);
        DomainWire.WriteNullableDecimal(ref writer, value.CacheWritePerMillion);
    }

    public static Pricing ReadPricing(ref MessagePackReader reader)
    {
        int fields = reader.ReadArrayHeader();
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
}
