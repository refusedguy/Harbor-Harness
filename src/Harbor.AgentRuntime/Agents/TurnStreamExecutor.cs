using System.Diagnostics;
using System.Text;
using Harbor.Application.Agents.Pipeline;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Microsoft.Extensions.Logging;

namespace Harbor.Application.Agents;

/// <summary>
///     Owns one turn's streaming path: the retried provider stream, bounded
///     reactive context-overflow recovery, per-attempt coalesced updates,
///     malformed tool-call placeholders and the retry partial-reporting state.
/// </summary>
/// <remarks>
///     The turn runner keeps orchestration and persistence; this owner owns the
///     attempt loop and its diagnostics. Shares the loop's logger so log
///     categories stay identical to pre-extraction.
/// </remarks>
internal sealed class TurnStreamExecutor(
    ILogger logger,
    IEventBus eventBus,
    IRetryPolicy retryPolicy,
    CompactionBehavior compactionBehavior,
    UpdateFlushPolicy? updateFlushPolicy = null,
    TimeProvider? clock = null)
{
    // C7: bounded retry budget for the LLM streaming call site only.
    // #270: 429s draw from a separate minutes-scale budget (10 attempts from a
    // 5s root, 2-minute single-sleep cap, 5-minute Retry-After clamp) instead of
    // burning the 3-attempt general budget in seconds and dying terminally.
    private static readonly RetryOptions StreamRetryOptions = new(
        MaxAttempts: 3,
        BaseDelay: TimeSpan.FromSeconds(1),
        UseJitter: true,
        MaxRateLimitAttempts: 10,
        RateLimitBaseDelay: TimeSpan.FromSeconds(5),
        MaxRetryAfter: TimeSpan.FromMinutes(5));

    // #1527: the coalescer's flush policy and clock. Null keeps the shipped
    // default — the policy is stated in ONE place (UpdateFlushPolicy.Default)
    // so the numbers in the docs, the tests and the runtime cannot drift.
    private readonly UpdateFlushPolicy _updateFlushPolicy = updateFlushPolicy ?? UpdateFlushPolicy.Default;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    ///     Stream one turn under the retry policy, then apply the bounded
    ///     reactive overflow recovery. Extracted from <see cref="TurnRunner.RunTurnAsync" />
    ///     (#2549); no event or persistence behaviour changed.
    /// </summary>
    internal async Task<TurnStreamAttempt> ExecuteAsync(
        ILlmClient client,
        ModelInfo model,
        ISessionContext session,
        int turn,
        IReadOnlyList<AgentMessage> turnMessages,
        LlmRequest request,
        Func<IReadOnlyList<AgentMessage>, LlmRequest> rebuildRequest,
        ContextObservabilitySnapshot? contextSnapshot,
        int fixedOverheadTokens,
        Activity? activity,
        RunBudgetTracker? budget,
        CancellationToken ct)
    {
        // 6. Stream LLM — wrapped in the retry policy (C7): transient provider
        //    failures (HTTP 429/5xx, network errors, timeouts) restart the
        //    whole stream attempt; fatal failures (auth/quota, caller
        //    cancellation) propagate immediately. Rate limits additionally draw
        //    from the minutes-scale budget honoring server Retry-After (#270).
        //    Each attempt rebuilds its accumulators and re-publishes
        //    MessageStart → MessageUpdate… → MessageEnd for the turn,
        //    mirroring a fresh streaming pass.
        //    #1514: the attempt's verdict is a VALUE. The provider failure
        //    travels back as a failed result carrying the transport
        //    classification, the policy reads that classification to decide
        //    whether another attempt is worth it, and the failure that ends
        //    the turn is handled by the caller as a value.
        AssistantMessage? lastPartial = null;
        int retries = 0;

        async Task<Result<TurnStreamResult, StreamFailure>> StreamTurnAsync(LlmRequest turnRequest)
        {
            Activity.Current?.SetTag("llm.retries", retries);
            return await retryPolicy.ExecuteValueAsync<TurnStreamResult>(
                attemptCt => ConsumeTurnStreamAsync(client, turnRequest, session, model, turn, attemptCt, reportPartial: m => lastPartial = m, budget: budget),
                StreamRetryOptions,
                (streamFailure, attempt) =>
                {
                    retries++;
                    Activity.Current?.SetTag("llm.retries", retries);
                    TurnRunnerLog.TransientStreamFailure(logger, streamFailure.Message, attempt);
                    TurnDiagnostics.EmitProviderRetryDebug(session.Session.Id, model, attempt, streamFailure.Kind);
                },
                ct).ConfigureAwait(false);
        }

        Result<TurnStreamResult, StreamFailure> outcome = await StreamTurnAsync(request).ConfigureAwait(false);

        // #1755 — the reactive branch. A provider that refuses the request
        // because the context window was exceeded is answered with a
        // compaction and a retry of the SAME request from the compacted view.
        // The retry is bounded, and it is granted only when the compaction
        // measurably shrank the surface: a compaction that folded nothing
        // leaves the request exactly as overfull as it was, and retrying it
        // would only pay for the same refusal twice.
        int overflowRetries = 0;
        string? overflowNote = null;
        while (outcome.IsFailure
               && ProviderErrors.IsContextOverflow(outcome.Error.Kind)
               && overflowRetries < CompactionBehavior.MaxOverflowRetries)
        {
            // A cancelled run wins over the recovery: the compaction is an LLM
            // call of its own, and a run the user stopped must not start one.
            if (ct.IsCancellationRequested)
            {
                break;
            }

            overflowRetries++;
            OverflowRecoveryOutcome recovery = await compactionBehavior
                .RecoverFromOverflowAsync(session, turnMessages, model, ct, turn, fixedOverheadTokens)
                .ConfigureAwait(false);

            if (!recovery.SurfaceShrunk)
            {
                overflowNote = recovery.Reason ?? "the compaction did not free the window";
                TurnRunnerLog.OverflowNotRecovered(logger, turn, overflowNote);
                break;
            }

            turnMessages = recovery.TurnMessages;
            request = rebuildRequest(turnMessages);
            if (contextSnapshot is not null)
            {
                contextSnapshot = ContextObservability.WithMessageHistory(
                    contextSnapshot, turnMessages);
                TurnDiagnostics.TagContextObservability(activity, contextSnapshot);
            }
            retries++;
            TurnRunnerLog.OverflowRetrying(logger, turn, overflowRetries, recovery.TokensBefore, recovery.TokensAfter);
            outcome = await StreamTurnAsync(request).ConfigureAwait(false);
        }

        if (outcome.IsFailure
            && ProviderErrors.IsContextOverflow(outcome.Error.Kind)
            && overflowNote is null)
        {
            // The retries ran out and the request still overflowed. Say so —
            // the provider's refusal alone would read as "the harness gave up
            // without trying".
            overflowNote = $"the request still overflowed after {overflowRetries} compaction attempt(s)";
        }

        return new TurnStreamAttempt(outcome, overflowNote, lastPartial);
    }

    /// <summary>
    ///     One complete streaming attempt for a turn: publish
    ///     <see cref="MessageStartEvent" />, consume the provider stream while
    ///     coalescing deltas, synthesize placeholders for malformed tool calls,
    ///     and publish <see cref="MessageEndEvent" />.
    /// </summary>
    /// <remarks>
    ///     Invoked through <see cref="IRetryPolicy" /> (C7). A retry re-runs the
    ///     whole attempt from scratch — fresh accumulators, fresh events — so no
    ///     state from a failed attempt can leak into the retried one. Cancellation
    ///     by the caller is converted into a graceful <see cref="StopReason.Aborted" />
    ///     outcome, exactly as before the extraction.
    ///     On a terminal stream error the flushed-so-far partial (stamped
    ///     <see cref="StopReason.Error" />) is handed to <paramref name="reportPartial" />
    ///     before the failure travels back, so budget exhaustion (#270) can degrade
    ///     with the last attempt's output instead of losing it.
    ///     #1514: the attempt's verdict is a VALUE. A provider failure comes back
    ///     as a failed result carrying the transport classification — the retry
    ///     decision reads that value instead of catching an exception.
    /// </remarks>
    private async Task<Result<TurnStreamResult, StreamFailure>> ConsumeTurnStreamAsync(
        ILlmClient client,
        LlmRequest request,
        ISessionContext session,
        ModelInfo model,
        int turn,
        CancellationToken ct,
        Action<AssistantMessage>? reportPartial = null,
        RunBudgetTracker? budget = null)
    {
        var partial = AssistantMessage.Empty(session.Session.Id, model.Id);
        TurnRunnerLog.MessageStart(logger, turn);
        await eventBus.PublishAsync(new MessageStartEvent(partial), ct).ConfigureAwait(false);

        // Pre-size to typical tool-call count to avoid List resizes.
        var toolCalls = new List<ToolCallPart>(capacity: 4);
        // Tool calls whose streamed args JSON failed to parse (C4) —
        // reported by the coalescer, converted into error tool results
        // below instead of being executed with fabricated empty args.
        var malformedCalls = new List<MalformedToolCall>();
        Usage? finalUsage = null;
        var stopReason = StopReason.Stop;

        using var coalescer = new StreamingCoalescer();

        // #1527: the per-delta MessageUpdateEvent publishes are coalesced into
        // batched updates. The coalescer owns the pending batch; the turn
        // runner flushes it at every boundary (a change of delta kind, a
        // tool-call event, the step finish, a stream error) and once more
        // before MessageEndEvent — the tail guarantee: the last delta of a
        // turn is ALWAYS published, never dropped.
        using var updates = new UpdateCoalescer(eventBus, _updateFlushPolicy, _clock);

        // #1104: the output-size break below stops READING while the
        // provider pump keeps WRITING. The linked source lets this consumer
        // kill its producer on early break; everything past the loop keeps
        // the caller's ct (MessageEnd must publish even on a capped break).
        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            await foreach (var evt in client.StreamAsync(request, streamCts.Token).ConfigureAwait(false))
            {
                // LogTrace is the most frequent log call in the hot path (one per
                // stream event = potentially thousands per turn). Guarding it with
                // IsEnabled avoids the params object?[] array allocation that
                // LogTrace incurs even when trace logging is off.
                if (logger.IsEnabled(LogLevel.Trace))
                {
                    TurnRunnerLog.StreamEvent(logger, evt.GetType().Name);
                }
                switch (evt)
                {
                    case TextDeltaEvent td:
                        // Flush any pending thinking before starting/continuing a text run.
                        partial = MessageFlush.FlushThinking(coalescer, partial);
                        coalescer.AppendTextDelta(td.Delta);
                        // #1527: the delta is BUFFERED, not published — the
                        // coalescer decides when the batch goes out.
                        await updates.AppendTextAsync(td, partial, ct).ConfigureAwait(false);
                        budget?.RecordOutputBytes(Encoding.UTF8.GetByteCount(td.Delta));
                        break;

                    case ThinkingDeltaEvent thd:
                        // Flush any pending text before starting/continuing a thinking run.
                        partial = MessageFlush.FlushText(coalescer, partial);
                        coalescer.AppendThinkingDelta(thd.Delta);
                        // #1527: buffered, like the text delta.
                        await updates.AppendThinkingAsync(thd, partial, ct).ConfigureAwait(false);
                        budget?.RecordOutputBytes(Encoding.UTF8.GetByteCount(thd.Delta));
                        break;

                    case ToolCallStartEvent tcs:
                        // #1527: the pending batch goes out BEFORE the
                        // tool-call event, so the published order is the order
                        // of the deltas.
                        await updates.FlushAsync(ct).ConfigureAwait(false);
                        partial = MessageFlush.FlushAll(coalescer, partial);
                        coalescer.StartToolCall(tcs.Id, tcs.ToolName);
                        await PublishUpdateAsync(evt, partial, ct).ConfigureAwait(false);
                        break;

                    case ToolCallDeltaEvent tcd:
                        if (logger.IsEnabled(LogLevel.Trace))
                        {
                            TurnRunnerLog.ToolCallDelta(logger, tcd.Id, tcd.ArgsDelta);
                        }
                        // #1527: a tool-call fragment is never merged (its id
                        // could belong to another call), but the pending text
                        // batch still goes out first.
                        await updates.FlushAsync(ct).ConfigureAwait(false);
                        coalescer.AppendToolCallDelta(tcd.Id, tcd.ArgsDelta);
                        await PublishUpdateAsync(evt, partial, ct).ConfigureAwait(false);
                        budget?.RecordOutputBytes(Encoding.UTF8.GetByteCount(tcd.ArgsDelta));
                        break;

                    case StepFinishEvent sf:
                    {
                        StepOutcome outcome = await FinalizeStepAsync(sf, coalescer, updates, partial, malformedCalls, ct).ConfigureAwait(false);
                        partial = outcome.Partial;
                        toolCalls.AddRange(outcome.MaterializedCalls);
                        finalUsage = outcome.FinalUsage;
                        stopReason = outcome.StopReason;
                        break;
                    }

                    case ErrorEvent err:
                        // #1527: the pending batch goes out BEFORE the error
                        // path, so the text streamed so far is not lost with
                        // the turn.
                        await updates.FlushAsync(ct).ConfigureAwait(false);
                        // Flush buffered deltas into the partial and report it
                        // before propagating (#270): on budget exhaustion the
                        // turn degrades with this output instead of losing it.
                        // Then discard any per-tool-call pooled StringBuilders
                        // (same as the previous inline early-return out of RunAsync).
                        partial = MessageFlush.FlushAll(coalescer, partial);
                        coalescer.DiscardPendingToolCalls();
                        reportPartial?.Invoke(partial.WithFinish(StopReason.Error, finalUsage ?? new Usage(0, 0)));
                        // #259: transient failures are retried — publishing here
                        // would emit one AgentError per attempt (the same 429
                        // blob N times). Only fatal errors publish immediately,
                        // transient ones publish once when the budget is
                        // exhausted (see the caller), zero on recovery.
                        // #1755: a context overflow is silent here for the same
                        // reason — the turn may yet recover by compacting and
                        // retrying, and an error published for a request that
                        // then succeeds reads as a failure the run did not
                        // have. The turn publishes it when the recovery does
                        // not happen.
                        if (!ProviderErrors.IsTransient(err.Kind)
                            && !ProviderErrors.IsContextOverflow(err.Kind))
                        {
                            await eventBus.PublishAsync(new AgentErrorEvent(err.Message, err.Exception), ct).ConfigureAwait(false);
                        }

                        // #1514: the provider failure is a VALUE. The retry
                        // decision reads its classification instead of catching
                        // an exception, and the caller receives the same message
                        // and details the exception used to carry.
                        return Result.Failure<TurnStreamResult, StreamFailure>(StreamFailure.From(err));
                }

                // #404: the output-size cap is enforced on the delta path —
                // stop pulling the stream instead of buffering the rest of
                // the response. Token/spend fold in after the stream, so only
                // the output axis can newly trip here; the post-stream check
                // reports the limit kind.
                // Absence is a Maybe (#1557) — a struct, so the "no tracker"
                // case is a null Nullable and the "no cap" case is None.
                Maybe<RunLimitKind> deltaHit = budget?.CheckCap() ?? Maybe<RunLimitKind>.None;
                if (deltaHit.HasValue && deltaHit.Value == RunLimitKind.MaxOutputBytes)
                {
                    // #1104: producer dies with the consumer — without this
                    // the fire-and-forget pump keeps pouring the whole
                    // response into the channel after nobody reads it.
                    streamCts.Cancel();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Flush pending buffers so nothing is lost, then discard pooled
            // StringBuilders — cancellation mid-stream would otherwise leak them.
            partial = MessageFlush.FlushAll(coalescer, partial);
            coalescer.DiscardPendingToolCalls();
            partial = partial.WithFinish(StopReason.Aborted, finalUsage ?? new Usage(0, 0));
            // Align the loop state with the aborted finish: previously the
            // stale stopReason/toolCalls from an earlier StepFinish could
            // cause tool execution AFTER cancellation.
            stopReason = StopReason.Aborted;
            toolCalls.Clear();
            malformedCalls.Clear();
        }
        finally
        {
            // #1527 — THE TAIL GUARANTEE. Whatever the flush policy decided,
            // the last delta of the turn is published here, BEFORE the turn's
            // end event: a buffered delta is never dropped, and the end event
            // never overtakes the text it closes. The abort path above lands
            // here too, and so does a stream that threw — a delta the
            // provider already sent is published whether or not the turn
            // finished.
            await updates.FlushAsync(ct).ConfigureAwait(false);
        }

        partial = AppendMalformedPlaceholders(partial, malformedCalls);

        TurnRunnerLog.MessageEnd(logger, turn, stopReason);
        await eventBus.PublishAsync(new MessageEndEvent(partial), ct).ConfigureAwait(false);

        return Result.Success<TurnStreamResult, StreamFailure>(
            new TurnStreamResult(partial, toolCalls, malformedCalls, finalUsage, stopReason));
    }

    /// <summary>
    ///     Publish one MessageUpdateEvent for a stream event that is NOT a
    ///     mergeable delta (#1527): a tool-call start, a tool-call fragment,
    ///     the step finish. The pending delta batch is flushed before each of
    ///     them, so the published order stays the order of the stream.
    /// </summary>
    private Task PublishUpdateAsync(LlmEvent evt, AssistantMessage partial, CancellationToken ct) =>
        eventBus.PublishAsync(new MessageUpdateEvent(evt, partial), ct);

    /// <summary>
    ///     Finalize one provider step: flush buffers, materialize accumulated
    ///     tool-call fragments (un-parseable ones are reported via
    ///     <paramref name="malformedCalls" />), stamp usage + stop reason, and
    ///     forward the finish to the bus so status bars can tally tokens.
    /// </summary>
    private async Task<StepOutcome> FinalizeStepAsync(
        StepFinishEvent sf,
        StreamingCoalescer coalescer,
        UpdateCoalescer updates,
        AssistantMessage partial,
        List<MalformedToolCall> malformedCalls,
        CancellationToken ct)
    {
        // #1527: the pending batch goes out BEFORE the step finish — the
        // finish carries the usage, the batch carries the text, and the text
        // must not arrive after the event that closes it.
        await updates.FlushAsync(ct).ConfigureAwait(false);

        partial = MessageFlush.FlushAll(coalescer, partial);

        var materializedCalls = coalescer.MaterializeToolCalls(malformedCalls);
        for (int i = 0; i < materializedCalls.Count; i++)
        {
            partial = partial.AppendToolCall(materializedCalls[i]);
        }

        var stopReason = StopReasonJsonConverter.Parse(sf.FinishReason);
        partial = partial.WithFinish(stopReason, sf.Usage ?? new Usage(0, 0));
        await PublishUpdateAsync(sf, partial, ct).ConfigureAwait(false);
        return new StepOutcome(partial, materializedCalls, sf.Usage, stopReason);
    }

    /// <summary>
    ///     Surface malformed tool calls (C4): keep the assistant message's
    ///     wire shape consistent by appending a placeholder part per call —
    ///     every tool_call must be answered by a tool_result — while the
    ///     error result built by the turn tells the model its args were
    ///     un-parseable.
    /// </summary>
    private AssistantMessage AppendMalformedPlaceholders(AssistantMessage partial, List<MalformedToolCall> malformedCalls)
    {
        for (int i = 0; i < malformedCalls.Count; i++)
        {
            var malformed = malformedCalls[i];
            TurnRunnerLog.MalformedArgs(logger, malformed.Id, malformed.ToolName, malformed.RawArgsTail);
            partial = partial.AppendToolCall(new ToolCallPart(malformed.Id, malformed.ToolName, EmptyJsonArgs()));
        }

        return partial;
    }

    /// <summary>
    ///     Frozen empty-JSON-object element shared by every malformed-call
    ///     placeholder. Same convention as <see cref="StreamingCoalescer" />'s
    ///     zero-delta empty-args element: the backing <see cref="JsonDocument" />
    ///     is never disposed (process-lifetime state), so the element stays
    ///     valid for all consumers; concurrent reads are safe because parsed
    ///     JSON is immutable. Avoids a per-call <c>Parse("{}") + Clone()</c>.
    /// </summary>
    private static readonly JsonElement EmptyMalformedArgsElement = JsonDocument.Parse("{}").RootElement;

    /// <summary>
    ///     Placeholder args for a malformed tool call's assistant-side part.
    ///     The real arguments were un-parseable; the error tool_result carries
    ///     the diagnostics, while this keeps the tool_call ↔ tool_result
    ///     pairing providers require.
    /// </summary>
    private static JsonElement EmptyJsonArgs() => EmptyMalformedArgsElement;

    /// <summary>Per-step finalize result handed back to the stream loop.</summary>
    private sealed record StepOutcome(
        AssistantMessage Partial,
        List<ToolCallPart> MaterializedCalls,
        Usage? FinalUsage,
        StopReason StopReason);
}

/// <summary>
///     The stream verdict plus the two facts the terminal paths need:
///     the recovery note (for the error message) and the last partial a
///     failed attempt produced (for the degraded turn).
/// </summary>
internal sealed record TurnStreamAttempt(
    Result<TurnStreamResult, StreamFailure> Outcome,
    string? OverflowNote,
    AssistantMessage? LastPartial);

/// <summary>
///     Terminal outcome of one streaming attempt (see
///     <see cref="TurnStreamExecutor" />).
/// </summary>
internal sealed record TurnStreamResult(
    AssistantMessage Partial,
    List<ToolCallPart> ToolCalls,
    List<MalformedToolCall> MalformedCalls,
    Usage? FinalUsage,
    StopReason StopReason);
