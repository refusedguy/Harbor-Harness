using System.Text;

namespace Harbor.Application.Sessions;
/// <summary>
///     Converts domain <see cref="AgentMessage" /> instances to LLM-specific <see cref="LlmMessage" /> format.
///     Implements Adapter pattern (GOF).
/// </summary>
/// <remarks>
///     <para>
///         <b>#1748 — the context boundary is where a big tool output is
///         handled.</b> The converter is the single choke point between the
///         domain transcript and the provider request, so it is where the
///         inline budget is applied: an output that does not fit is spilled to
///         a file and reaches the model as a preview plus a locator. The
///         domain message keeps the full text — the session log, the event bus
///         and the TUI still see everything the tool produced.
///     </para>
/// </remarks>
public sealed class MessageConverter
{
    private readonly IToolOutputSpillStore? _spillStore;
    private readonly int _maxInlineChars;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        IReadOnlyList<AgentMessage>,
        HistoryConversionCache> _conversionCaches = new();

    /// <summary>
    ///     Construct a converter.
    /// </summary>
    /// <param name="spillStore">
    ///     The spill area for oversized tool outputs, or <see langword="null" />
    ///     when none is wired — the historical head + marker behaviour.
    /// </param>
    /// <param name="maxInlineChars">
    ///     The inline budget per tool result, in characters.
    /// </param>
    public MessageConverter(
        IToolOutputSpillStore? spillStore = null,
        int maxInlineChars = ToolResultContextTrim.MaxToolResultChars)
    {
        _spillStore = spillStore;
        _maxInlineChars = maxInlineChars;
    }

    /// <summary>
    ///     Convert an ordered list of domain <see cref="AgentMessage" />s to LLM-specific
    ///     <see cref="LlmMessage" />s ready to send to a provider.
    /// </summary>
    /// <param name="messages">The domain messages to convert.</param>
    /// <returns>An ordered list of <see cref="LlmMessage" /> instances.</returns>
    public IReadOnlyList<LlmMessage> ToLlmMessages(IReadOnlyList<AgentMessage> messages)
    {
        if (messages.Count == 0)
        {
            return new List<LlmMessage>(0);
        }

        return ConvertView(messages, out _);
    }

    /// <summary>
    ///     Incremental variant of <see cref="ToLlmMessages" /> for the per-turn
    ///     request path: caches the converted prefix per history instance and
    ///     converts only messages appended since the last call. The returned
    ///     list is a snapshot; the cached prefix messages are shared.
    /// </summary>
    /// <param name="messages">The domain messages to convert.</param>
    /// <returns>An ordered list of <see cref="LlmMessage" /> instances.</returns>
    public IReadOnlyList<LlmMessage> ToLlmMessagesCached(IReadOnlyList<AgentMessage> messages)
    {
        if (messages.Count == 0)
        {
            return Array.Empty<LlmMessage>();
        }

        if (messages is CompactionPolicy.CompactedView view)
        {
            IReadOnlyList<AgentMessage> source = view.Source;
            if (view.RawCount != source.Count)
            {
                return ToLlmMessages(messages);
            }

            HistoryConversionCache cache = _conversionCaches.GetValue(
                source, static _ => new HistoryConversionCache());
            lock (cache.Gate)
            {
                ConversionEntry? entry = cache.Compacted;
                if (entry is not null
                    && entry.SourceCount > 0
                    && entry.SummaryIndex == view.SummaryIndex
                    && entry.KeptStart == view.KeptStart
                    && entry.SourceCount <= source.Count
                    && ReferenceEquals(source[entry.SourceCount - 1], entry.TailRef)
                    && ReferenceEquals(source[view.SummaryIndex], entry.SummaryRef)
                    && ReferenceEquals(source[view.KeptStart], entry.KeptRef))
                {
                    if (entry.SourceCount == source.Count)
                    {
                        return entry.Messages;
                    }

                    if (TryIncremental(source, entry, out ConversionEntry? updated)
                        && updated is not null)
                    {
                        cache.Compacted = updated;
                        return updated.Messages;
                    }
                }

                ConversionEntry fresh = BuildEntry(
                    source, view, view.SummaryIndex, view.KeptStart, source.Count);
                cache.Compacted = fresh;
                return fresh.Messages;
            }
        }

        IReadOnlyList<AgentMessage> raw = messages;
        HistoryConversionCache rawCache = _conversionCaches.GetValue(
            raw, static _ => new HistoryConversionCache());
        lock (rawCache.Gate)
        {
            ConversionEntry? entry = rawCache.Raw;
            if (entry is not null
                && entry.SourceCount > 0
                && entry.SourceCount <= raw.Count
                && ReferenceEquals(raw[entry.SourceCount - 1], entry.TailRef)
                && ReferenceEquals(raw[0], entry.FirstRef))
            {
                if (entry.SourceCount == raw.Count)
                {
                    return entry.Messages;
                }

                if (TryIncremental(raw, entry, out ConversionEntry? updated)
                    && updated is not null)
                {
                    rawCache.Raw = updated;
                    return updated.Messages;
                }
            }

            ConversionEntry fresh = BuildEntry(raw, raw, -1, 0, raw.Count);
            rawCache.Raw = fresh;
            return fresh.Messages;
        }
    }

    private ConversionEntry BuildEntry(
        IReadOnlyList<AgentMessage> source,
        IReadOnlyList<AgentMessage> view,
        int summaryIndex,
        int keptStart,
        int sourceCount)
    {
        List<LlmMessage> messages = ConvertView(view, out ConversionState state);
        return new ConversionEntry(
            sourceCount,
            source[0],
            source[sourceCount - 1],
            summaryIndex,
            keptStart,
            summaryIndex >= 0 ? source[summaryIndex] : null,
            summaryIndex >= 0 ? source[keptStart] : null,
            messages,
            state.AnsweredCallIds,
            state.SeenCallIds,
            state.UnansweredCallIds);
    }

    private List<LlmMessage> ConvertView(IReadOnlyList<AgentMessage> view, out ConversionState state)
    {
        bool hasToolCall = HasToolCall(view, 0, view.Count);
        HashSet<string>? answered = hasToolCall ? new HashSet<string>(StringComparer.Ordinal) : null;
        HashSet<string>? seen = hasToolCall ? new HashSet<string>(StringComparer.Ordinal) : null;
        HashSet<string>? unanswered = hasToolCall ? new HashSet<string>(StringComparer.Ordinal) : null;
        if (hasToolCall)
        {
            var preSeen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < view.Count; i++)
            {
                AgentMessage message = view[i];
                if (message is AssistantMessage assistant)
                {
                    for (int p = 0; p < assistant.Parts.Count; p++)
                    {
                        if (assistant.Parts[p] is ToolCallPart call)
                        {
                            preSeen.Add(call.Id);
                        }
                    }
                }
                else if (message is ToolResultMessage tr)
                {
                    for (int j = 0; j < tr.Results.Count; j++)
                    {
                        string id = tr.Results[j].ToolCallId;
                        if (preSeen.Contains(id))
                        {
                            answered!.Add(id);
                        }
                    }
                }
            }
        }

        int capacity = CountCapacity(view, 0, view.Count, answered);
        var result = new List<LlmMessage>(capacity);
        var visitor = new ToLlmMessagesVisitor(
            result, answered, seen, unanswered, _spillStore, _maxInlineChars);
        for (int i = 0; i < view.Count; i++)
        {
            visitor.Accept(view[i]);
        }

        state = new ConversionState(answered, seen, unanswered);
        return result;
    }

    private bool TryIncremental(
        IReadOnlyList<AgentMessage> source,
        ConversionEntry entry,
        out ConversionEntry? updated)
    {
        updated = null;
        int oldCount = entry.SourceCount;
        int newCount = source.Count;
        if (newCount <= oldCount)
        {
            return false;
        }

        if (entry.UnansweredCallIds is { Count: > 0 } unansweredPrefix)
        {
            for (int i = oldCount; i < newCount; i++)
            {
                if (source[i] is not ToolResultMessage tr)
                {
                    continue;
                }

                for (int j = 0; j < tr.Results.Count; j++)
                {
                    if (unansweredPrefix.Contains(tr.Results[j].ToolCallId))
                    {
                        return false;
                    }
                }
            }
        }

        bool hasNewToolCall = HasToolCall(source, oldCount, newCount - oldCount);
        HashSet<string>? seen = entry.SeenCallIds is null
            ? null
            : new HashSet<string>(entry.SeenCallIds, StringComparer.Ordinal);
        HashSet<string>? answered = entry.AnsweredCallIds is null
            ? null
            : new HashSet<string>(entry.AnsweredCallIds, StringComparer.Ordinal);
        HashSet<string>? unanswered = entry.UnansweredCallIds is null
            ? null
            : new HashSet<string>(entry.UnansweredCallIds, StringComparer.Ordinal);

        if (hasNewToolCall)
        {
            seen ??= new HashSet<string>(StringComparer.Ordinal);
            answered ??= new HashSet<string>(StringComparer.Ordinal);
            unanswered ??= new HashSet<string>(StringComparer.Ordinal);
        }

        HashSet<string>? preSeen = seen is null
            ? null
            : new HashSet<string>(seen, StringComparer.Ordinal);
        for (int i = oldCount; i < newCount; i++)
        {
            AgentMessage message = source[i];
            if (message is AssistantMessage assistant)
            {
                for (int p = 0; p < assistant.Parts.Count; p++)
                {
                    if (assistant.Parts[p] is ToolCallPart call)
                    {
                        preSeen ??= new HashSet<string>(StringComparer.Ordinal);
                        preSeen.Add(call.Id);
                    }
                }
            }
            else if (message is ToolResultMessage tr)
            {
                for (int j = 0; j < tr.Results.Count; j++)
                {
                    string id = tr.Results[j].ToolCallId;
                    if (preSeen is not null && preSeen.Contains(id))
                    {
                        answered ??= new HashSet<string>(StringComparer.Ordinal);
                        answered.Add(id);
                    }
                }
            }
        }

        int capacity = CountCapacity(source, oldCount, newCount - oldCount, answered);
        var result = new List<LlmMessage>(entry.Messages.Count + capacity);
        result.AddRange(entry.Messages);
        var visitor = new ToLlmMessagesVisitor(
            result, answered, seen, unanswered, _spillStore, _maxInlineChars);
        for (int i = oldCount; i < newCount; i++)
        {
            visitor.Accept(source[i]);
        }

        updated = new ConversionEntry(
            newCount,
            entry.FirstRef,
            source[newCount - 1],
            entry.SummaryIndex,
            entry.KeptStart,
            entry.SummaryRef,
            entry.KeptRef,
            result,
            answered,
            seen,
            unanswered);
        return true;
    }

    private static bool HasToolCall(IReadOnlyList<AgentMessage> messages, int start, int count)
    {
        int end = start + count;
        for (int i = start; i < end; i++)
        {
            if (messages[i] is AssistantMessage assistant)
            {
                for (int p = 0; p < assistant.Parts.Count; p++)
                {
                    if (assistant.Parts[p] is ToolCallPart)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static int CountCapacity(
        IReadOnlyList<AgentMessage> messages,
        int start,
        int count,
        HashSet<string>? answeredCallIds)
    {
        int capacity = 0;
        int end = start + count;
        for (int i = start; i < end; i++)
        {
            AgentMessage message = messages[i];
            if (message is ToolResultMessage tr)
            {
                capacity += tr.Results.Count;
            }
            else
            {
                capacity++;
                if (message is AssistantMessage assistant)
                {
                    capacity += CountUnansweredCalls(assistant, answeredCallIds);
                }
            }
        }

        return capacity;
    }

    /// <summary>
    ///     How many of an assistant message's tool calls the history never
    ///     answered (#1751) — the number of results the repair has to add.
    /// </summary>
    /// <param name="assistant">The assistant message to inspect.</param>
    /// <param name="answeredCallIds">The ids that already have a result.</param>
    /// <returns>The count of unanswered tool calls.</returns>
    private static int CountUnansweredCalls(AssistantMessage assistant, HashSet<string>? answeredCallIds)
    {
        int count = 0;
        for (int p = 0; p < assistant.Parts.Count; p++)
        {
            if (assistant.Parts[p] is ToolCallPart call
                && (answeredCallIds is null || !answeredCallIds.Contains(call.Id)))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    ///     Message-level arm of the conversion: the three roles, nothing else.
    ///     Part-level behaviour lives in <see cref="PartsToLlmBlocks" />.
    /// </summary>
    private sealed class ToLlmMessagesVisitor(
        List<LlmMessage> sink,
        HashSet<string>? answeredCallIds,
        HashSet<string>? seenCallIds,
        HashSet<string>? unansweredCallIds,
        IToolOutputSpillStore? spillStore,
        int maxInlineChars)
        : AgentMessageVisitor<ToLlmMessagesVisitor>
    {
        private const string SummaryHandoffPrefix =
            "[Compaction summary: earlier conversation folded into this handoff]\n\n";

        public override ToLlmMessagesVisitor Visit(UserMessage message)
        {
            sink.Add(ConvertUser(message));
            return this;
        }

        public override ToLlmMessagesVisitor Visit(AssistantMessage message)
        {
            if (message.IsSummary)
            {
                sink.Add(ConvertSummary(message));
                return this;
            }

            sink.Add(new LlmAssistantMessage(
                ConvertParts(message.Parts),
                StopReasonToLower(message.StopReason)));
            RecordToolCalls(message);
            // #1751: every tool_use needs a tool_result. A call the history
            // never answered gets one here, so the request stays valid for the
            // provider even when the transcript was cut short — a killed
            // process, a turn that degraded, a session written by an older
            // build. The code tells the model what it may do about it: the
            // outcome is unknown, so a blind retry is not safe.
            AppendUnansweredResults(message);
            return this;
        }

        private void RecordToolCalls(AssistantMessage message)
        {
            if (seenCallIds is null)
            {
                return;
            }

            for (int i = 0; i < message.Parts.Count; i++)
            {
                if (message.Parts[i] is ToolCallPart call)
                {
                    seenCallIds.Add(call.Id);
                }
            }
        }

        /// <summary>
        ///     One synthesized error result per tool call the history never
        ///     answered (#1751).
        /// </summary>
        /// <param name="message">The assistant message that opened the calls.</param>
        private void AppendUnansweredResults(AssistantMessage message)
        {
            for (int i = 0; i < message.Parts.Count; i++)
            {
                if (message.Parts[i] is not ToolCallPart call)
                {
                    continue;
                }

                if (answeredCallIds is not null && answeredCallIds.Contains(call.Id))
                {
                    continue;
                }

                sink.Add(new LlmToolResultMessage(
                    call.Id,
                    call.ToolName,
                    UnresolvedToolCallRepair.OutcomeUnknownText(call.ToolName),
                    true));
                unansweredCallIds?.Add(call.Id);
            }
        }

        public override ToLlmMessagesVisitor Visit(ToolResultMessage message)
        {
            var results = message.Results;
            for (int j = 0; j < results.Count; j++)
            {
                var r = results[j];
                if (!IsPaired(r.ToolCallId))
                {
                    // An orphan result has no tool_use before it; providers
                    // reject the pair outright, so it is dropped.
                    continue;
                }

                // #235: cap giant payloads before they enter model context.
                // Stores, events and TUI keep the full Output — only the
                // provider-bound copy is trimmed (head kept, tail cut).
                // #1748: the cut is now a SPILL — the full text goes to a file
                // and the model gets a preview plus the locator to read it
                // back. Without a store wired, the historical marker stands.
                // spill_read already pages its own output; trimming it would
                // spill it again to a second file.
                string output = ToolResultContextTrim.IsTrimExempt(r.ToolName)
                    ? r.Output
                    : ToolResultContextTrim.Trim(
                        r.Output,
                        SpillRequest(message.SessionId, r),
                        maxInlineChars);
                sink.Add(new LlmToolResultMessage(
                    r.ToolCallId,
                    r.ToolName,
                    output,
                    r.IsError));
            }

            // #1763: the deferred contexts of this batch, in call order, AFTER
            // every result of the batch. The order is the contract: a context
            // describes what a tool saw, and the model must read it after the
            // result it belongs to — never before, and never between two
            // results (a provider pairs a tool_result with the tool_call that
            // opened it, and a context wedged between two results would break
            // that pairing).
            AppendDeferredContexts(results);

            return this;
        }

        private bool IsPaired(string callId) =>
            seenCallIds is not null && seenCallIds.Contains(callId);

        /// <summary>
        ///     Where this result would be spilled, or <see langword="null" />
        ///     when no store is wired.
        /// </summary>
        /// <param name="sessionId">The session the result belongs to.</param>
        /// <param name="entry">The tool result entry.</param>
        /// <returns>The spill request, or <see langword="null" />.</returns>
        private ToolOutputSpillRequest? SpillRequest(string sessionId, ToolResultEntry entry) =>
            spillStore is null
                ? null
                : new ToolOutputSpillRequest(spillStore, sessionId, entry.ToolCallId);

        /// <summary>
        ///     Append the deferred contexts of one tool-result batch as a
        ///     single user-role message (#1763).
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The message is user-role because that is the only role a
        ///         provider gives a non-assistant turn, and the framing is what
        ///         keeps it from reading as the user's words: every context
        ///         opens with <see cref="DeferredToolContext.Marker" /> and
        ///         names its source.
        ///     </para>
        ///     <para>
        ///         One message for the whole batch, not one per context: the
        ///         contexts are one observation each, and a single turn keeps
        ///         the provider's message sequence as short as it was before
        ///         the feature existed.
        ///     </para>
        /// </remarks>
        /// <param name="results">The batch's result entries, in call order.</param>
        private void AppendDeferredContexts(IReadOnlyList<ToolResultEntry> results)
        {
            var text = new StringBuilder();
            for (int i = 0; i < results.Count; i++)
            {
                if (!IsPaired(results[i].ToolCallId))
                {
                    continue;
                }

                IReadOnlyList<DeferredToolContext>? contexts = results[i].DeferredContexts;
                if (contexts is null)
                {
                    continue;
                }

                for (int j = 0; j < contexts.Count; j++)
                {
                    AppendDeferredContext(text, contexts[j]);
                }
            }

            // Nothing to say: the batch carried no context, so the request
            // keeps exactly the messages it had before the feature existed.
            if (text.Length == 0)
            {
                return;
            }

            sink.Add(LlmUserMessage.Text(text.ToString()));
        }

        /// <summary>
        ///     Append one deferred context to the batch's message (#1763).
        /// </summary>
        /// <param name="text">The message being built.</param>
        /// <param name="context">The context to render.</param>
        private static void AppendDeferredContext(StringBuilder text, DeferredToolContext context)
        {
            text.Append(DeferredToolContext.Marker)
                .Append(" source=")
                .Append(context.Source);

            if (context.Metadata is { Count: > 0 } metadata)
            {
                for (int i = 0; i < metadata.Count; i++)
                {
                    text.Append(' ')
                        .Append(metadata[i].Key)
                        .Append('=')
                        .Append(metadata[i].Value);
                }
            }

            text.Append('\n').Append(context.Content).Append('\n');
        }

        private static LlmUserMessage ConvertSummary(AssistantMessage message)
        {
            string text = ExtractSummaryText(message.Parts);
            return LlmUserMessage.Text(SummaryHandoffPrefix + text);
        }

        private static string ExtractSummaryText(IReadOnlyList<ContentPart> parts)
        {
            if (parts.Count == 1 && parts[0] is TextPart single)
            {
                return single.Text;
            }

            var text = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i] is not TextPart part)
                {
                    continue;
                }

                if (text.Length > 0)
                {
                    text.Append('\n');
                }

                text.Append(part.Text);
            }

            return text.ToString();
        }

        /// <summary>
        ///     Convert a user turn, carrying any attached images (#386) as
        ///     <see cref="LlmImageBlock" />s after the text block. Text-only turns
        ///     keep the single-block shape <see cref="LlmUserMessage.Text" /> produces,
        ///     so every existing provider payload is byte-identical.
        /// </summary>
        private static LlmUserMessage ConvertUser(UserMessage message)
        {
            if (message.Attachments is not { Count: > 0 } attachments)
                return LlmUserMessage.Text(message.Content);

            var blocks = new LlmContentBlock[attachments.Count + 1];
            blocks[0] = new LlmTextBlock(message.Content);
            for (int i = 0; i < attachments.Count; i++)
            {
                ImageAttachment image = attachments[i];
                blocks[i + 1] = new LlmImageBlock(image.MimeType, image.Data);
            }

            return new LlmUserMessage(blocks);
        }

        private static IReadOnlyList<LlmContentBlock> ConvertParts(IReadOnlyList<ContentPart> parts)
        {
            var visitor = new PartsToLlmBlocks(parts.Count);
            visitor.Walk(parts);
            return visitor.Blocks;
        }

        /// <summary>
        ///     Lowercase the <see cref="StopReason" /> enum to the wire form expected by OpenAI-style
        ///     providers ("stop", "length", "tool_use", …). Avoids the boxing allocation of
        ///     <see cref="Enum.ToString" /> + the second allocation of <see cref="string.ToLowerInvariant" />
        ///     on every converted assistant message (hot path: one conversion per LLM message).
        /// </summary>
        private static string StopReasonToLower(StopReason reason) => reason switch
        {
            StopReason.Stop => "stop",
            StopReason.Length => "length",
            StopReason.ToolUse => "tool_use",
            StopReason.ContentFilter => "content_filter",
            StopReason.Error => "error",
            StopReason.Aborted => "aborted",
            _ => reason.ToString().ToLowerInvariant()
        };
    }

    /// <summary>
    ///     Part-level arm of the conversion (#461). Each kind is an explicit,
    ///     compiler-enforced decision — adding a <see cref="ContentPart" />
    ///     subtype turns every missing arm here into a build break.
    /// </summary>
    private sealed class PartsToLlmBlocks(int capacity) : ContentPartVisitor<PartsToLlmBlocks>
    {
        internal List<LlmContentBlock> Blocks { get; } = new(capacity);

        public override PartsToLlmBlocks Visit(TextPart part)
        {
            Blocks.Add(new LlmTextBlock(part.Text));
            return this;
        }

        public override PartsToLlmBlocks Visit(ThinkingPart part)
        {
            Blocks.Add(new LlmThinkingBlock(part.Text));
            return this;
        }

        public override PartsToLlmBlocks Visit(ToolCallPart part)
        {
            Blocks.Add(new LlmToolCallBlock(part.Id, part.ToolName, part.Args));
            return this;
        }

        /// <summary>
        ///     File parts never reach the provider: the wire format carries images
        ///     as <c>LlmImageBlock</c>s hung off a <see cref="UserMessage" />'s
        ///     <c>Attachments</c> (#386), and an assistant-side file has no LLM
        ///     block equivalent. Explicitly a no-op so a future subtype can never
        ///     be mistaken for this one.
        /// </summary>
        public override PartsToLlmBlocks Visit(FilePart part) => this;
    }

    private readonly record struct ConversionState(
        HashSet<string>? AnsweredCallIds,
        HashSet<string>? SeenCallIds,
        HashSet<string>? UnansweredCallIds);

    private sealed record ConversionEntry(
        int SourceCount,
        AgentMessage FirstRef,
        AgentMessage TailRef,
        int SummaryIndex,
        int KeptStart,
        AgentMessage? SummaryRef,
        AgentMessage? KeptRef,
        List<LlmMessage> Messages,
        HashSet<string>? AnsweredCallIds,
        HashSet<string>? SeenCallIds,
        HashSet<string>? UnansweredCallIds);

    private sealed class HistoryConversionCache
    {
        internal readonly object Gate = new();
        internal ConversionEntry? Raw;
        internal ConversionEntry? Compacted;
    }
}
