using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>Fields of one wire <see cref="HarborEventInteractionRequested" /> payload.</summary>
internal readonly record struct InteractionRequestFields(
    string SessionId,
    string RequestId,
    int Kind,
    string? Permission,
    string? Pattern,
    string? ArgsJson,
    string[]? AlwaysOptions,
    string? InvocationId,
    int Generation,
    byte[]? QuestionsBytes,
    long? TimeoutMs);

/// <summary>
///     Shared reader for the interaction event field layout used by both the
///     wire DTO codec and the domain event codec.
/// </summary>
internal static class InteractionRequestWire
{
    internal static InteractionRequestFields ReadFields<TReadBuffer>(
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

        return new InteractionRequestFields(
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
}
