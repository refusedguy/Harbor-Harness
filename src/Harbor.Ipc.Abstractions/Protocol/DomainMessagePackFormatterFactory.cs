using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using MessagePack;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Registers Harbor's explicit AOT-safe domain formatters with a
///     <see cref="MessagePackFormatterResolver" />. Compose it ahead of the
///     default (or NativeAOT) chain; <see cref="WireCodec" /> does so for the
///     IPC wire options.
/// </summary>
public sealed partial class DomainMessagePackFormatterFactory : MessagePackFormatterFactory
{
    public override object? CreateFormatter<TWriteBuffer, TReadBuffer>(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type == typeof(Session))
            return new SessionMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(SessionMetadata))
            return new SessionMetadataMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(ProviderId))
            return new ProviderIdMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(ToolDescriptor))
            return new ToolDescriptorMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(AgentMessage))
            return new AgentMessageMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(AssistantMessage))
            return new AssistantMessageMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(ToolResultMessage))
            return new ToolResultMessageMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(ToolResult))
            return new ToolResultMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(LlmEvent))
            return new LlmEventMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(ModelInfo))
            return new ModelInfoMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        if (type == typeof(AgentDefinition))
            return new AgentDefinitionMessagePackFormatter<TWriteBuffer, TReadBuffer>();
        return null;
    }
}
