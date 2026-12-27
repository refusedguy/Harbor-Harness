using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using System.Collections.Concurrent;
using System.Diagnostics;
using Harbor.Abstractions.Extensions;
using Harbor.Application.Resilience;
using Microsoft.Extensions.Logging;
namespace Harbor.Application.Sessions;
/// <summary>
///     Default compaction service using anchored-summary strategy.
///     Generates a structured Markdown summary of compacted messages.
///     Performance: pooled StringBuilder, index-based cut-point (no List allocations),
///     pooled buffers for serializing intermediate message text.
/// </summary>
/// <remarks>
///     Ф8/A3: an optional <paramref name="secondaryModel" /> reference
///     (<c>"provider/model"</c>) routes the summarization request to a cheap
///     model instead of the primary one. Resolution is lazy and cached per
///     successful pair; ANY resolution failure (provider missing, model not
///     found, catalog fetch failed) falls back to the primary model so a bad
///     secondary config can never break compaction itself. An invalid
///     configured value (unparseable reference) is logged at Warning at
///     construction (#1582) — the feature degrades the same way, but the
///     config typo is visible.
/// </remarks>
public sealed class CompactionService(
    ITokenTracker tokenTracker,
    IProviderRegistry providers,
    ILogger<CompactionService> logger,
    string? secondaryModel = null,
    IRetryPolicy? retryPolicy = null,
    int keepRecentTokens = 20000,
    int tailTurns = 2) : ICompactionService, IContextBudgetCompactionService
{
    private static readonly ActivitySource DebugSource = new("Harbor.Debug");
    private static readonly bool DebugOptIn =
        Environment.GetEnvironmentVariable("HARBOR_DEBUG")?.ToLowerInvariant() is "1" or "true" or "yes" or "on";

    // #1106 (no-retry summary): the summarization stream rides the same retry
    // budget as the main-loop turn stream (TurnStreamExecutor) —
    // general transients on a seconds budget, 429s on a separate minutes-scale
    // budget honoring server Retry-After (#270). Without it any transient 429
    // during summarization fell straight through to destructive truncation,
    // while the main loop would have weathered the same storm.
    private static readonly RetryOptions SummaryRetryOptions = new(
        MaxAttempts: 3,
        BaseDelay: TimeSpan.FromSeconds(1),
        UseJitter: true,
        MaxRateLimitAttempts: 10,
        RateLimitBaseDelay: TimeSpan.FromSeconds(5),
        MaxRetryAfter: TimeSpan.FromMinutes(5));

    /// <summary>
    ///     A successfully resolved secondary (cheap) summarization client+model pair.
    /// </summary>
    private sealed record ResolvedSecondary(ILlmClient Client, ModelInfo Model);

    // Ф8/A3: lazily resolved secondary client; successes are cached for the
    // service lifetime, failures are NOT cached (a transient provider outage
    // must not pin the fallback forever). #2581: the resolution itself is now
    // single-flight, so a burst of first compactions issues one catalog call
    // instead of one per caller, while later calls take a volatile fast path.
    private readonly ModelRef? _secondaryRef = ParseSecondary(secondaryModel, logger);

    /// <summary>
    ///     Parse the configured reference; an invalid value logs the reason at
    ///     Warning and disables the feature. #1582 (ROP corridor, §ROP-001/§ROP-002
    ///     precedent): the old
    ///     <c>parsed.IsSuccess ? parsed.Value : null</c> threw the
    ///     <see cref="ModelRef.TryParse" /> error away — a typo in the
    ///     secondary-model config silently switched fallback summarization off
    ///     with zero signal in logs or diagnostics. The raw invalid value and the
    ///     parse reason now surface via
    ///     <see cref="CompactionServiceLog.SecondaryModelInvalid" />,
    ///     the same observability the resolution path gets from
    ///     <see cref="LogSecondaryFallback" />. Silence stays legitimate only for
    ///     a value that was never configured (null/blank) — feature off, not broken.
    /// </summary>
    private static ModelRef? ParseSecondary(string? value, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        Result<ModelRef> parsed = ModelRef.TryParse(value);
        if (parsed.IsFailure)
        {
            CompactionServiceLog.SecondaryModelInvalid(logger, value, parsed.Error);
            return null;
        }

        return parsed.Value;
    }

    // #2581: a successful resolution is the lifetime cache. A volatile field
    // publishes it to every reader without a lock, so the hot path stays a plain
    // read. The companion task below makes the FIRST resolution single-flight.
    private volatile ResolvedSecondary? _resolvedSecondary;

    // #2581: CompactionService is an AddSingleton, so N simultaneous first
    // compactions used to each call GetModelsAsync for the same secondary model.
    // Interlocked elects one owner of the catalog lookup and every other caller
    // awaits its task. An unresolved attempt clears the field so a transient
    // outage never pins the primary fallback for the service lifetime.
    private Task<ResolvedSecondary?>? _secondaryResolution;

    /// <summary>
    ///     The sessions whose compaction is running RIGHT NOW (#1767).
    /// </summary>
    /// <remarks>
    ///     The in-process half of the compaction lock. The durable half — the
    ///     <c>compaction/start</c> / <c>compaction/end</c> bracket in the
    ///     session log — is written by the compaction behavior around this
    ///     call; this set is what stops TWO compactions of one session from
    ///     running at the same time inside one process.
    /// </remarks>
    /// <para>
    ///     Without it, two compactions would each summarize the same head,
    ///     each count the tokens saved against the same starting state, and
    ///     each append a summary — and the model would meet two summaries and
    ///     a torn history.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<string, byte> _activeCompactions = new();

    /// <summary>
    ///     Resolve the secondary summarization client+model asynchronously, or
    ///     null when no secondary is configured / it cannot be resolved right now.
    /// </summary>
    /// <remarks>
    ///     ROP-B П.22: cache hit short-circuits up front; the miss path is one
    ///     railway (client → catalog → matching model) with memoization as a
    ///     <c>Tap</c> and every failure funneling into a single logged fallback.
    /// </remarks>
    private async Task<ResolvedSecondary?> TryResolveSecondaryAsync(ModelInfo primaryModel, CancellationToken ct)
    {
        if (_secondaryRef is null)
        {
            return null;
        }

        ResolvedSecondary? cached = _resolvedSecondary;
        if (cached is not null)
        {
            return cached;
        }

        // #2581: single-flight the miss path. The winner of the CompareExchange
        // owns the catalog lookup; the others await the very same task instead
        // of starting their own. Before this, a first-use burst produced one
        // GetModelsAsync per caller and a slow catalog delayed all of them.
        Task<ResolvedSecondary?>? pending = Volatile.Read(ref _secondaryResolution);
        if (pending is not null)
        {
            return await pending.ConfigureAwait(false);
        }

        var completion = new TaskCompletionSource<ResolvedSecondary?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ResolvedSecondary?>? winner = Interlocked.CompareExchange(
            ref _secondaryResolution, completion.Task, null);
        if (winner is not null)
        {
            return await winner.ConfigureAwait(false);
        }

        ModelRef secondaryRef = _secondaryRef;
        ResolvedSecondary? resolved;
        try
        {
            Result<ResolvedSecondary> outcome = await providers.GetClient(secondaryRef.ProviderId)
                .Bind(client => client.GetModelsAsync(ct).Bind(models =>
                    MatchById(models, secondaryRef.ModelId)
                        .ToResult($"model '{secondaryRef.ModelId}' is not in provider '{secondaryRef.ProviderId}' catalog")
                        .Map(model => new ResolvedSecondary(client, model))))
                .ConfigureAwait(false);

            resolved = outcome
                .Match(static r => (ResolvedSecondary?)r, _ => LogSecondaryFallback(primaryModel));
        }
        catch (Exception ex)
        {
            // Never leave the waiters hanging on a task whose owner threw.
            // Release them with the same exception and let the next attempt
            // retry, the same way the failure branch below does.
            _ = Interlocked.CompareExchange(ref _secondaryResolution, null, completion.Task);
            completion.TrySetException(ex);
            throw;
        }

        if (resolved is not null)
        {
            // Publish the success before releasing the waiters. A caller that
            // already grabbed the shared task sees the same resolved pair.
            _resolvedSecondary = resolved;
            completion.TrySetResult(resolved);
            return resolved;
        }

        // Unresolved is deliberately NOT cached: a provider that was down at
        // first use must be retried on the next compaction. Clear the task so
        // the next caller can start a fresh resolution, then release this batch.
        _ = Interlocked.CompareExchange(ref _secondaryResolution, null, completion.Task);
        completion.TrySetResult(null);
        return null;
    }

    private Maybe<ModelInfo> MatchById(IReadOnlyList<ModelInfo> models, string modelId)
    {
        for (int i = 0; i < models.Count; i++)
        {
            if (string.Equals(models[i].Id, modelId, StringComparison.Ordinal))
                return models[i];
        }

        return Maybe<ModelInfo>.None;
    }

    /// <summary>Log the fallback once per unresolved attempt and return null.</summary>
    private ResolvedSecondary? LogSecondaryFallback(ModelInfo primaryModel)
    {
        CompactionServiceLog.SecondaryModelUnresolved(logger, _secondaryRef, primaryModel.Id);
        return null;
    }

    private const string SummarizationPrompt =
        "You are creating a summary of the conversation so far to provide context to a teammate who is taking over the task.\n" +
        "\n" +
        "The summary should preserve ALL important information needed to continue the work, including:\n" +
        "- The original goal and current state\n" +
        "- Decisions made and their rationale\n" +
        "- Files read and modified (with paths)\n" +
        "- Commands run and their outcomes\n" +
        "- Errors encountered and how they were resolved\n" +
        "- Outstanding questions or blockers\n" +
        "\n" +
        "Output the summary in this exact Markdown structure:\n" +
        "\n" +
        "## Goal\n" +
        "[What the user is trying to accomplish]\n" +
        "\n" +
        "## Constraints & Preferences\n" +
        "[Any constraints, preferences, or rules discovered]\n" +
        "\n" +
        "## Progress\n" +
        "### Done\n" +
        "- [Completed tasks]\n" +
        "\n" +
        "### In Progress\n" +
        "- [Currently being worked on]\n" +
        "\n" +
        "### Blocked\n" +
        "- [Items blocked, with reason]\n" +
        "\n" +
        "## Key Decisions\n" +
        "- [Decision: rationale]\n" +
        "\n" +
        "## Next Steps\n" +
        "- [Immediate next actions]\n" +
        "\n" +
        "## Critical Context\n" +
        "[Any other information needed to continue]\n" +
        "\n" +
        "## Files\n" +
        "### Read\n" +
        "- `path/to/file`\n" +
        "\n" +
        "### Modified\n" +
        "- `path/to/file` — what was changed\n" +
        "\n" +
        "Rules:\n" +
        "- Keep every section, even when empty (use \"None\" if no content).\n" +
        "- Preserve exact file paths, commands, error strings, identifiers.\n" +
        "- Do not restate system instructions, AGENTS.md content, tool guidelines, or environment details; the next agent receives those separately, so summarize only what is specific to this task.\n" +
        "- Do not mention the summary process or that context was compacted.\n" +
        "- Be concise but complete — every detail matters.";

    /// <summary>
    ///     Output slice reserved for the summary itself. The summarization
    ///     request caps output here (<see cref="BuildSummaryRequest" />), so
    ///     the prompt cap (<see cref="FindPromptStartByBudget" />) subtracts
    ///     the same constant — one source, not two literals that can drift.
    /// </summary>
    private const int SummaryMaxOutputTokens = 8192;

    // Defaults (20000 / 2) are preserved from the former settable properties
    // in the constructor signature above. Values are fixed at construction
    // now, so the read-only public surface cannot be mutated after DI has
    // created the shared singleton (#2215).
    private readonly int _keepRecentTokens = ValidateKeepRecentTokens(keepRecentTokens);
    private readonly int _tailTurns = ValidateTailTurns(tailTurns);

    // Guards used to live in the property setters. They run once at
    // construction now, so the same bad values are still refused (#1101)
    // while the properties become read-only.
    private static int ValidateKeepRecentTokens(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0);
        return value;
    }

    private static int ValidateTailTurns(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return value;
    }

    /// <summary>
    ///     Tail-budget fractions tried in order by <see cref="FindCutPoint" />
    ///     (#2225, opencode <c>SHRINK_STEPS</c>). When the first cut still leaves
    ///     a view the window cannot take, the budget is walked down until the
    ///     compacted history fits — so the reactive overflow path does not have
    ///     to spend a second summarization to free the same window.
    /// </summary>
    private static readonly double[] ShrinkSteps = [1.0, 0.85, 0.7, 0.5, 0.35];

    /// <summary>
    ///     How close to the compaction threshold a history must be before a
    ///     background summary is worth its cost (#2225): the newest 15% of the
    ///     usable window. Well below that a warm-up would be thrown away by the
    ///     next few messages, so it would only bill the provider for nothing.
    /// </summary>
    private const double PrecomputeTriggerShare = 0.85;

    /// <summary>Minimum history a precompute will summarize; shorter ones are cheap to fold synchronously.</summary>
    private const int PrecomputeMinMessages = 8;

    /// <summary>
    ///     Background-warmed summaries, one per session (#2225). Replaced on
    ///     every successful warm-up and consumed (or dropped as stale) by the
    ///     next <see cref="CompactAsync" /> for that session.
    /// </summary>
    private readonly ConcurrentDictionary<string, PrecomputedSummary> _precomputed = new();

    /// <summary>
    ///     In-flight warm-ups, kept SEPARATE from <see cref="_activeCompactions" />:
    ///     a warm-up never writes to the session log, so it must not block a
    ///     foreground (or reactive overflow) compaction from taking THE lock.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _activePrecomputes = new();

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

    /// <summary>
    ///     Target token count for the kept tail when compacting.
    ///     Must be &gt; 0 (mirrors <c>CompactionConfig.Validate</c>).
    /// </summary>
    public int KeepRecentTokens => _keepRecentTokens;

    /// <summary>
    ///     Minimum number of recent turns to keep verbatim after compaction.
    ///     Zero disables the floor (existing test/loop usage); negative is refused.
    /// </summary>
    public int TailTurns => _tailTurns;

    // #472: the history-shaping policy is NOT here any more. TruncateToFit,
    // TruncateToFitStrict and MaterializeCompactedView moved to CompactionPolicy
    // because the two callers that use them — src/Harbor.AgentRuntime/Agents/TurnRunner.cs::BuildTurnRequestAsync and
    // src/Harbor.AgentRuntime/Agents/Pipeline/CompactionBehavior.cs:114 — are not ICompactionService consumers: they reached
    // into this DI-registered implementation for its statics. CompactionBehavior
    // even holds an ICompactionService and still called the static. What remains in
    // this class is the summarization itself, and its rules are graded by
    // CompactionPolicyInvariantTests.

    /// <inheritdoc />
    /// <remarks>
    ///     #1106 (double estimate, divergent reserves): the budget verdict is
    ///     the tracker's O(1) cached decision, not a second O(n) scan past it.
    ///     The previous body ran its own <c>EstimateTokens</c> full-history
    ///     scan here, so a turn that had already asked
    ///     <see cref="ITokenTracker.ShouldCompact" /> paid the estimate twice.
    ///     The reserve that applies is the tracker's alone — this class keeps
    ///     no second threshold, so the two can never diverge again.
    /// </remarks>
    public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model)
    {
        return tokenTracker.ShouldCompact(messages, model);
    }

    /// <inheritdoc />
    public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model, int fixedOverheadTokens) =>
        tokenTracker is TokenTracker tracker
            ? tracker.ShouldCompact(messages, model, fixedOverheadTokens)
            : tokenTracker.ShouldCompact(messages, model);

    /// <summary>
    ///     Whether a background summary is worth warming for this history
    ///     (#2225, opencode <c>PRECOMPUTE_LEAD</c>). Pure and cheap.
    /// </summary>
    public bool ShouldPrecompute(IReadOnlyList<AgentMessage> messages, ModelInfo model) =>
        ShouldPrecompute(messages, model, fixedOverheadTokens: 0);

    /// <summary>Overhead-aware lead-band check for background precompaction.</summary>
    public bool ShouldPrecompute(IReadOnlyList<AgentMessage> messages, ModelInfo model, int fixedOverheadTokens)
    {
        // Only warm a summary in the lead band: below it the next few messages
        // would invalidate the cache before it could ever be used, and at or
        // above the threshold the preventive pass summarizes synchronously.
        int threshold = HistoryThreshold(model, fixedOverheadTokens);
        bool overThreshold = fixedOverheadTokens > 0
            ? ShouldCompact(messages, model, fixedOverheadTokens)
            : tokenTracker.ShouldCompact(messages, model);
        if (messages.Count < PrecomputeMinMessages || overThreshold)
        {
            return false;
        }

        if (threshold <= 0)
        {
            return false;
        }

        int estimated = EstimateCached(messages);
        return estimated >= (int)(threshold * PrecomputeTriggerShare) && estimated < threshold;
    }

    private int HistoryThreshold(ModelInfo model, int fixedOverheadTokens)
    {
        if (fixedOverheadTokens <= 0)
        {
            return model.ContextWindow - ReserveTokensFor(model);
        }

        int reserveFloor = tokenTracker is TokenTracker tracker
            ? tracker.ReserveTokens
            : CompactionPolicy.DefaultReserveTokens;
        return ContextObservability.ComputeBudget(model, fixedOverheadTokens, reserveFloor)
            .HistoryBudgetTokens;
    }

    /// <summary>
    ///     The tracker's cached estimate when available, so the lead-band check
    ///     does not walk every character of the history on every turn.
    /// </summary>
    private int EstimateCached(IReadOnlyList<AgentMessage> messages) =>
        tokenTracker is TokenTracker tracker
            ? tracker.GetOrEstimate(messages)
            : EstimateFrom(messages, 0, tokenTracker);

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
        int fixedOverheadTokens = 0)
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

        int threshold = HistoryThreshold(model, fixedOverheadTokens);
        if (threshold <= 0)
        {
            return false;
        }

        int summaryTokens = tokenTracker.EstimateMessage(cached.Result.SummaryMessage);
        int tailTokens = EstimateFrom(messages, tailStart, tokenTracker);
        return summaryTokens + tailTokens <= threshold;
    }

    /// <summary>
    ///     Compute a summary for <paramref name="messages" /> and cache it for
    ///     the next <see cref="CompactAsync" /> of the same session. Never
    ///     throws: a failed warm-up is simply not cached.
    /// </summary>
    public Task<bool> TryPrecomputeAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        CancellationToken ct = default) =>
        TryPrecomputeCoreAsync(sessionId, messages, model, 0, ct);

    /// <summary>Overhead-aware background precompaction warm-up.</summary>
    public Task<bool> TryPrecomputeAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens,
        CancellationToken ct = default) =>
        TryPrecomputeCoreAsync(sessionId, messages, model, fixedOverheadTokens, ct);

    private async Task<bool> TryPrecomputeCoreAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens,
        CancellationToken ct)
    {
        if (!ShouldPrecompute(messages, model, fixedOverheadTokens))
        {
            return false;
        }

        // A warm entry that still covers this history is enough; a stale one
        // must not block a refresh.
        if (_precomputed.TryGetValue(sessionId, out PrecomputedSummary? existing)
            && existing is not null
            && existing.MatchesPrefix(messages)
            && ReusingSummaryFits(messages, existing, model, fixedOverheadTokens))
        {
            return false;
        }

        // Only one warm-up per session at a time. A separate guard from the
        // foreground compaction lock: a warm-up writes nothing to the session
        // log, and must not stop a reactive overflow compaction from running.
        if (!_activePrecomputes.TryAdd(sessionId, 0))
        {
            return false;
        }

        try
        {
            _precomputed.TryRemove(sessionId, out _);
            int tailStart = FindCutPoint(messages, model, KeepRecentTokens, TailTurns, fixedOverheadTokens);
            if (tailStart == 0)
            {
                return false;
            }

            Result<CompactionResult> outcome = await ProviderId.TryCreate(model.ProviderId)
                .Bind(providers.GetClient)
                .Bind(client => BuildCompactionResultAsync(sessionId, messages, model, client, tailStart, ct))
                .ConfigureAwait(false);

            if (outcome.IsFailure)
            {
                return false;
            }

            _precomputed[sessionId] = new PrecomputedSummary(
                messages.Count, messages[0], messages[^1], outcome.Value);
            CompactionServiceLog.SummaryPrecomputed(logger, sessionId);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            CompactionServiceLog.PrecomputeFailed(logger, ex, sessionId);
            return false;
        }
        finally
        {
            _activePrecomputes.TryRemove(sessionId, out _);
        }
    }

    /// <inheritdoc />
    public Task<Result<CompactionResult>> CompactAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        CancellationToken ct = default) =>
        CompactCoreAsync(sessionId, messages, model, 0, ct);

    /// <inheritdoc />
    public Task<Result<CompactionResult>> CompactAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens,
        CancellationToken ct = default) =>
        CompactCoreAsync(sessionId, messages, model, fixedOverheadTokens, ct);

    private async Task<Result<CompactionResult>> CompactCoreAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens,
        CancellationToken ct)
    {
        // #1767: the in-process guard. A second compaction of the SAME
        // session is refused while one is running: two summaries in one
        // history is the defect the lock exists to prevent.
        if (!_activeCompactions.TryAdd(sessionId, 0))
        {
            CompactionServiceLog.CompactionAlreadyRunning(logger, sessionId);
            return Result.Failure<CompactionResult>($"A compaction is already running for session '{sessionId}'.");
        }

        try
        {
            try
            {
                // #2225: a background-warmed summary whose prefix is still
                // intact frees the window without paying for another
                // summarization under pressure. A stale entry is dropped and
                // recomputed.
                if (_precomputed.TryRemove(sessionId, out PrecomputedSummary? cached)
                    && cached is not null
                    && cached.MatchesPrefix(messages)
                    && ReusingSummaryFits(messages, cached, model, fixedOverheadTokens))
                {
                    CompactionServiceLog.PrecomputedSummaryReused(logger, sessionId);
                    return Result.Success(cached.Result);
                }

                // 1. Find cut point (index-based; no List allocations)
                int tailStart = FindCutPoint(
                    messages, model, KeepRecentTokens, TailTurns, fixedOverheadTokens);

                if (tailStart == 0)
                {
                    return Result.Failure<CompactionResult>("No messages to compact.");
                }

                // 2. Build summarization request — name parse → registry lookup ride
                // one Bind chain (ROP-B П.12 pattern); a passthrough ladder here would
                // just re-raise each Error verbatim.
                return await ProviderId.TryCreate(model.ProviderId)
                    .Bind(providers.GetClient)
                    .Bind(client => BuildCompactionResultAsync(sessionId, messages, model, client, tailStart, ct))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                CompactionServiceLog.CompactionExecuteFailed(logger, ex, sessionId);
                return Result.Failure<CompactionResult>($"Compaction failed: {ex.Message}");
            }
        }
        finally
        {
            // The guard is released on EVERY path — success, failure and
            // cancellation — so a failed compaction never leaves the session
            // unable to compact again.
            _activeCompactions.TryRemove(sessionId, out _);
        }
    }

    /// <summary>Secondary-model selection + summarization call + tail splice.</summary>
    private async Task<Result<CompactionResult>> BuildCompactionResultAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        ILlmClient client,
        int tailStart,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        using Activity? debug = StartResultDebug(sessionId);
        int validationRetries = 0;
        try
            {
            (ILlmClient summaryClient, ModelInfo summaryModel) =
                await ResolveSummaryTargetAsync(client, model, ct).ConfigureAwait(false);

            int promptStart = FindPromptStartByBudget(messages, tailStart, summaryModel);
            AssistantMessage? previousSummary = FindPreviousSummary(messages, tailStart, promptStart);
            string prompt = SummarizationPromptBuilder.Build(messages, promptStart, tailStart, previousSummary);
            LlmRequest request = BuildSummaryRequest(summaryModel, prompt);

            // #3391: this is the single gate between a raw summarizer reply and
            // the session's summary anchor. The validator classifies blank/
            // no-content and structurally truncated replies BEFORE any
            // CompactionResult (and therefore any snapshot) is built. A bad
            // reply is retried once so a transient refusal does not engage the
            // sticky truncation fallback; a second refusal still fails closed.
            string summary = string.Empty;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Result<string> summaryOutcome =
                    await CollectSummaryAsync(summaryClient, request, sessionId, ct).ConfigureAwait(false);
                if (summaryOutcome.IsFailure)
                {
                    debug?.SetTag("error", summaryOutcome.Error);
                    return summaryOutcome.ConvertFailure<CompactionResult>();
                }

                string candidate = summaryOutcome.Value;
                CompactionResultKind kind = CompactionResultValidator.Classify(candidate);
                if (!CompactionResultValidator.ShouldRetry(kind))
                {
                    summary = candidate;
                    break;
                }

                if (attempt == 0)
                {
                    validationRetries++;
                    string validationReason = CompactionResultValidator.Describe(kind);
                    EmitRetryDebug(sessionId, "validation", attempt + 1, validationReason);
                    debug?.SetTag("compaction.retries", validationRetries);
                    CompactionServiceLog.SummaryValidationRetry(
                        logger, sessionId, validationReason);
                    continue;
                }

                if (kind == CompactionResultKind.Empty)
                {
                    CompactionServiceLog.EmptySummaryRefused(logger, sessionId);
                    debug?.SetTag("error", "Compaction produced an empty summary.");
                    return Result.Failure<CompactionResult>("Compaction produced an empty summary.");
                }

                string reason = CompactionResultValidator.Describe(kind);
                CompactionServiceLog.TruncatedSummaryRefused(logger, sessionId, reason);
                debug?.SetTag("error", "Compaction refused: " + reason);
                return Result.Failure<CompactionResult>($"Compaction refused: {reason}");
            }

            stopwatch.Stop();

            int summaryTokens = tokenTracker.Estimate(summary);
            int tokensSaved = ComputeTokensSaved(messages, tailStart, summaryTokens);

            // 5. Capture first kept (tail) message id (if any) without allocating a Skip().FirstOrDefault().
            string? summaryFirstKeptId = null;
            if (tailStart < messages.Count)
            {
                summaryFirstKeptId = messages[tailStart].Id;
            }

            var summaryMessage = CreateSummaryMessage(
                Guid.NewGuid().ToString("N"),
                sessionId,
                summary,
                summaryTokens,
                summaryModel.Id,
                summaryFirstKeptId);

            if (debug is not null)
            {
                debug.SetTag("compaction.actual_tokens", summaryTokens);
                debug.SetTag("compaction.savings", tokensSaved);
                debug.SetTag("compaction.pruned_messages", tailStart);
                debug.SetTag("compaction.retries", validationRetries);
            }

            return Result.Success(new CompactionResult(
                summary,
                tailStart,
                tokensSaved,
                stopwatch.Elapsed,
                summaryMessage));
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            // F17: cancellation is not a compaction failure. Treating Esc during
            // summarisation as a generic Exception made the caller flip the
            // session into destructive truncation fallback and report a spurious
            // error — the run is simply ending.
            stopwatch.Stop();
            CompactionServiceLog.CompactionCancelled(logger, ex, sessionId);
            return Result.Failure<CompactionResult>("Compaction cancelled.");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            debug?.SetTag("error", ex.Message);
            CompactionServiceLog.CompactionRunFailed(logger, ex, sessionId);
            return Result.Failure<CompactionResult>($"Compaction failed: {ex.Message}");
        }
    }

    private Activity? StartResultDebug(string sessionId)
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return null;
        Activity? activity = DebugSource.StartActivity("compaction");
        if (activity is null) return null;
        activity.SetTag("session.id", sessionId);
        activity.SetTag("compaction.op", "result");
        return activity;
    }

    private static void EmitRetryDebug(string sessionId, string retryKind, int attempt, string? error)
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return;
        using Activity? activity = DebugSource.StartActivity("compaction");
        if (activity is null) return;
        activity.SetTag("session.id", sessionId);
        activity.SetTag("compaction.op", "retry");
        activity.SetTag("compaction.retry_kind", retryKind);
        activity.SetTag("compaction.attempt", attempt);
        if (error is not null) activity.SetTag("error", error);
    }

    /// <summary>
    ///     Prefer the configured cheap secondary model for the summarization
    ///     call; fall back to the primary client/model when no secondary is
    ///     configured or it cannot be resolved.
    /// </summary>
    private async Task<(ILlmClient Client, ModelInfo Model)> ResolveSummaryTargetAsync(
        ILlmClient client,
        ModelInfo model,
        CancellationToken ct)
    {
        // Ф8/A3: prefer the configured cheap secondary model for the
        // summarization call; fall back to the primary client/model when
        // no secondary is configured or it cannot be resolved.
        var secondary = await TryResolveSecondaryAsync(model, ct).ConfigureAwait(false);
        if (secondary is not null)
            return (secondary.Client, secondary.Model);

        return (client, model);
    }

    /// <summary>Builds the summarization LLM request for the given prompt.</summary>
    /// <remarks>
    ///     #1106 row 6: <see cref="SummaryMaxOutputTokens" /> is the same
    ///     constant <see cref="FindPromptStartByBudget" /> subtracts, so the
    ///     prompt cap and the request agree on the output slice by construction.
    /// </remarks>
    private static LlmRequest BuildSummaryRequest(ModelInfo summaryModel, string prompt)
    {
        // Ф8/A1: the summarization system prompt is a compile-time constant, so the
        // request is a perfect prefix-cache candidate — flag it Ephemeral.
        return LlmRequestBuilder.ForSummary(
            summaryModel.Id,
            prompt,
            SummarizationPrompt,
            SummaryMaxOutputTokens).Build();
    }

    /// <summary>
    ///     Streams the summarization call, collecting full text into a pooled builder.
    ///     Transient provider failures (429/5xx, network blips, timeouts) are
    ///     retried through the injected <see cref="IRetryPolicy" /> on the
    ///     main-loop budget (#1106); fatal failures return immediately.
    ///     A null policy (tests, manual construction) keeps the legacy
    ///     single-attempt behaviour.
    /// </summary>
    private async Task<Result<string>> CollectSummaryAsync(
        ILlmClient summaryClient,
        LlmRequest request,
        string sessionId,
        CancellationToken ct)
    {
        if (retryPolicy is null)
        {
            return await StreamSummaryOnceAsync(summaryClient, request, ct).ConfigureAwait(false);
        }

        try
        {
            return await retryPolicy.ExecuteAsync(
                attemptCt => StreamSummaryOnceAsync(summaryClient, request, attemptCt),
                SummaryRetryOptions,
                (ex, attempt) =>
                {
                    CompactionServiceLog.SummaryTransientRetry(logger, attempt, ex.Message);
                    EmitRetryDebug(sessionId, "transient", attempt, ex.Message);
                },
                ct).ConfigureAwait(false);
        }
        catch (LlmStreamErrorException lex)
        {
            // Transient budget exhausted (fatal kinds never throw — they return
            // Failure from the attempt itself): same failure shape as the
            // single-attempt path, so the caller still falls back to truncation
            // instead of crashing. The exhaustion itself used to be silent; the
            // retry warning alone never said the budget ran out.
            CompactionServiceLog.SummaryRetryExhausted(logger, lex);
            return Result.Failure<string>($"LLM error during compaction: {lex.Message}");
        }
    }

    /// <summary>One summarization streaming attempt: transient error events throw so the retry policy can replay them.</summary>
    private async Task<Result<string>> StreamSummaryOnceAsync(
        ILlmClient summaryClient,
        LlmRequest request,
        CancellationToken ct)
    {
        // 3. Stream LLM (collect full text into pooled StringBuilder)
        using var summaryBuilder = StringBuilderPool.Rent(4096);
        await foreach (var evt in summaryClient.StreamAsync(request, ct).ConfigureAwait(false))
        {
            if (evt is TextDeltaEvent td)
            {
                summaryBuilder.Builder.Append(td.Delta);
            }
            if (evt is StepFinishEvent { Usage: { } usage })
            {
                // Summary spend is real provider spend; record it so session
                // stats and budgets see it.
                tokenTracker.RecordTurnUsage(usage);
            }
            if (evt is ErrorEvent err)
            {
                // Main-loop parity (ROP-A ПР.5): the transport verdict rides on
                // the event — transient kinds throw so IRetryPolicy replays the
                // attempt, fatal kinds fail fast with no retry.
                if (ProviderErrors.IsTransient(err.Kind))
                {
                    throw new LlmStreamErrorException(err);
                }

                return Result.Failure<string>($"LLM error during compaction: {err.Message}");
            }
        }

        return Result.Success(summaryBuilder.ToString());
    }

    /// <summary>
    ///     Tokens saved by replacing the head slice with the summary.
    ///     Iterates the head slice directly without materializing a List.
    /// </summary>
    private int ComputeTokensSaved(IReadOnlyList<AgentMessage> messages, int tailStart, int summaryTokens)
    {
        // 4. Compute tokens saved — iterate head slice directly without materializing a List.
        int headTokens = 0;
        for (int i = 0; i < tailStart; i++)
        {
            headTokens += tokenTracker.EstimateMessage(messages[i]);
        }
        return headTokens - summaryTokens;
    }

    /// <summary>Builds the summary anchor message carrying the compacted history.</summary>
    private static AssistantMessage CreateSummaryMessage(
        string messageId,
        string sessionId,
        string summary,
        int summaryTokens,
        string modelId,
        string? summaryFirstKeptId)
    {
        return new AssistantMessage(
            messageId,
            sessionId,
            DateTimeOffset.UtcNow,
            new[] { new TextPart(summary) },
            StopReason.Stop,
            new Usage(0, summaryTokens),
            modelId,
            IsSummary: true,
            SummaryFirstKeptId: summaryFirstKeptId);
    }

    /// <summary>
    ///     Returns the index at which the tail begins (head = messages[0..tailStart], tail = messages[tailStart..]).
    ///     Returning an index (instead of two List slices) eliminates two List allocations per compaction.
    /// </summary>
    /// <remarks>
    ///     #1755: two rules the reactive overflow recovery depends on. The tail
    ///     budget is capped by what the model's context window can hold — a
    ///     compaction that keeps a tail the window cannot take frees nothing,
    ///     and the retry after an overflow would overflow again. And the cut
    ///     never opens the tail on an orphan tool result, so the request the
    ///     retry sends is a valid transcript.
    /// </remarks>
    private int FindCutPoint(
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int keepRecentTokens,
        int tailTurns,
        int fixedOverheadTokens = 0)
    {
        int overhead = Math.Max(0, fixedOverheadTokens);
        int baseBudget = ClampTailBudget(model, keepRecentTokens, overhead);
        // The compacted view is the summary the service prepends plus the kept
        // tail. Both must fit BELOW the reserve the verdict holds under the
        // window; reserving the summary's full output slice up front keeps the
        // first compaction from re-overfilling the window it is meant to free.
        int effectiveReserve = ReserveTokensFor(model);
        int safeTail;
        if (overhead > 0 && model.ContextWindow <= effectiveReserve)
        {
            int available = model.ContextWindow - model.MaxOutputTokens - overhead;
            int adaptiveReserve = Math.Min(effectiveReserve, Math.Max(0, available) / 2);
            safeTail = available - adaptiveReserve - SummaryMaxOutputTokens;
        }
        else
        {
            safeTail = model.ContextWindow - effectiveReserve - model.MaxOutputTokens
                - SummaryMaxOutputTokens - overhead;
        }

        int tailStart = ComputeCut(messages, baseBudget, tailTurns);
        if (safeTail > 0 && EstimateTail(messages, tailStart) > safeTail)
        {
            // opencode SHRINK_STEPS (#2225): the heuristic tail still looks too
            // big for the window, so walk the budget down through the ladder
            // until the view fits. A view that fits on the first attempt is the
            // whole point — the reactive overflow retry bills a metered
            // provider for the same refusal twice.
            for (int i = 1; i < ShrinkSteps.Length; i++)
            {
                int budget = Math.Max(1, (int)(baseBudget * ShrinkSteps[i]));
                tailStart = ComputeCut(messages, budget, tailTurns);
                if (EstimateTail(messages, tailStart) <= safeTail)
                {
                    break;
                }
            }
        }

        return tailStart;
    }

    /// <summary>Budget cut, tail-turns floor, newest-user pin and orphan skip in one place so the shrink ladder reuses them.</summary>
    private int ComputeCut(IReadOnlyList<AgentMessage> messages, int budget, int tailTurns)
    {
        int tailStart = FindTailStartByBudget(messages, budget);
        tailStart = ApplyTailTurnsMinimum(messages, tailStart, tailTurns);
        tailStart = ApplyNewestUserPin(messages, tailStart, budget);
        return SkipOrphanToolResults(messages, tailStart);
    }

    /// <summary>
    ///     Keeps the newest user request verbatim when it alone exceeds the tail
    ///     budget. Without this, a single oversized request breaks the backward
    ///     walk with <c>tailStart == Count</c> and the whole history folds into
    ///     the summary, replacing the user's words with the model's paraphrase.
    /// </summary>
    private int ApplyNewestUserPin(IReadOnlyList<AgentMessage> messages, int tailStart, int budget)
    {
        int newestUserIndex = -1;
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i] is UserMessage)
            {
                newestUserIndex = i;
                break;
            }
        }

        if (newestUserIndex < 0 || tailStart <= newestUserIndex)
        {
            return tailStart;
        }

        if (tokenTracker.EstimateMessage(messages[newestUserIndex]) <= budget)
        {
            return tailStart;
        }

        return newestUserIndex;
    }

    /// <summary>Estimated tokens of the kept tail <c>messages[tailStart..]</c>.</summary>
    private int EstimateTail(IReadOnlyList<AgentMessage> messages, int tailStart) =>
        EstimateFrom(messages, tailStart, tokenTracker);

    /// <summary>Sum of per-message estimates from <paramref name="start" /> on.</summary>
    private static int EstimateFrom(IReadOnlyList<AgentMessage> messages, int start, ITokenTracker tracker)
    {
        int tokens = 0;
        for (int i = start; i < messages.Count; i++)
        {
            tokens += tracker.EstimateMessage(messages[i]);
        }

        return tokens;
    }

    /// <summary>
    ///     The tail budget, capped by the model's usable context (#1755) and
    ///     by the usable-context share policy in <see cref="TailTokenBudget" /> (#3418).
    /// </summary>
    /// <remarks>
    ///     The configured <see cref="KeepRecentTokens" /> is a fixed number,
    ///     but the tail has to FIT the model the request goes to: the 20k
    ///     default overflows a 16k model on its own, and a compaction that
    ///     frees nothing cannot fix an overflow. The cap is the model's usable
    ///     budget — the window minus the reserve and the output slice — so the
    ///     compacted view is smaller than the window by construction.
    /// </remarks>
    /// <param name="model">The model the request goes to.</param>
    /// <param name="keepRecentTokens">The configured tail budget.</param>
    /// <param name="fixedOverheadTokens">Estimated system prompt plus tool-definition tokens.</param>
    /// <returns>The tail budget to compact with.</returns>
    private int ClampTailBudget(ModelInfo model, int keepRecentTokens, int fixedOverheadTokens = 0)
    {
        int overhead = Math.Max(0, fixedOverheadTokens);
        int effectiveReserve = ReserveTokensFor(model);
        int budget;
        if (overhead > 0 && model.ContextWindow <= effectiveReserve)
        {
            int available = model.ContextWindow - model.MaxOutputTokens - overhead;
            int adaptiveReserve = Math.Min(effectiveReserve, Math.Max(0, available) / 2);
            budget = available - adaptiveReserve;
        }
        else
        {
            budget = model.ContextWindow - effectiveReserve - model.MaxOutputTokens - overhead;
        }

        if (budget <= 0)
        {
            // The window is smaller than the reserve — the tracker's own guard
            // refuses to compact such a model at all. Leave the configured
            // budget alone rather than inventing a negative one.
            return keepRecentTokens;
        }

        // #3418: bound the preserved tail by the policy derived from the
        // model's usable context (#2680 F054). A generous configured budget
        // (the 20k default) must not grow the tail past the 2k..8k share the
        // policy reserves, or the summary it displaces starves for context.
        // `budget` is window − reserve − output, so usable adds the output
        // slice the model holds back for its own reply.
        int usableTokens = budget + model.MaxOutputTokens;
        int policyBudget = TailTokenBudget.FromUsableTokens(usableTokens);
        return Math.Min(Math.Min(keepRecentTokens, budget), policyBudget);
    }

    /// <summary>
    ///     The token reserve the tracker's own compaction verdict uses — the
    ///     single source (#1106: two reserves drifted once already). #2225: the
    ///     reserve grows with the window, so it is derived from the model here
    ///     exactly as <see cref="TokenTracker.EffectiveReserveTokens" /> derives
    ///     it for the verdict. A non-<see cref="TokenTracker" /> tracker (a test
    ///     double) gets the same derivation against the configured floor.
    /// </summary>
    private int ReserveTokensFor(ModelInfo model) =>
        CompactionPolicy.EffectiveReserveTokens(tokenTracker, model);

    /// <summary>
    ///     The cut point never opens the kept tail on an orphan tool result
    ///     (#1755).
    /// </summary>
    /// <remarks>
    ///     The tail-turns floor can move the cut BACKWARD, onto a tool result
    ///     whose tool_use is in the pruned head. The kept slice would then
    ///     carry a tool_result with no tool_use before it, and providers reject
    ///     that pair outright — the request the reactive retry sends would be
    ///     refused for a reason that has nothing to do with the context
    ///     window. The cut moves FORWARD past the orphan run instead: the
    ///     results and their calls then both sit in the pruned head, so the
    ///     summary covers the pair and the kept slice stays self-consistent.
    /// </remarks>
    /// <param name="messages">The history being compacted.</param>
    /// <param name="tailStart">The cut point to adjust.</param>
    /// <returns>The adjusted cut point.</returns>
    private static int SkipOrphanToolResults(IReadOnlyList<AgentMessage> messages, int tailStart)
    {
        int count = messages.Count;
        while (tailStart < count && messages[tailStart] is ToolResultMessage)
        {
            tailStart++;
        }

        return tailStart;
    }

    /// <summary>
    ///     Walk backwards accumulating the newest messages until the token
    ///     budget is hit. Never cuts in the middle of a turn
    ///     (tool_call ↔ tool_result pair).
    /// </summary>
    private int FindTailStartByBudget(
        IReadOnlyList<AgentMessage> messages,
        int keepRecentTokens)
    {
        int tailTokens = 0;
        int tailStart = messages.Count;

        for (int i = messages.Count - 1; i >= 0; i--)
        {
            int msgTokens = tokenTracker.EstimateMessage(messages[i]);
            if (tailTokens + msgTokens > keepRecentTokens)
            {
                break;
            }

            // The tool result is KEPT (its tool_call is in the tail too), so
            // its tokens count against the budget — but the cut never lands on
            // it: the tail starts at the call, so the pair stays together.
            tailTokens += msgTokens;

            if (messages[i] is ToolResultMessage)
            {
                continue;
            }

            tailStart = i;
        }

        return tailStart;
    }

    /// <summary>Enforces the tail-turns minimum over a budget-computed cut point.</summary>
    private static int ApplyTailTurnsMinimum(
        IReadOnlyList<AgentMessage> messages,
        int tailStart,
        int tailTurns)
    {
        // Enforce tail_turns minimum
        int minTailStart = messages.Count - tailTurns * 4;
        if (minTailStart < tailStart)
        {
            tailStart = Math.Max(0, minTailStart);
        }

        return tailStart;
    }

    /// <summary>
    ///     First head index that fits the summary call: the prompt pastes the
    ///     head back into a model with <c>ContextWindow</c> input tokens, so an
    ///     uncapped paste re-overfills the very window compaction is freeing
    ///     (#1106 row 6). Walks back from the tail keeping the newest head
    ///     messages inside <c>ContextWindow − output − reserve</c>. A single
    ///     message that alone exceeds the budget is omitted rather than forced
    ///     in, so the summary request cannot overflow a small summary model.
    /// </summary>
    /// <remarks>
    ///     #1106 (divergent reserves): the subtracted reserve is the tracker's
    ///     own <see cref="TokenTracker.ReserveTokens" /> — the same value that
    ///     drives the per-turn <see cref="ShouldCompact" /> verdict. No second
    ///     threshold lives on this class any more, so the two cannot drift.
    /// </remarks>
    private int FindPromptStartByBudget(
        IReadOnlyList<AgentMessage> messages,
        int tailStart,
        ModelInfo summaryModel)
    {
        // Single reserve source: the tracker owns the threshold. CompactionService
        // kept its own (now deleted) copy that drifted from this one; the tracker's
        // is the only one that applies (#1106 divergent reserves).
        int reserveTokens = ReserveTokensFor(summaryModel);
        int budget = summaryModel.ContextWindow - SummaryMaxOutputTokens - reserveTokens;
        int start = tailStart;
        if (budget <= 0)
        {
            return start;
        }

        int promptTokens = 0;
        for (int i = tailStart - 1; i >= 0; i--)
        {
            int msgTokens = tokenTracker.EstimateMessage(messages[i]);
            if (promptTokens + msgTokens > budget)
            {
                break;
            }

            promptTokens += msgTokens;
            start = i;
        }

        return start;
    }

    /// <summary>
    ///     The newest compaction summary in the head when the prompt cap dropped
    ///     it from the rendered slice; null when it is already inside the slice
    ///     or there is no prior summary.
    /// </summary>
    private static AssistantMessage? FindPreviousSummary(
        IReadOnlyList<AgentMessage> messages,
        int tailStart,
        int promptStart)
    {
        for (int i = tailStart - 1; i >= 0; i--)
        {
            if (messages[i] is AssistantMessage { IsSummary: true } summary)
            {
                return i < promptStart ? summary : null;
            }
        }

        return null;
    }

}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for <see cref="CompactionService" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class CompactionServiceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Secondary compaction model '{Secondary}' could not be resolved; falling back to primary model '{Primary}'")]
    public static partial void SecondaryModelUnresolved(ILogger logger, ModelRef? secondary, string primary);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Compaction failed for session {SessionId}")]
    public static partial void CompactionExecuteFailed(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Summarization produced an empty summary for session {SessionId}; refusing to persist an empty anchor")]
    public static partial void EmptySummaryRefused(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Compaction cancelled for session {SessionId}")]
    public static partial void CompactionCancelled(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Compaction failed for session {SessionId}")]
    public static partial void CompactionRunFailed(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Summarization attempt {Attempt} failed transiently ({Message}); retrying")]
    public static partial void SummaryTransientRetry(ILogger logger, int attempt, string message);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Configured secondary compaction model '{Secondary}' is invalid ({Error}); fallback summarization stays on the primary model")]
    public static partial void SecondaryModelInvalid(ILogger logger, string secondary, string error);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "A compaction of session {SessionId} is already running; the second one is refused")]
    public static partial void CompactionAlreadyRunning(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 9, Level = LogLevel.Information, Message = "Background compaction summary warmed for session {SessionId}")]
    public static partial void SummaryPrecomputed(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "Reused the background compaction summary for session {SessionId}")]
    public static partial void PrecomputedSummaryReused(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Background compaction summary for session {SessionId} failed; the next compaction will summarize synchronously")]
    public static partial void PrecomputeFailed(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Transient summarization retry budget exhausted; falling back to truncation")]
    public static partial void SummaryRetryExhausted(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "Compaction summary for session {SessionId} failed validation ({Reason}); refusing to persist a broken anchor")]
    public static partial void TruncatedSummaryRefused(ILogger logger, string sessionId, string reason);

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Compaction summary for session {SessionId} failed validation ({Reason}); retrying once")]
    public static partial void SummaryValidationRetry(ILogger logger, string sessionId, string reason);

}
