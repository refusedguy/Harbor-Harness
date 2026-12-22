// Shared source: compiled INTO the OpenAI and OpenAiCompatible provider
// assemblies via <Compile Include> link items (ROP-A ПР.1). One canonical
// chat-completions chunk parser for both the native client and the generic
// adapter, with stable tool-call ids (ROP-A ПР.3).
//
// #171: span-based core — Utf8JsonReader over pooled UTF-8, no JsonDocument
// per chunk. Only property-name and payload strings allocate; dispatch is
// ordinal name compares and unknown subtrees are skipped.

using System.Buffers;
using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Microsoft.Extensions.Logging;

namespace Harbor.Providers.Internal;

/// <summary>
///     Canonical OpenAI chat-completions wire parsing shared by
///     <c>OpenAILlmClient</c> and <c>OpenAiCompatibleLlmClient</c> (ROP-A ПР.2).
///     Tool-call ids are stabilised through a per-stream index→id map so
///     servers that omit <c>id</c> on delta chunks still coalesce Start/Delta
///     events instead of silently losing arguments (ROP-A ПР.3).
/// </summary>
internal static class OpenAiWire
{
    /// <summary>
    ///     Parse one chat-completions chunk from UTF-8 JSON. <paramref name="indexToId" />
    ///     is per-stream state: first seen id wins for a tool-call index, missing
    ///     ids fall back to the map, then to <c>tc{index}</c>.
    ///     Evaluation is eager: the returned list owns every string, so the
    ///     caller's buffer may be returned to the pool immediately.
    ///     Semantics mirror the former DOM walk 1:1 (first choice only,
    ///     string-only content/name/args, tolerant counts).
    ///     #203: pass the stream <paramref name="state" /> (when available) so
    ///     positional id fallbacks are counted instead of silent, and a usage
    ///     object that arrives without a finish reason (e.g. the trailing
    ///     <c>include_usage</c> chunk with empty choices) still delivers its
    ///     token stats via a synthesized step finish instead of being dropped.
    ///     Null state preserves the exact legacy event shapes (used by tests).
    /// </summary>
    public static List<LlmEvent> ParseChatChunk(ReadOnlySpan<byte> utf8Json, Dictionary<int, string> indexToId, ChunkStreamState? state = null)
    {
        // The bare-map overload (tests, direct callers) has no stream state.
        // Wrap the caller's map so the shared emitter still resolves against
        // it; the hot path from TryParseChatChunkLine already passes a state.
        ChunkStreamState emitState = state ?? ChunkStreamState.FromMap(indexToId);

        var events = new List<LlmEvent>(capacity: 2);
        var reader = new Utf8JsonReader(utf8Json, isFinalBlock: true, state: default);

        int depth = 0;
        bool sawRoot = false;
        bool sawChoicesArray = false;
        bool inChoicesArray = false;
        bool choiceDone = false;
        bool inChoice = false;
        bool inDelta = false;
        bool inToolCalls = false;
        bool inUsage = false;
        bool inPromptTokensDetails = false;
        bool inCompletionTokensDetails = false;
        bool inReasoningDetails = false;
        bool inReasoningDetail = false;

        string? finishReason = null;
        bool sawUsageObject = false;
        int promptTokens = 0;
        int completionTokens = 0;
        int? cachedTokens = null;
        int? reasoningTokens = null;

        // Thinking aliases and reasoning_details items within one delta are
        // normalized at the delta boundary so the same chunk is not emitted
        // twice under `reasoning` and `reasoning_content`.
        string? deltaReasoningAlias = null;
        List<string>? deltaDetailThinking = null;
        string? reasoningDetailType = null;
        string? reasoningDetailText = null;
        string? reasoningDetailSummary = null;

        // Per-tool-call buffers, emitted at the tc EndObject (id may precede
        // function in any order on the wire).
        bool inTc = false;
        bool inFunction = false;
        int tcIndex = 0;
        string? tcWireId = null;
        string? tcName = null;
        string? tcArgs = null;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    if (depth == 0)
                    {
                        // Root must be the single top-level object; a root
                        // array/scalar parses as valid JSON but carries no
                        // chunk (DOM parity: empty) — skip it whole.
                        if (!sawRoot && reader.TokenType == JsonTokenType.StartObject)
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

                    if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        // Only a tracked array advances depth; a root-level
                        // (or otherwise unexpected) array skips whole.
                        if (depth >= 1)
                            depth++;
                        else
                            reader.Skip();

                        break;
                    }

                    // StartObject: a tracked scope only in known positions,
                    // otherwise skip the subtree without materializing it.
                    if (inChoicesArray && depth == 2)
                    {
                        depth++;
                        if (!choiceDone)
                        {
                            choiceDone = true;
                            inChoice = true;
                        }
                        else
                        {
                            reader.Skip();
                            depth--;
                        }
                    }
                    else if (inToolCalls && depth == 5)
                    {
                        depth++;
                        inTc = true;
                        inFunction = false;
                        tcIndex = 0;
                        tcWireId = null;
                        tcName = null;
                        tcArgs = null;
                    }
                    else if (inReasoningDetails && depth == 5)
                    {
                        depth++;
                        inReasoningDetail = true;
                        reasoningDetailType = null;
                        reasoningDetailText = null;
                        reasoningDetailSummary = null;
                    }
                    else
                    {
                        reader.Skip();
                    }

                    break;

                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    if (depth == 7 && inFunction)
                    {
                        inFunction = false;
                    }
                    else if (depth == 6 && inTc)
                    {
                        ProviderToolCallEmitter.Emit(events, emitState, tcIndex, tcWireId, tcName, tcArgs);
                        inTc = false;
                    }
                    else if (depth == 6 && inReasoningDetail && reader.TokenType == JsonTokenType.EndObject)
                    {
                        if (reasoningDetailType == "reasoning.summary")
                            AddDetailThinking(ref deltaDetailThinking, reasoningDetailSummary);
                        else if (reasoningDetailType is "reasoning.text" or null)
                            AddDetailThinking(ref deltaDetailThinking, reasoningDetailText ?? reasoningDetailSummary);
                        inReasoningDetail = false;
                    }
                    else if (depth == 5 && inToolCalls && reader.TokenType == JsonTokenType.EndArray)
                    {
                        inToolCalls = false;
                    }
                    else if (depth == 5 && inReasoningDetails && reader.TokenType == JsonTokenType.EndArray)
                    {
                        inReasoningDetails = false;
                    }
                    else if (depth == 4 && inDelta)
                    {
                        EmitDeltaThinking(events, deltaReasoningAlias, deltaDetailThinking);
                        deltaReasoningAlias = null;
                        deltaDetailThinking = null;
                        inDelta = false;
                    }
                    else if (depth == 3 && inChoice)
                    {
                        inChoice = false;
                    }
                    else if (depth == 3 && inPromptTokensDetails)
                    {
                        inPromptTokensDetails = false;
                    }
                    else if (depth == 3 && inCompletionTokensDetails)
                    {
                        inCompletionTokensDetails = false;
                    }
                    else if (depth == 2 && inUsage)
                    {
                        inUsage = false;
                        sawUsageObject = true;
                    }
                    else if (depth == 2 && inChoicesArray && reader.TokenType == JsonTokenType.EndArray)
                    {
                        inChoicesArray = false;
                    }

                    if (depth > 0)
                        depth--;
                    break;

                case JsonTokenType.PropertyName:
                    // Capture the name BEFORE consuming the value: the reader
                    // forgets it afterwards. The name is matched against this
                    // parser's own literal table, so the dispatch costs NO
                    // string: the old path allocated one per property per
                    // chunk, and a chunk is what every token of every answer
                    // arrives as (see Utf8JsonReaderExtensions.PropertyName).
                    string prop = Utf8JsonReaderExtensions.PropertyName(ref reader, MatchChunkProperty(reader.ValueSpan));
                    if (!reader.Read())
                        throw new JsonException("Truncated chunk: property without value.");
                    HandleValue(ref reader, depth, prop,
                        inChoice, inDelta, inTc, inFunction, inUsage, inPromptTokensDetails, inCompletionTokensDetails,
                        inReasoningDetail,
                        events,
                        ref sawChoicesArray, ref inChoicesArray, ref inDelta, ref inToolCalls, ref inFunction, ref inUsage, ref inPromptTokensDetails, ref inCompletionTokensDetails,
                        ref inReasoningDetails, ref inReasoningDetail,
                        ref depth,
                        ref finishReason, ref promptTokens, ref completionTokens, ref cachedTokens, ref reasoningTokens,
                        ref deltaReasoningAlias, ref deltaDetailThinking,
                        ref reasoningDetailType, ref reasoningDetailText, ref reasoningDetailSummary,
                        ref tcIndex, ref tcWireId, ref tcName, ref tcArgs);
                    break;
            }
        }

        if (!sawChoicesArray)
        {
            // No choices array: usage-only chunk (DOM parity).
            if (sawUsageObject)
            {
                events.Add(new StepFinishEvent(0, "stop", BuildUsage(promptTokens, completionTokens, cachedTokens, reasoningTokens)));
                state?.MarkStepFinish("stop", hasUsage: true);
            }

            return events;
        }

        if (finishReason is not null)
        {
            events.Add(new StepFinishEvent(0, finishReason,
                sawUsageObject ? BuildUsage(promptTokens, completionTokens, cachedTokens, reasoningTokens) : null));
            state?.MarkStepFinish(finishReason, sawUsageObject);
        }
        else if (sawUsageObject && state?.UsageDelivered != true)
        {
            // #203 E3: usage arrived without a finish reason — the trailing
            // include_usage chunk (empty choices array) or a compat server
            // that splits usage off the finish chunk. Dropping it loses the
            // turn's token stats silently, so synthesize the step finish.
            // The remembered reason is reused (never a fresh "stop") so a
            // trailing chunk after a tool_calls finish cannot flip the stop
            // reason and skip tool execution; the coalescer already drained,
            // so re-finalizing only stamps usage.
            string reason = state?.LastFinishReason ?? "stop";
            events.Add(new StepFinishEvent(0, reason, BuildUsage(promptTokens, completionTokens, cachedTokens, reasoningTokens)));
            state?.MarkStepFinish(reason, hasUsage: true);
        }
        else if (sawUsageObject)
        {
            // Usage was already delivered earlier this stream — this trailing
            // duplicate carries nothing new. Counted, not re-emitted (#203).
            state?.CountDroppedUsage();
        }

        return events;
    }

    /// <summary>
    ///     The property names this parser dispatches on, matched against the
    ///     raw UTF-8 bytes of the name. The table is EXHAUSTIVE over the
    ///     literals <see cref="HandleValue" /> compares against — a name
    ///     missing from it would stop being dispatched on, which is why the
    ///     parity test pins the whole set.
    /// </summary>
    private static string? MatchChunkProperty(ReadOnlySpan<byte> raw) => raw switch
    {
        // Ordered by how often a chunk carries them, not alphabetically: the
        // chain is walked from the top, and the length check rejects a
        // mismatch before any byte is compared.
        var x when x.SequenceEqual("choices"u8) => "choices",
        var x when x.SequenceEqual("content"u8) => "content",
        var x when x.SequenceEqual("delta"u8) => "delta",
        var x when x.SequenceEqual("id"u8) => "id",
        var x when x.SequenceEqual("index"u8) => "index",
        var x when x.SequenceEqual("finish_reason"u8) => "finish_reason",
        var x when x.SequenceEqual("usage"u8) => "usage",
        var x when x.SequenceEqual("tool_calls"u8) => "tool_calls",
        var x when x.SequenceEqual("function"u8) => "function",
        var x when x.SequenceEqual("name"u8) => "name",
        var x when x.SequenceEqual("arguments"u8) => "arguments",
        var x when x.SequenceEqual("reasoning"u8) => "reasoning",
        var x when x.SequenceEqual("reasoning_content"u8) => "reasoning_content",
        var x when x.SequenceEqual("reasoning_details"u8) => "reasoning_details",
        var x when x.SequenceEqual("prompt_tokens"u8) => "prompt_tokens",
        var x when x.SequenceEqual("completion_tokens"u8) => "completion_tokens",
        var x when x.SequenceEqual("prompt_tokens_details"u8) => "prompt_tokens_details",
        var x when x.SequenceEqual("completion_tokens_details"u8) => "completion_tokens_details",
        var x when x.SequenceEqual("cached_tokens"u8) => "cached_tokens",
        var x when x.SequenceEqual("reasoning_tokens"u8) => "reasoning_tokens",
        var x when x.SequenceEqual("type"u8) => "type",
        var x when x.SequenceEqual("text"u8) => "text",
        var x when x.SequenceEqual("summary"u8) => "summary",
        _ => null
    };

    private static void HandleValue(
        ref Utf8JsonReader reader, int depth, string prop,
        bool inChoice, bool inDelta, bool inTc, bool inFunction, bool inUsage, bool inPromptTokensDetails, bool inCompletionTokensDetails,
        bool inReasoningDetail,
        List<LlmEvent> events,
        ref bool rSawChoicesArray, ref bool rInChoicesArray, ref bool rInDelta, ref bool rInToolCalls, ref bool rInFunction, ref bool rInUsage, ref bool rInPromptTokensDetails, ref bool rInCompletionTokensDetails,
        ref bool rInReasoningDetails, ref bool rInReasoningDetail,
        ref int rDepth,
        ref string? rFinishReason, ref int rPromptTokens, ref int rCompletionTokens, ref int? rCachedTokens, ref int? rReasoningTokens,
        ref string? rDeltaReasoningAlias, ref List<string>? rDeltaDetailThinking,
        ref string? rReasoningDetailType, ref string? rReasoningDetailText, ref string? rReasoningDetailSummary,
        ref int rTcIndex, ref string? rTcWireId, ref string? rTcName, ref string? rTcArgs)
    {
        // Depth-1 root properties.
        if (depth == 1)
        {
            if (prop == "choices")
            {
                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    rSawChoicesArray = true;
                    rInChoicesArray = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else if (prop == "usage")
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

        // Depth-3 choice properties (first choice only).
        if (depth == 3 && inChoice)
        {
            if (prop == "delta")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInDelta = true;
                    rDeltaReasoningAlias = null;
                    rDeltaDetailThinking = null;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else if (prop == "finish_reason")
            {
                // DOM parity: only a string reason counts (null/other → none).
                rFinishReason = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        // Depth-4 delta properties.
        if (depth == 4 && inDelta)
        {
            if (prop == "content")
            {
                string? text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                if (!string.IsNullOrEmpty(text))
                    events.Add(new TextDeltaEvent("0", text!));
            }
            else if (prop is "reasoning" or "reasoning_content")
            {
                string? text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                if (!string.IsNullOrEmpty(text) && rDeltaReasoningAlias is null)
                    rDeltaReasoningAlias = text;
            }
            else if (prop == "reasoning_details")
            {
                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    rInReasoningDetails = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else if (prop == "tool_calls")
            {
                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    rInToolCalls = true;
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

        // Depth-6 reasoning_details item properties.
        if (depth == 6 && inReasoningDetail)
        {
            if (prop == "type")
            {
                rReasoningDetailType = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (prop == "text")
            {
                rReasoningDetailText = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (prop == "summary")
            {
                rReasoningDetailSummary = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        // Depth-6 tool-call properties.
        if (depth == 6 && inTc)
        {
            if (prop == "index")
            {
                rTcIndex = Utf8JsonReaderExtensions.ReadTolerantInt(ref reader);
            }
            else if (prop == "id")
            {
                rTcWireId = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (prop == "function")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInFunction = true;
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

        // Depth-7 function properties.
        if (depth == 7 && inFunction)
        {
            if (prop == "name")
            {
                rTcName = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (prop == "arguments")
            {
                rTcArgs = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else
            {
                Utf8JsonReaderExtensions.SkipContainer(ref reader);
            }

            return;
        }

        // Depth-3 prompt_tokens_details properties.
        if (depth == 3 && inPromptTokensDetails)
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

        // Depth-3 completion_tokens_details properties.
        if (depth == 3 && inCompletionTokensDetails)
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

        // Depth-2 usage properties.
        if (depth == 2 && inUsage)
        {
            if (prop == "prompt_tokens")
            {
                rPromptTokens = Utf8JsonReaderExtensions.ReadTolerantInt(ref reader);
            }
            else if (prop == "completion_tokens")
            {
                rCompletionTokens = Utf8JsonReaderExtensions.ReadTolerantInt(ref reader);
            }
            else if (prop == "reasoning_tokens")
            {
                rReasoningTokens = Utf8JsonReaderExtensions.ReadTolerantNullableInt(ref reader);
            }
            else if (prop == "prompt_tokens_details")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInPromptTokensDetails = true;
                    rDepth++;
                }
                else
                {
                    Utf8JsonReaderExtensions.SkipContainer(ref reader);
                }
            }
            else if (prop == "completion_tokens_details")
            {
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    rInCompletionTokensDetails = true;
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

        Utf8JsonReaderExtensions.SkipContainer(ref reader);
    }

    private static void AddDetailThinking(ref List<string>? details, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        details ??= new List<string>(1);
        details.Add(text!);
    }

    private static void EmitDeltaThinking(List<LlmEvent> events, string? alias, List<string>? details)
    {
        if (alias is not null)
        {
            if (details is not null && details.Count > 0)
            {
                string combined = details.Count == 1 ? details[0] : string.Concat(details);
                if (string.Equals(combined, alias, StringComparison.Ordinal))
                {
                    events.Add(new ThinkingDeltaEvent("0", alias));
                    return;
                }
            }

            events.Add(new ThinkingDeltaEvent("0", alias));
        }

        if (details is null)
            return;
        for (int i = 0; i < details.Count; i++)
        {
            string candidate = details[i];
            if (string.IsNullOrEmpty(candidate) || string.Equals(candidate, alias, StringComparison.Ordinal))
                continue;
            bool duplicate = false;
            for (int j = 0; j < i; j++)
            {
                if (string.Equals(details[j], candidate, StringComparison.Ordinal))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
                events.Add(new ThinkingDeltaEvent("0", candidate));
        }
    }

    private static Usage BuildUsage(int promptTokens, int completionTokens, int? cachedTokens, int? reasoningTokens)
    {
        int billableInput = cachedTokens is > 0
            ? Math.Max(0, promptTokens - cachedTokens.Value)
            : promptTokens;
        return new Usage(billableInput, completionTokens, reasoningTokens, CacheReadTokens: cachedTokens);
    }

    /// <summary>
    ///     Unified malformed-chunk policy (ROP-A ПР.4): a chunk that fails to
    ///     parse is logged, counted and SKIPPED — the stream survives a single
    ///     bad line. Terminal error events are reserved for auth/HTTP/network
    ///     failures; they never fire for wire noise.
    ///     The payload transcodes into a pooled buffer: no intermediate string
    ///     beyond the SSE line the pump already owns, no JsonDocument.
    /// </summary>
    public static IReadOnlyList<LlmEvent> TryParseChatChunkLine(
        string data, ChunkStreamState state, ILogger logger)
    {
        try
        {
            int remapsBefore = state.RemappedToolCalls;
            // #171: single-pass transcode — GetMaxByteCount rent + one
            // GetBytes (was GetByteCount + GetBytes: two passes per delta).
            byte[] rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(data.Length));
            int byteCount;
            try
            {
                byteCount = Encoding.UTF8.GetBytes(data, rented);
                var parsed = ParseChatChunk(rented.AsSpan(0, byteCount), state.IndexToId, state);
                SsePump.WarnOnceOnRemap(state, remapsBefore, logger);
                return parsed;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        catch (Exception ex)
        {
            state.CountMalformed();
            OpenAiWireLog.SkippingMalformedChunk(logger, ex, state.MalformedChunks, data);
            return Array.Empty<LlmEvent>();
        }
    }
}

/// <summary>
///     SG7: BCL <c>[LoggerMessage]</c> delegates for <see cref="OpenAiWire" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class OpenAiWireLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipping malformed chat-completions chunk #{Count}: {Data}")]
    public static partial void SkippingMalformedChunk(ILogger logger, Exception ex, int count, string data);
}
