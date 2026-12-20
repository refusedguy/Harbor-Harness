using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Providers.Internal;
using Microsoft.Extensions.Logging;

namespace Harbor.Providers.OpenAI;

/// <summary>
///     Maps OpenAI Responses-API SSE chunks to <see cref="LlmEvent" />.
///     (Chat Completions chunks are handled by the shared
///     <c>Harbor.Providers.Internal.OpenAiWire</c> helpers.)
///     Extracted from <see cref="OpenAILlmClient" /> (§ROP god-object split).
///     #171: span-based core — Utf8JsonReader over pooled UTF-8, no
///     JsonDocument per chunk. Dispatch is ordinal name compares; only
///     payload strings allocate.
/// </summary>
internal static class OpenAiResponsesMapper
{
    /// <summary>
    ///     Parse one SSE data line and write any emitted events directly into the channel.
    ///     #3748: the transcode/parse/write/count loop lives in the shared
    ///     <see cref="ProviderChunkDecoder" />; this mapper hands over its span
    ///     parser and source-generated log method. A malformed line is logged,
    ///     counted and skipped.
    /// </summary>
    public static Task WriteResponsesEventsAsync(
        string data,
        ChannelWriter<LlmEvent> writer,
        ChunkStreamState state,
        ILogger logger,
        CancellationToken ct,
        Activity? activity = null) =>
        ProviderChunkDecoder.DecodeAsync(
            data, writer, state, logger, ct,
            MapResponsesChunk, OpenAiResponsesMapperLog.FailedToParseChunk, activity);

    /// <summary>
    ///     Map one Responses-API SSE chunk from UTF-8 JSON. Fields buffer
    ///     across the single pass and emit at the end, so property order on
    ///     the wire never matters. Unknown chunk types yield no events.
    ///     Tolerance deltas vs the DOM walk (all strictly looser, never
    ///     stricter): a non-string delta is ignored instead of failing the
    ///     chunk; a missing/non-integer output_index falls back to "0".
    ///     #203 E5: pass the stream <paramref name="state" /> (when available)
    ///     so function-call argument deltas resolve the call id recorded at
    ///     <c>output_item.added</c> — without it deltas are keyed by the bare
    ///     output index while the start carries the wire call id, and the
    ///     coalescer drops the args. Null state preserves the exact legacy
    ///     shapes (used by tests).
    /// </summary>
    internal static List<LlmEvent> MapResponsesChunk(ReadOnlySpan<byte> utf8Json, ChunkStreamState? state = null)
    {
        var events = new List<LlmEvent>(capacity: 2);
        var reader = new Utf8JsonReader(utf8Json, isFinalBlock: true, state: default);

        int depth = 0;
        bool sawRoot = false;
        ResponsesChunkKind kind = ResponsesChunkKind.Unknown;
        bool inItem = false;
        bool inResponse = false;
        bool inUsage = false;
        bool inReasoningDetails = false;
        bool inInputTokensDetails = false;

        string? deltaText = null;
        int outputIndex = 0;
        bool sawOutputIndex = false;
        string? itemType = null;
        string? callId = null;
        string? itemName = null;
        int inputTokens = 0;
        int outputTokens = 0;
        int? reasoningTokens = null;
        int? cachedTokens = null;
        bool sawUsageObject = false;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    if (depth == 0)
                    {
                        // Single top-level object only (DOM parity) — skip
                        // anything else whole.
                        if (!sawRoot)
                        {
                            depth = 1;
                            sawRoot = true;
                        }
                        else
                        {
                            reader.Skip();
                        }

                        break;
                    }

                    if (depth == 1)
                    {
                        depth = 2;
                        break;
                    }

                    reader.Skip();
                    break;

                case JsonTokenType.StartArray:
                    if (depth <= 1)
                    {
                        depth++;
                        break;
                    }

                    reader.Skip();
                    break;

                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    if (depth == 4 && inReasoningDetails)
                    {
                        inReasoningDetails = false;
                    }
                    else if (depth == 4 && inInputTokensDetails)
                    {
                        inInputTokensDetails = false;
                    }
                    else if (depth == 3 && inUsage)
                    {
                        inUsage = false;
                        sawUsageObject = true;
                    }
                    else if (depth == 2)
                    {
                        inItem = false;
                        inResponse = false;
                    }

                    if (depth > 0)
                        depth--;
                    break;

                case JsonTokenType.PropertyName:
                    // The name is matched against this mapper's own literal
                    // table, so the dispatch costs NO string: the old path
                    // allocated one per property per chunk, and a chunk is
                    // what every token of every answer arrives as (see
                    // Utf8JsonReaderExtensions.PropertyName).
                    string prop = Utf8JsonReaderExtensions.PropertyName(ref reader, MatchChunkProperty(reader.ValueSpan));
                    if (!reader.Read())
                        throw new JsonException("Truncated chunk: property without value.");
                    HandleValue(ref reader, depth, prop, inItem, inResponse, inUsage, inReasoningDetails, inInputTokensDetails,
                        ref kind, ref inItem, ref inResponse, ref inUsage, ref inReasoningDetails, ref inInputTokensDetails, ref depth,
                        ref deltaText, ref outputIndex, ref sawOutputIndex,
                        ref itemType, ref callId, ref itemName,
                        ref inputTokens, ref outputTokens, ref reasoningTokens, ref cachedTokens);
                    break;
            }
        }

        Emit(events, kind, deltaText, outputIndex, sawOutputIndex, itemType, callId, itemName,
            inputTokens, outputTokens, reasoningTokens, cachedTokens, sawUsageObject, state);
        return events;
    }

    private enum ResponsesChunkKind : byte
    {
        Unknown,
        Created,
        OutputTextDelta,
        ReasoningDelta,
        FunctionCallArgumentsDelta,
        OutputItemAdded,
        Completed,
    }

    /// <summary>
    ///     The property names this mapper dispatches on. The table is
    ///     EXHAUSTIVE over the literals <see cref="HandleValue" /> compares
    ///     against — a name missing from it would stop being dispatched on,
    ///     which is why the parity test pins the whole set.
    /// </summary>
    private static string? MatchChunkProperty(ReadOnlySpan<byte> raw) => raw switch
    {
        // Ordered by how often a chunk carries them, not alphabetically.
        var x when x.SequenceEqual("type"u8) => "type",
        var x when x.SequenceEqual("delta"u8) => "delta",
        var x when x.SequenceEqual("item"u8) => "item",
        var x when x.SequenceEqual("response"u8) => "response",
        var x when x.SequenceEqual("output_index"u8) => "output_index",
        var x when x.SequenceEqual("usage"u8) => "usage",
        var x when x.SequenceEqual("name"u8) => "name",
        var x when x.SequenceEqual("call_id"u8) => "call_id",
        var x when x.SequenceEqual("input_tokens"u8) => "input_tokens",
        var x when x.SequenceEqual("output_tokens"u8) => "output_tokens",
        var x when x.SequenceEqual("output_tokens_details"u8) => "output_tokens_details",
        var x when x.SequenceEqual("reasoning_tokens"u8) => "reasoning_tokens",
        var x when x.SequenceEqual("input_tokens_details"u8) => "input_tokens_details",
        var x when x.SequenceEqual("cached_tokens"u8) => "cached_tokens",
        _ => null
    };

    private static void HandleValue(
        ref Utf8JsonReader reader, int depth, string prop, bool inItem, bool inResponse, bool inUsage, bool inReasoningDetails, bool inInputTokensDetails,
        ref ResponsesChunkKind rKind,
        ref bool rInItem, ref bool rInResponse, ref bool rInUsage, ref bool rInReasoningDetails, ref bool rInInputTokensDetails, ref int rDepth,
        ref string? rDeltaText, ref int rOutputIndex, ref bool rSawOutputIndex,
        ref string? rItemType, ref string? rCallId, ref string? rItemName,
        ref int rInputTokens, ref int rOutputTokens, ref int? rReasoningTokens, ref int? rCachedTokens)
    {
        if (depth == 1)
        {
            if (prop == "type")
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    if (reader.ValueTextEquals("response.created"u8))
                        rKind = ResponsesChunkKind.Created;
                    else if (reader.ValueTextEquals("response.output_text.delta"u8))
                        rKind = ResponsesChunkKind.OutputTextDelta;
                    else if (reader.ValueTextEquals("response.reasoning.delta"u8))
                        rKind = ResponsesChunkKind.ReasoningDelta;
                    else if (reader.ValueTextEquals("response.function_call_arguments.delta"u8))
                        rKind = ResponsesChunkKind.FunctionCallArgumentsDelta;
                    else if (reader.ValueTextEquals("response.output_item.added"u8))
                        rKind = ResponsesChunkKind.OutputItemAdded;
                    else if (reader.ValueTextEquals("response.completed"u8))
                        rKind = ResponsesChunkKind.Completed;
                }

                return;
            }

            if (prop == "delta")
            {
                rDeltaText = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                return;
            }

            if (prop == "output_index")
            {
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int oi))
                {
                    rOutputIndex = oi;
                    rSawOutputIndex = true;
                }

                return;
            }

            if (prop == "item")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInItem = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }

                return;
            }

            if (prop == "response")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInResponse = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }

                return;
            }

            Utf8JsonReaderExtensions.SkipContainer(ref reader);
            return;
        }

        if (depth == 2 && inItem)
        {
            if (prop == "type")
            {
                rItemType = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (prop == "call_id")
            {
                rCallId = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (prop == "name")
            {
                rItemName = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        if (depth == 2 && inResponse)
        {
            if (prop == "usage")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInUsage = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        if (depth == 3 && inUsage)
        {
            if (prop == "input_tokens")
            {
                rInputTokens = Utf8JsonReaderExtensions.ReadTolerantInt(ref reader);
            }
            else if (prop == "output_tokens")
            {
                rOutputTokens = Utf8JsonReaderExtensions.ReadTolerantInt(ref reader);
            }
            else if (prop == "output_tokens_details")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInReasoningDetails = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else if (prop == "input_tokens_details")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInInputTokensDetails = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        if (depth == 4 && inReasoningDetails)
        {
            if (prop == "reasoning_tokens")
            {
                rReasoningTokens = Utf8JsonReaderExtensions.ReadTolerantNullableInt(ref reader);
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        if (depth == 4 && inInputTokensDetails)
        {
            if (prop == "cached_tokens")
            {
                rCachedTokens = Utf8JsonReaderExtensions.ReadTolerantNullableInt(ref reader);
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        Utf8JsonReaderExtensions.SkipContainer(ref reader);
    }

    private static Usage BuildUsage(int inputTokens, int outputTokens, int? reasoningTokens, int? cachedTokens)
    {
        int billableInput = cachedTokens is > 0
            ? Math.Max(0, inputTokens - cachedTokens.Value)
            : inputTokens;
        return new Usage(billableInput, outputTokens, reasoningTokens, cachedTokens);
    }

    private static void Emit(
        List<LlmEvent> events, ResponsesChunkKind kind, string? deltaText,
        int outputIndex, bool sawOutputIndex, string? itemType, string? callId, string? itemName,
        int inputTokens, int outputTokens, int? reasoningTokens, int? cachedTokens, bool sawUsageObject,
        ChunkStreamState? state)
    {
        switch (kind)
        {
            case ResponsesChunkKind.Created:
                events.Add(new StepStartEvent(0));
                break;

            case ResponsesChunkKind.OutputTextDelta:
                if (!string.IsNullOrEmpty(deltaText))
                    events.Add(new TextDeltaEvent("0", deltaText!));
                break;

            case ResponsesChunkKind.ReasoningDelta:
                if (!string.IsNullOrEmpty(deltaText))
                    events.Add(new ThinkingDeltaEvent("0", deltaText!));
                break;

            case ResponsesChunkKind.FunctionCallArgumentsDelta:
                if (!string.IsNullOrEmpty(deltaText))
                {
                    // Fallback rules preserved: no wire index -> "0"; stateless
                    // path -> bare index; otherwise the shared resolver prefers
                    // the remembered wire call id and counts bare-index remaps.
                    string id = !sawOutputIndex
                        ? "0"
                        : state is null
                            ? outputIndex.ToString()
                            : state.ResolveToolCallId(outputIndex, positionalPrefix: "");
                    events.Add(new ToolCallDeltaEvent(id, deltaText!));
                }

                break;

            case ResponsesChunkKind.OutputItemAdded:
                if (itemType == "function_call" && !string.IsNullOrEmpty(itemName))
                {
                    events.Add(new ToolCallStartEvent(callId ?? "0", itemName!));
                    // #203 E5: remember output_index→call_id so argument
                    // deltas correlate (else they key on the bare index).
                    if (state is not null && !string.IsNullOrEmpty(callId))
                        state.IndexToId[outputIndex] = callId!;
                }

                break;

            case ResponsesChunkKind.Completed:
                events.Add(new StepFinishEvent(0, "stop",
                    sawUsageObject ? BuildUsage(inputTokens, outputTokens, reasoningTokens, cachedTokens) : null));
                break;

            case ResponsesChunkKind.Unknown:
                break;
        }
    }

}

/// <summary>
///     SG7: BCL <c>[LoggerMessage]</c> delegates for <see cref="OpenAiResponsesMapper" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class OpenAiResponsesMapperLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Failed to parse OpenAI Responses chunk #{Count}: {Data}")]
    public static partial void FailedToParseChunk(ILogger logger, Exception ex, int count, string data);
}
