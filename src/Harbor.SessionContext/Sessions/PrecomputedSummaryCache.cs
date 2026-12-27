using System.Collections.Concurrent;

namespace Harbor.Application.Sessions;

/// <summary>
///     Owns background-warmed compaction summaries: one entry per session, prefix
///     identity and fit validation, and the per-session in-flight warm-up guard.
/// </summary>
/// <remarks>
///     <para>
///         A warmed summary is reusable only while its prefix is intact — the
///         history still starts and ends on the same message objects at the
///         warmed length — and the compacted view (summary plus kept tail) still
///         fits below the threshold the compaction service supplies. Appends after
///         the warm-up tail keep the entry reusable; a rewritten head or a newer
///         summary in the appended window invalidates it.
///     </para>
///     <para>
///         Consuming a reusable summary removes the entry. The in-flight warm-up
///         guard is separate from the foreground compaction lock because a warm-up
///         never writes to the session log and must not block a foreground (or
///         reactive overflow) compaction.
///     </para>
/// </remarks>
internal sealed class PrecomputedSummaryCache(
    Func<AgentMessage, int> estimateMessage,
    Func<ModelInfo, int, int> historyThreshold)
{
    /// <summary>
    ///     Background-warmed summaries, one per session (#2225). Replaced on
    ///     every successful warm-up and consumed (or dropped as stale) by the
    ///     next <see cref="CompactionService.CompactAsync" /> for that session.
    /// </summary>
    private readonly ConcurrentDictionary<string, PrecomputedSummary> _precomputed = new();

    /// <summary>
    ///     In-flight warm-ups, kept separate from the service's foreground
    ///     compaction lock: a warm-up never writes to the session log, so it must
    ///     not block a foreground (or reactive overflow) compaction from taking
    ///     THE lock.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _activePrecomputes = new();

    /// <summary>
    ///     Whether the session holds a warmed summary whose prefix still matches
    ///     and whose compacted view still fits below the threshold.
    /// </summary>
    internal bool HasReusableSummary(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens)
    {
        return _precomputed.TryGetValue(sessionId, out PrecomputedSummary? existing)
            && existing is not null
            && existing.MatchesPrefix(messages)
            && ReusingSummaryFits(messages, existing, model, fixedOverheadTokens);
    }

    /// <summary>
    ///     Consume the session's warmed summary when it is reusable; stale,
    ///     mismatched or non-fitting entries are dropped either way.
    /// </summary>
    internal CompactionResult? TakeReusableSummary(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens)
    {
        if (_precomputed.TryRemove(sessionId, out PrecomputedSummary? cached)
            && cached is not null
            && cached.MatchesPrefix(messages)
            && ReusingSummaryFits(messages, cached, model, fixedOverheadTokens))
        {
            return cached.Result;
        }

        return null;
    }

    /// <summary>Claim the single in-flight warm-up slot for a session.</summary>
    internal bool TryBeginPrecompute(string sessionId) => _activePrecomputes.TryAdd(sessionId, 0);

    /// <summary>Release the session's in-flight warm-up slot.</summary>
    internal void EndPrecompute(string sessionId) => _activePrecomputes.TryRemove(sessionId, out _);

    /// <summary>Drop any entry for a session before a fresh warm-up starts.</summary>
    internal void Discard(string sessionId) => _precomputed.TryRemove(sessionId, out _);

    /// <summary>Publish a freshly warmed summary for the history shape it covered.</summary>
    internal void Store(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        CompactionResult result)
    {
        _precomputed[sessionId] = new PrecomputedSummary(
            messages.Count, messages[0], messages[^1], result);
    }

    /// <summary>
    ///     Whether a warmed summary can be reused for <paramref name="messages" />:
    ///     the prefix it summarized is unchanged and the resulting compacted view
    ///     still fits below the compaction threshold. Appended turns after the
    ///     warm-up tail stay verbatim after the summary anchor.
    /// </summary>
    private bool ReusingSummaryFits(
        IReadOnlyList<AgentMessage> messages,
        PrecomputedSummary cached,
        ModelInfo model,
        int fixedOverheadTokens)
    {
        int tailStart = cached.Result.PrunedMessageCount;
        if (tailStart < 0 || tailStart > cached.MessageCount || tailStart > messages.Count)
        {
            return false;
        }

        for (int i = cached.MessageCount; i < messages.Count; i++)
        {
            if (messages[i] is AssistantMessage { IsSummary: true })
            {
                return false;
            }
        }

        int threshold = historyThreshold(model, fixedOverheadTokens);
        if (threshold <= 0)
        {
            return false;
        }

        int summaryTokens = estimateMessage(cached.Result.SummaryMessage);
        int tailTokens = 0;
        for (int i = tailStart; i < messages.Count; i++)
        {
            tailTokens += estimateMessage(messages[i]);
        }

        return summaryTokens + tailTokens <= threshold;
    }

    /// <summary>A warmed summary and the prefix shape it was built from.</summary>
    private sealed record PrecomputedSummary(
        int MessageCount,
        AgentMessage FirstRef,
        AgentMessage TailRef,
        CompactionResult Result)
    {
        /// <summary>
        ///     The warmed summary still covers the same prefix when the history
        ///     only grew after the old tail. Appends after the warm-up do not
        ///     invalidate the summary; they are kept verbatim after the anchor.
        /// </summary>
        public bool MatchesPrefix(IReadOnlyList<AgentMessage> messages) =>
            MessageCount > 0
            && messages.Count >= MessageCount
            && ReferenceEquals(messages[0], FirstRef)
            && ReferenceEquals(messages[MessageCount - 1], TailRef);
    }
}
