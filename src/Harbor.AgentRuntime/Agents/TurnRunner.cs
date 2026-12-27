using System.Diagnostics;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Agents.Pipeline;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Harbor.Application.Telemetry;
using Harbor.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Harbor.Application.Agents;

/// <summary>
///     Outcome of one executed turn: the (possibly engaged) truncation fallback
///     to carry into the next turn, whether the run ends after this turn, an
///     optional terminal run failure (provider terminal error — the run
///     fails without turn/agent end events, exactly as before the extraction),
///     and which limit ended the turn when one did.
/// </summary>
/// <remarks>
///     <b>Why <c>Limit</c> exists beside the <c>bool</c>.</b> <c>EndRun</c> is a
///     bool, and a turn that ran out of budget returns <c>EndRun: true</c>
///     identically to a turn that finished the agent's work. The caller then
///     publishes one terminal fact for both, and a run cut off mid-work is
///     reported as a run that did its work. <c>Limit</c> is the reason, and it
///     is null on every non-limit exit — a bool plus a null-by-default reason is
///     cheaper than a stop-state enum and cannot drift into a second truth.
/// </remarks>
internal sealed record TurnStepResult(
    bool TruncationFallback,
    bool EndRun,
    string? RunFailure = null,
    RunLimitKind? Limit = null,
    bool Quiescent = false);

/// <summary>
///     The tool results of one turn plus the windowed loop the execution
///     observed, if any (#2212). The loop is a separate fact: it is detected
///     during execution but acted on only after the turn has closed, so the
///     transcript stays paired before the run ends.
/// </summary>
internal sealed record ToolExecutionOutcome(ToolResultMessage Results, LoopDetection? Loop);

/// <summary>
///     Per-turn execution extracted from <see cref="AgentLoop" /> ([G4]):
///     prompt + request assembly, tool execution, compaction hook,
///     background/steering drains, turn-end events and the end-of-run decision.
///     The loop itself keeps run lifecycle (activity, start/end events,
///     cancellation) and iterates turns. Provider/model resolution lives in
///     <see cref="TurnModelResolver" />, the tool table in
///     <see cref="TurnToolTableCache" />, streaming/retry/overflow recovery in
///     <see cref="TurnStreamExecutor" /> and diagnostic snapshots/tags in
///     <see cref="TurnDiagnostics" />.
/// </summary>
/// <remarks>
///     Shares the loop's logger so log categories stay identical to pre-extraction.
///     <para>
///         <b>#1527:</b> the per-delta <see cref="MessageUpdateEvent" />
///         publishes are coalesced by <see cref="UpdateCoalescer" /> into
///         batched updates, under the <see cref="UpdateFlushPolicy" /> the
///         loop hands down. The batch is flushed before every event that
///         follows it and once more before the turn's end event, so the last
///         delta of a turn is always published and the published order is the
///         order of the deltas.
///     </para>
/// </remarks>
internal sealed class TurnRunner(
    IToolRegistry tools,
    ISystemPromptBuilder promptBuilder,
    MessageConverter messageConverter,
    IEventBus eventBus,
    ILogger logger,
    IMetrics metrics,
    ITokenTracker tokenTracker,
    IToolDispatcher toolDispatcher,
    IMcpRegistry? mcpRegistry,
    CompactionBehavior compactionBehavior,
    SteeringDrainBehavior steering,
    BackgroundDrain backgroundDrain,
    TurnToolTableCache toolTableCache,
    TurnStreamExecutor streamExecutor,
    ICompactionView? compactionView = null,
    // #1735: the skill registry — the one place that decides which skills the
    // model may see and which it may call. Optional so every
    // direct-construction caller keeps compiling unchanged; null keeps the
    // workspace discovery and no policy.
    ISkillRegistry? skillRegistry = null,
    // #2212: hard-stop windowed loop detection. Off by default: the shipped
    // advisory RepeatToolGuard keeps its behaviour and no new event is
    // published until a host opts in. The loop owns the guard per run.
    bool hardStopOnLoop = false)
{
    private readonly bool _hardStopOnLoop = hardStopOnLoop;
    private readonly TurnToolTableCache _toolTableCache = toolTableCache;
    private readonly TurnStreamExecutor _streamExecutor = streamExecutor;

    // #1735: the registry the model-facing catalog comes from. Null keeps the
    // pre-registry behaviour (every discovered skill is offered), which is
    // what a directly-constructed runner gets.
    private readonly ISkillRegistry? _skillRegistry = skillRegistry;

    /// <summary>
    ///     The boundary the durability checkpoint protects, in the words the
    ///     failure carries (#1765). The model request is the point where the
    ///     run's history becomes an answer, and an answer nobody can read
    ///     back is not worth the tokens.
    /// </summary>
    internal const string ModelRequestCheckpointReason = "before the model request";

    // #1612: the history-shaping seam — truncation and the compacted view run
    // through this contract, never through the CompactionPolicy statics directly.
    private readonly ICompactionView _compactionView = compactionView ?? CompactionView.Instance;

    /// <summary>
    ///     Execute one turn: turn-start event → compaction → prompt → LLM stream →
    ///     tool execution → drains → turn-end event → end-of-run decision.
    /// </summary>
    /// <returns>
    ///     The (possibly engaged) truncation fallback for the next turn and
    ///     whether the run ends after this turn.
    /// </returns>
    internal async Task<TurnStepResult> RunTurnAsync(
        ISessionContext session,
        AgentDefinition agent,
        ILlmClient client,
        ModelInfo model,
        int turn,
        bool truncationFallback,
        CancellationToken ct,
        RunBudgetTracker? budget = null,
        // #1756: the repeat guard. Per-run state (the loop owns one instance
        // per run), handed down so the turn can count the calls it executed.
        // Null keeps the guard-free path.
        RepeatToolGuard? repeatGuard = null,
        // #2212: the windowed loop guard. Per-run state, handed down exactly
        // like the repeat guard above. Null keeps the pre-#2212 path.
        LoopDetectionGuard? loopGuard = null)
    {
        using var activity = HarborTelemetry.Source.StartActivity("Turn");
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag("session.id", session.Session.Id);
            activity.SetTag("turn.id", turn);
            activity.SetTag("gen_ai.request.model", model.Id);
        }
        TurnDiagnostics.EmitMemoryDebug(session.Session.Id, turn);

        TurnRunnerLog.TurnStart(logger, turn, agent.Name.Value, agent.Model);
        // #1103: the turn boundary is a fact, not work — it rides None so a
        // cancel landing on the publish cannot throw OCE into the run and read
        // as a provider error. Cancellation is still honored at every await
        // below; only the record of the boundary is unconditional.
        await eventBus.PublishAsync(new TurnStartEvent(turn, session.Session.Id), CancellationToken.None).ConfigureAwait(false);

        TurnRequestPlan plan = await BuildTurnRequestAsync(
            session, agent, model, turn, truncationFallback, activity, ct).ConfigureAwait(false);
        IReadOnlyList<AgentMessage> turnMessages = plan.TurnMessages;
        truncationFallback = plan.TruncationFallback;
        LlmRequest request = plan.Request;

        // #1765: the durability checkpoint before the model request. The
        // request carries everything the run has committed so far: the
        // user's prompt, the previous turn's tool results, a steering
        // message drained at the last boundary. If none of that survives a
        // crash, the answer the model is about to produce is an answer to a
        // history nobody can read back, and the run's own transcript is a
        // fiction. The checkpoint is fail-closed: a failure ends the turn
        // BEFORE the adapter is dispatched.
        //
        // This is also the "before the next agent step" boundary: in Harbor
        // an agent step IS a model request, so the two are one checkpoint.
        // Everything the preceding step committed, including the tool
        // results, is covered by it.
        Result checkpoint = await CheckpointBeforeModelRequestAsync(session, ct).ConfigureAwait(false);
        if (checkpoint.IsFailure)
        {
            // The error is the run's terminal fact: the user has to know the
            // session log is not durable, because that is why the run stopped.
            // Published with None: a terminal record must not depend on the
            // run token.
            await eventBus.PublishAsync(
                new AgentErrorEvent(checkpoint.Error), CancellationToken.None).ConfigureAwait(false);
            TurnDiagnostics.TagTurnError(activity, checkpoint.Error);
            TurnRunnerLog.DurabilityCheckpointFailed(logger, session.Session.Id, checkpoint.Error);
            // No model request was made, so this turn produced no assistant
            // message to close. Still routed through the one terminal path.
            return await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true, RunFailure: checkpoint.Error),
                assistant: null, session, executedResults: null, CancellationToken.None).ConfigureAwait(false);
        }

        // 6. Stream LLM — retry policy + reactive overflow recovery live in
        // TurnStreamExecutor; this method only reads the verdict.
        int fixedOverheadTokens = plan.ContextSnapshot is { } planSnapshot
            ? ContextObservability.FixedOverheadTokens(planSnapshot)
            : 0;
        TurnStreamAttempt attempt = await _streamExecutor.ExecuteAsync(
            client, model, session, turn, turnMessages, request, plan.RebuildRequest,
            plan.ContextSnapshot, fixedOverheadTokens, activity, budget, ct).ConfigureAwait(false);
        Result<TurnStreamResult, StreamFailure> outcome = attempt.Outcome;
        string? overflowNote = attempt.OverflowNote;
        AssistantMessage? lastPartial = attempt.LastPartial;

        if (outcome.IsFailure)
        {
            StreamFailure failure = outcome.Error;
            if (RetryPolicy.IsTransient(failure.Kind))
            {
                // #270: the transient budget (minutes-scale for 429s) is exhausted.
                // Degrade instead of dying terminally: persist whatever streamed
                // before the failure and end the run gracefully, so the session
                // stays resumable and (sub-)callers receive partial output.
                AssistantMessage degraded = lastPartial ?? AssistantMessage.Empty(session.Session.Id, model.Id);
                TurnDiagnostics.TagTurnError(activity, failure.Message);
                TurnRunnerLog.StreamBudgetExhausted(logger, failure.Message, turn, degraded.Parts.Count);
                if (degraded.Parts.Count > 0)
                {
                    await session.AppendMessageAsync(degraded, ct).ConfigureAwait(false);
                    tokenTracker.RecordAppendedMessage(degraded);
                }
                await eventBus.PublishAsync(new MessageEndEvent(degraded), ct).ConfigureAwait(false);
                // #1751/#2549: the degraded turn can carry tool calls the
                // dispatcher never reached. The one terminal path closes them
                // and publishes TurnEnd with the closures before the collapsed
                // error below, keeping message_* → tool_* → turn_end → error.
                TurnStepResult degradedResult = await FinishTurnAsync(
                    new TurnStepResult(truncationFallback, EndRun: true),
                    degraded, session, executedResults: null, ct).ConfigureAwait(false);
                // #259: single collapsed-card error for the exhausted budget —
                // per-attempt publishes are suppressed above, so this is the only
                // AgentErrorEvent for the storm (never N duplicates).
                await eventBus.PublishAsync(new AgentErrorEvent(failure.Message, failure.Details), ct).ConfigureAwait(false);
                return degradedResult;
            }

            // #1755: the context overflow is the one provider failure the turn
            // reports ITSELF — the stream consumer stays silent for it (the
            // turn may yet recover by compacting), so the error is published
            // here, on the path that actually ends the run, with the recovery
            // verdict attached.
            if (ProviderErrors.IsContextOverflow(failure.Kind))
            {
                string message = overflowNote is null
                    ? failure.Message
                    : $"{failure.Message} (context overflow recovery: {overflowNote})";
                TurnDiagnostics.TagTurnError(activity, message);
                await eventBus.PublishAsync(new AgentErrorEvent(message, failure.Details), ct).ConfigureAwait(false);
                // The stream never completed, so there is no persisted
                // assistant message to pair. The terminal path is a no-op here.
                return await FinishTurnAsync(
                    new TurnStepResult(truncationFallback, EndRun: true, RunFailure: message),
                    assistant: null, session, executedResults: null, ct).ConfigureAwait(false);
            }

            // Terminal provider error — same outcome as the pre-extraction
            // inline early-return: fail the run without appending the
            // partial message or publishing turn/agent end events.
            TurnDiagnostics.TagTurnError(activity, failure.Message);
            return await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true, RunFailure: failure.Message),
                assistant: null, session, executedResults: null, ct).ConfigureAwait(false);
        }

        TurnStreamResult streamed = outcome.Value;
        var partial = streamed.Partial;
        var toolCalls = streamed.ToolCalls;
        var malformedCalls = streamed.MalformedCalls;
        Usage? finalUsage = streamed.FinalUsage;
        var stopReason = streamed.StopReason;
        if (activity is not null)
        {
            activity.SetTag("turn.stop_reason", TurnDiagnostics.StopReasonName(stopReason));
            TurnDiagnostics.TagTurnUsage(activity, finalUsage, model);
        }

        await PersistStreamedMessageAsync(session, partial, finalUsage, model).ConfigureAwait(false);

        if (ct.IsCancellationRequested)
        {
            // #1103: the stop landed after the stream; the partial is persisted
            // above. Close the turn and end the run — the loop's cancel path
            // then publishes the Cancelled terminal event, and no tool executes
            // after the stop.
            logger.LogDebug("Turn {Turn} end (cancelled after stream)", turn);
            // #1751/#2549: the partial is already persisted; the terminal path
            // closes any tool call the dispatcher never reached and publishes
            // TurnEnd with None, exactly as before.
            return await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true),
                partial, session, executedResults: null, CancellationToken.None).ConfigureAwait(false);
        }

        if (budget is not null)
        {
            // #404: fold the turn into the run's budget ledger. Reported
            // usage prices into the tariff; a turn the provider did not
            // meter falls back to the heuristic — recorded under
            // LocalEstimate, never into the billed figure, and computed
            // only when usage is absent, so a metered turn pays no
            // estimate cost on top of the usage it already reported.
            int estimate = finalUsage is null ? tokenTracker.EstimateMessage(partial) : 0;
            budget.CompleteRequest(finalUsage, model.Pricing, estimate);
        }

        // 7. Turn-end decision. A run ends when the turn produced no
        // tool activity, or the stream was aborted mid-flight (never
        // execute tools for a cancelled run).
        TurnRunnerLog.TurnStats(logger, turn, toolCalls.Count, malformedCalls.Count, stopReason);
        if ((toolCalls.Count == 0 && malformedCalls.Count == 0) || stopReason == StopReason.Aborted)
        {
            TurnRunnerLog.TurnEndNoToolCalls(logger, turn);
            // #404: a capped text-only turn is a limit stop, not a finish
            // (the #403 shape on the budget axis). Cancel still wins: an
            // aborted stream ends as a cancel, never as a cap. Both returns
            // below go through the one terminal path, so an aborted turn's
            // unanswered tool calls are closed whichever verdict wins.
            if (budget is not null && stopReason != StopReason.Aborted)
            {
                // Absence is a Maybe (#1557): "no cap tripped" is a state of
                // the ledger, not a missing value the caller has to guess at.
                Maybe<RunLimitKind> earlyHit = budget.CheckCap();
                if (earlyHit.HasValue)
                {
                    return await FinishTurnAsync(
                        new TurnStepResult(truncationFallback, EndRun: true, Limit: earlyHit.Value),
                        partial, session, executedResults: null, ct).ConfigureAwait(false);
                }
            }

            // #1761: QUIESCENCE. The turn produced no tool activity, so the
            // agent has nothing left to do on its own — the only moment at
            // which "the agent went quiet" is a fact rather than a guess.
            // The caller (the loop) uses this to decide whether a goal wants
            // another round; an aborted stream is not quiescence, it is a
            // cancel, and it never opens a round.
            bool quiescent = toolCalls.Count == 0
                             && malformedCalls.Count == 0
                             && stopReason != StopReason.Aborted;
            return await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true, Quiescent: quiescent),
                partial, session, executedResults: null, ct).ConfigureAwait(false);
        }

        // Some providers report a terminal finish_reason (stop / length)
        // even when tool calls are present. Dropping them silently loses
        // model intent — execute them through the normal path, persist
        // the results, publish the turn end, then finish the run.
        bool runEndsAfterExecution = stopReason is StopReason.Stop or StopReason.Length;

        // 8. Execute tool calls (+ synthesize error results for malformed ones)
        ToolExecutionOutcome execution = await ExecuteTurnToolCallsAsync(
            toolCalls, malformedCalls, session, partial, agent, ct, repeatGuard, loopGuard).ConfigureAwait(false);
        ToolResultMessage toolResults = execution.Results;

        // Persist the tool results so the next turn can feed them back
        // to the model (OpenAI requires a `tool` role message after a
        // tool_call, otherwise the model loops calling the same tool).
        await session.AppendMessageAsync(toolResults, ct).ConfigureAwait(false);
        // B3: tool results are pure appends — extend the running estimate.
        tokenTracker.RecordAppendedMessage(toolResults);

        // Background-task ping ("boss, I'm done"): finished detached
        // runs append as tool results so the NEXT turn picks them up.
        await backgroundDrain.DrainAsync(session, ct).ConfigureAwait(false);

        // Ф2/B2: mid-run steering injection INSIDE the turn. Drained
        // right AFTER the tool results are persisted (never between
        // the assistant tool_calls and their results — providers
        // require that adjacency) so the NEXT LLM request of THIS run
        // already carries the steering, not just the next turn.
        await steering.DrainAsync(session, ct).ConfigureAwait(false);

        TurnRunnerLog.TurnEndWithResults(logger, turn);
        // The dispatcher's results are the baseline every post-execution exit
        // publishes. The one terminal path merges any call the dispatcher left
        // unanswered (a dropped result, a future stop reason) before TurnEnd.
        IReadOnlyList<ToolResultMessage> executed = new[] { toolResults };

        // #2212: HARD STOP for a windowed loop, but only when the host opted in.
        // The turn is persisted with a paired transcript before the terminal
        // path publishes turn-end, so ending here leaves no unanswered call
        // behind. The reason rides AgentErrorEvent — every TUI already renders
        // it, so no new union member or projector case is needed. Published
        // with None: a stop is a terminal fact, not a cancel.
        if (_hardStopOnLoop && execution.Loop is { } loop)
        {
            TurnRunnerLog.LoopDetected(logger, loop.ToolName, loop.Repeats, loop.WindowSize);
            TurnStepResult loopResult = await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true),
                partial, session, executed, ct).ConfigureAwait(false);
            await eventBus.PublishAsync(
                new AgentErrorEvent(loop.Reason), CancellationToken.None).ConfigureAwait(false);
            return loopResult;
        }

        // 9. Boundary steering drain — kept for runs that reach max
        // steps or a terminal stop reason right after execution; on
        // the normal path it is a no-op (B2 drained above).
        await steering.DrainAsync(session, ct).ConfigureAwait(false);

        // 10. Budget cap — the spend ceiling at the same safe boundary as
        // the step ceiling below. Usage arrives AFTER the request that spent
        // it, so the tripping turn's tools have already run and been
        // persisted above: that is the modeled overshoot (LateUsage), not a
        // leak. A spend ceiling outranks a step ceiling — money is the more
        // specific bound — so this check comes first.
        if (budget is not null)
        {
            // Absence is a Maybe (#1557): the cap names the limit that
            // tripped, and "none tripped" is a state, not a null to
            // pattern-match away.
            Maybe<RunLimitKind> budgetHit = budget.CheckCap();
            if (budgetHit.HasValue)
            {
                TurnRunnerLog.BudgetCapHit(logger, budgetHit.Value);
                return await FinishTurnAsync(
                    new TurnStepResult(truncationFallback, EndRun: true, Limit: budgetHit.Value),
                    partial, session, executed, ct).ConfigureAwait(false);
            }
        }

        // 11. Max steps — also honoured after a terminal stop reason.
        if (MaxStepsBehavior.IsExhausted(turn, agent))
        {
            TurnRunnerLog.MaxStepsReached(logger, agent.MaxSteps);
            // #403: EndRun alone cannot say WHY. Without this the loop published
            // the same terminal event as a run that finished its work, and
            // `SessionStatus.Done` was the user's answer for a run that was cut
            // off with steps left to take. The limit is the fact; the bool is
            // only the shape the loop iterates on.
            return await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true, Limit: RunLimitKind.MaxSteps),
                partial, session, executed, ct).ConfigureAwait(false);
        }

        if (runEndsAfterExecution)
        {
            TurnRunnerLog.TerminalStopWithTools(logger, turn, stopReason);
            return await FinishTurnAsync(
                new TurnStepResult(truncationFallback, EndRun: true),
                partial, session, executed, ct).ConfigureAwait(false);
        }

        return await FinishTurnAsync(
            new TurnStepResult(truncationFallback, EndRun: false),
            partial, session, executed, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     The request a turn sends, plus the rebuild delegate the reactive
    ///     overflow recovery needs to re-derive it from a compacted view.
    /// </summary>
    private sealed record TurnRequestPlan(
        IReadOnlyList<AgentMessage> TurnMessages,
        LlmRequest Request,
        Func<IReadOnlyList<AgentMessage>, LlmRequest> RebuildRequest,
        bool TruncationFallback,
        ContextObservabilitySnapshot? ContextSnapshot);

    /// <summary>
    ///     Shape the history, build the prompt and the first request for one
    ///     turn. Pulled out of <see cref="RunTurnAsync" /> (#2549) so the turn
    ///     method reads as a sequence of phases.
    /// </summary>
    private async Task<TurnRequestPlan> BuildTurnRequestAsync(
        ISessionContext session,
        AgentDefinition agent,
        ModelInfo model,
        int turn,
        bool truncationFallback,
        Activity? activity,
        CancellationToken ct)
    {
        // The compacted view of the history, not the raw append-only
        // list: after a summary was produced, ShouldCompact and the
        // request both see [summary] + kept tail, so compaction does
        // not re-trigger on every subsequent turn.
        IReadOnlyList<AgentMessage> turnMessages = _compactionView.MaterializeCompactedView(session.Messages);

        // 2. Resolve tools and prompt first: their fixed overhead is part of
        // the context budget, so compaction must see it before choosing to fold.
        var resolvedTools = tools.ResolveTools(agent.Name.Value, agent.Permission);
        BuiltToolTable toolTable = _toolTableCache.GetOrBuild(resolvedTools);
        // Cached per-directory: avoids File.Exists/Directory.GetFiles on every turn (50x regression).
        var (contextFiles, workspaceSkills) = WorkspaceContextSource.GetOrLoadCached(session.Session.Directory);
        // #1735: the model-facing catalog comes from the skill registry, which
        // merges the providers and applies the invocation policy. A skill the
        // policy keeps from the model is not in the prompt's
        // <available_skills> block at all — the model is never told about it,
        // so it cannot ask for it by name. The mode is the agent's name, the
        // axis a policy row can narrow on.
        IReadOnlyList<SkillDescriptor> skills = _skillRegistry is null
            ? workspaceSkills
            : _skillRegistry.GetSkills(session.Session.Directory, SkillCaller.Model, agent.Name.Value);
        var promptContext = new SystemPromptContext(
            agent,
            model,
            toolTable.ActiveTools,
            contextFiles,
            skills,
            WorkspaceContextSource.FormatMcpInstructions(mcpRegistry?.GetInstructions()),
            session.Session.Directory)
        {
            DeferredTools = toolTable.DeferredTools,
        };
        string systemPrompt = await promptBuilder.BuildAsync(promptContext, ct).ConfigureAwait(false);

        ToolDefinition[] toolDefs = toolTable.Definitions;
        ContextObservabilitySnapshot overheadSnapshot = ContextObservability.Measure(
            systemPrompt,
            toolTable.Metrics,
            skills,
            contextFiles,
            Array.Empty<AgentMessage>(),
            model);
        int fixedOverheadTokens = ContextObservability.FixedOverheadTokens(overheadSnapshot);

        // 3. Compaction check + truncation fallback — fixed prompt/tool
        // overhead is included and the output slice is reserved.
        CompactionOutcome compactionOutcome = await compactionBehavior
            .BeforeTurnAsync(
                session, turnMessages, model, truncationFallback, ct, turn, fixedOverheadTokens)
            .ConfigureAwait(false);
        turnMessages = compactionOutcome.TurnMessages;
        truncationFallback = compactionOutcome.TruncationFallback;

        // A compaction failure — including one earlier in this very
        // turn — leaves the history known-overfull: derive THIS
        // request from a strictly reduced recent tail instead.
        if (truncationFallback)
        {
            turnMessages = _compactionView is IContextBudgetCompactionView budgetView
                ? budgetView.TruncateToFitStrictWithOverhead(
                    turnMessages, model, tokenTracker, fixedOverheadTokens)
                : _compactionView.TruncateToFitStrict(turnMessages, model, tokenTracker);
            metrics.Histogram(
                "session.context.size", tokenTracker.EstimateTokens(turnMessages),
                new KeyValuePair<string, object?>("context.phase", "truncated"),
                new KeyValuePair<string, object?>("session.id", session.Session.Id));
        }

        ContextObservabilitySnapshot contextSnapshot =
            ContextObservability.WithMessageHistory(overheadSnapshot, turnMessages);
        TurnDiagnostics.TagContextObservability(activity, contextSnapshot);
        EmitContextMetrics(contextSnapshot);
        // Ф6/A1: the system prompt is stable across turns (tools/agent rarely change
        // mid-run and A2 memoizes rebuilds), so every request is a prefix-cache
        // candidate — flag it Ephemeral for providers that support cache_control.
        //
        // #1755: the request is built by a delegate because the reactive
        // overflow recovery REBUILDS it from the compacted view — the system
        // prompt and the tool table do not change, only the history does.
        LlmRequest RebuildRequest(IReadOnlyList<AgentMessage> history)
        {
            var historyMessages = messageConverter.ToLlmMessagesCached(history);
            return LlmRequestBuilder.ForTurn(
                agent.Model,
                historyMessages,
                systemPrompt,
                toolDefs,
                model.MaxOutputTokens,
                agent.Temperature,
                agent.ReasoningEffort).WithSessionAffinity(session.Session.Id).Build();
        }

        return new TurnRequestPlan(
            turnMessages,
            RebuildRequest(turnMessages),
            RebuildRequest,
            truncationFallback,
            contextSnapshot);
    }

    /// <summary>
    ///     Persist the streamed assistant message and its metered usage before
    ///     any tool runs. Extracted from <see cref="RunTurnAsync" /> (#2549).
    /// </summary>
    private async Task PersistStreamedMessageAsync(
        ISessionContext session,
        AssistantMessage partial,
        Usage? finalUsage,
        ModelInfo model)
    {
        // #1103: the streamed output is already-produced work — it persists with
        // None so a cancel between stream and persist cannot throw OCE into the
        // run and read as a provider error. Cancellation is honored by the
        // caller right after this returns: no tool runs for a cancelled run.
        await session.AppendMessageAsync(partial, CancellationToken.None).ConfigureAwait(false);
        // B3: feed the running token-estimate cache so ShouldCompact stays O(1).
        tokenTracker.RecordAppendedMessage(partial);
        if (finalUsage != null)
        {
            tokenTracker.RecordTurnUsage(finalUsage);
            // #653: the model that just made this call is the only thing that
            // knows what it cost, so its own rate table rides along with the
            // usage. The context folds and publishes the total; no renderer
            // prices anything (CostPricedInCoreRules).
            await session.UpdateStatsAsync(finalUsage, model.Pricing, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Execute the turn's tool calls and synthesize error results for
    ///     malformed ones. Valid calls go through <see cref="ToolDispatcher" />
    ///     (permission gating + events); malformed calls never reach a tool —
    ///     each gets an <c>IsError=true</c> result carrying the raw args tail so
    ///     the model can retry with well-formed JSON next turn.
    /// </summary>
    /// <remarks>
    ///     #401 B2 (Abandoned visibility): calls that outlived the accepted
    ///     stop arrive here already marked Abandoned by the dispatcher and are
    ///     persisted like any other result — that is what makes the abandonment
    ///     observable from <c>RunOutcome.Reconstruct</c> per-call state instead
    ///     of a silent success. This method adds no second marking; it counts
    ///     them for the log so the boundary is visible at runtime too.
    /// </remarks>
    private async Task<ToolExecutionOutcome> ExecuteTurnToolCallsAsync(
        List<ToolCallPart> toolCalls,
        List<MalformedToolCall> malformedCalls,
        ISessionContext session,
        AssistantMessage partial,
        AgentDefinition agent,
        CancellationToken ct,
        RepeatToolGuard? repeatGuard,
        LoopDetectionGuard? loopGuard)
    {
        var results = new List<ToolResultEntry>(toolCalls.Count + malformedCalls.Count);
        LoopDetection? loop = null;

        // #1756: the repeat guard sees the history BEFORE the calls are
        // counted. A user message that joined the history ends the chain:
        // repetition ACROSS an interjection is not the same loop, and the
        // model may legitimately repeat a call because the user asked for it.
        repeatGuard?.SyncUserContext(session.Messages);

        if (toolCalls.Count > 0)
        {
            var executed = await toolDispatcher.ExecuteAsync(
                toolCalls, session, partial, agent, ct,
                agent.ToolTimeoutSeconds is { } seconds
                    ? TimeSpan.FromSeconds(seconds)
                    : null).ConfigureAwait(false);
            results.AddRange(executed.Results);

            // #2212: windowed loop detection, BEFORE the advisory reminder is
            // prepended below. The reminder's text changes with the chain count,
            // and the signature must key on the tool's own output — otherwise
            // a repeated call would look different every time it was nudged.
            if (loopGuard is not null)
            {
                for (int i = 0; i < toolCalls.Count && i < results.Count; i++)
                {
                    Maybe<LoopDetection> detection = loopGuard.Observe(
                        toolCalls[i].ToolName, toolCalls[i].Args, results[i].Output);
                    if (detection.HasValue)
                    {
                        loop = detection.Value;
                        break;
                    }
                }
            }

            // #1756: count the calls in the order the MODEL wrote them — the
            // dispatcher's own order is not the model's when the batch runs in
            // parallel, and "consecutive" is a statement about the model's
            // sequence. The reminder rides the repeated call's OWN result: it
            // is the one place the model reads before its next turn, and the
            // result-per-call pairing providers require is untouched.
            if (repeatGuard is not null)
            {
                for (int i = 0; i < toolCalls.Count && i < results.Count; i++)
                {
                    Maybe<RepeatReminder> reminder = repeatGuard.Observe(
                        toolCalls[i].ToolName, toolCalls[i].Args);
                    if (!reminder.HasValue)
                    {
                        continue;
                    }

                    results[i] = results[i] with
                    {
                        // The reminder goes FIRST, not last: the model-context
                        // trim (ToolResultContextTrim) keeps the HEAD of a long
                        // tool output and cuts the tail, so a reminder appended
                        // to a big result would never reach the model — and a
                        // `read` of a big file is exactly the call that repeats.
                        Output = reminder.Value.Text + "\n\n" + results[i].Output,
                    };
                    TurnRunnerLog.RepeatedToolCall(logger, toolCalls[i].ToolName, reminder.Value.Count);
                }
            }
        }

        for (int i = 0; i < malformedCalls.Count; i++)
        {
            var malformed = malformedCalls[i];
            // #1760: the call never ran — the arguments were not valid JSON.
            // The code says so, and a policy can tell it apart from a call
            // that ran and failed.
            var malformedResult = ToolResult.Failed(
                $"Malformed JSON arguments for tool '{malformed.ToolName}' — tool was NOT executed. Raw arguments tail: {malformed.RawArgsTail}",
                ToolErrorCodes.Create(ToolErrorCodes.MalformedArguments, malformed.RawArgsTail));
            results.Add(ToolResultEntry.From(
                malformed.Id,
                malformed.ToolName,
                malformedResult));
        }

        // #401 B2: make the Accepted boundary visible at runtime — Abandoned
        // entries persist above like any other result; the count lands in the
        // log next to the dispatcher's own accepted-stop record.
        // #1760: the classification is the structured code, with the legacy
        // marker as the fallback for a result written before the code existed.
        int abandoned = 0;
        for (int i = 0; i < results.Count; i++)
        {
            if (ToolCallLink.IsAbandoned(results[i]))
            {
                abandoned++;
            }
        }

        if (abandoned > 0)
        {
            TurnRunnerLog.TurnCarriedAbandoned(logger, abandoned);
        }

        return new ToolExecutionOutcome(
            new ToolResultMessage(
                Guid.NewGuid().ToString("N"),
                session.Session.Id,
                DateTimeOffset.UtcNow,
                results),
            loop);
    }

    /// <summary>
    ///     The one terminal exit of a turn (#2549): close every tool call the
    ///     assistant opened that nobody answered, publish the turn's end event
    ///     with the merged results, and hand the run its step result.
    /// </summary>
    /// <remarks>
    ///     Every exit of <see cref="RunTurnAsync" /> returns through here. The
    ///     closure is derived from the transcript — the assistant's tool calls
    ///     minus the ids the dispatcher already answered — so an exit whose
    ///     calls were all executed closes nothing: a second tool_result is as
    ///     invalid to a provider as a missing one. An exit that produced no
    ///     assistant message of its own passes <see langword="null" /> and only
    ///     carries the result through.
    /// </remarks>
    private async Task<TurnStepResult> FinishTurnAsync(
        TurnStepResult result,
        AssistantMessage? assistant,
        ISessionContext session,
        IReadOnlyList<ToolResultMessage>? executedResults,
        CancellationToken endCt)
    {
        if (assistant is not null)
        {
            IReadOnlyList<ToolResultMessage> closure = await CloseUnansweredCallsAsync(
                assistant, session, UnresolvedToolCall.NotStartedCode, executedResults).ConfigureAwait(false);
            await eventBus.PublishAsync(
                new TurnEndEvent(assistant, MergeResults(executedResults, closure), session.Session.Id),
                endCt).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    ///     Executed results first, then the closures for calls that never
    ///     started. Neither input list is mutated.
    /// </summary>
    private static IReadOnlyList<ToolResultMessage> MergeResults(
        IReadOnlyList<ToolResultMessage>? executed,
        IReadOnlyList<ToolResultMessage> closure)
    {
        if (executed is null || executed.Count == 0)
        {
            return closure;
        }

        if (closure.Count == 0)
        {
            return executed;
        }

        var merged = new List<ToolResultMessage>(executed.Count + closure.Count);
        merged.AddRange(executed);
        merged.AddRange(closure);
        return merged;
    }

    /// <summary>
    ///     The assistant message with the already-answered tool calls removed,
    ///     so the repair closes only the outstanding ones (#2549).
    /// </summary>
    private static AssistantMessage WithoutAnsweredCalls(
        AssistantMessage assistant,
        IReadOnlyList<ToolResultMessage>? executedResults)
    {
        if (executedResults is null || executedResults.Count == 0)
        {
            return assistant;
        }

        HashSet<string>? answered = null;
        for (int m = 0; m < executedResults.Count; m++)
        {
            IReadOnlyList<ToolResultEntry> entries = executedResults[m].Results;
            for (int i = 0; i < entries.Count; i++)
            {
                answered ??= new HashSet<string>(StringComparer.Ordinal);
                answered.Add(entries[i].ToolCallId);
            }
        }

        if (answered is null)
        {
            return assistant;
        }

        var kept = new List<ContentPart>(assistant.Parts.Count);
        bool skipped = false;
        for (int i = 0; i < assistant.Parts.Count; i++)
        {
            ContentPart part = assistant.Parts[i];
            if (part is ToolCallPart call && answered.Contains(call.Id))
            {
                skipped = true;
                continue;
            }

            kept.Add(part);
        }

        return skipped ? assistant with { Parts = kept } : assistant;
    }

    /// <summary>
    ///     Close the tool calls an assistant message opened and the turn never
    ///     answered (#1751).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A <c>tool_use</c> without a matching <c>tool_result</c> is a
    ///         provider error: Anthropic wants every tool_use answered in the
    ///         next message, OpenAI wants a <c>tool</c> role message with the
    ///         same id. The transcript would be invalid and the session
    ///         unresumable.
    ///     </para>
    ///     <para>
    ///         The turn runner is the only place that KNOWS the call never
    ///         started — the dispatcher was never reached — so the closure
    ///         carries <see cref="UnresolvedToolCall.NotStartedCode" />: the
    ///         call had no effect and the model may retry it. (The repairer in
    ///         the message converter cannot know this and says
    ///         <see cref="UnresolvedToolCall.OutcomeUnknownCode" /> instead.)
    ///     </para>
    ///     <para>
    ///         The closure is persisted, so the transcript pairs every tool_use
    ///         with a tool_result, and published as one
    ///         <see cref="ToolExecutionEndEvent" /> per call — the event the
    ///         dispatcher publishes for a call that failed, so a renderer shows
    ///         WHICH call is unresolved instead of leaving a card spinning.
    ///     </para>
    /// </remarks>
    /// <param name="assistant">The assistant message whose calls went unanswered.</param>
    /// <param name="session">The session the closure belongs to.</param>
    /// <param name="code">One of the <see cref="UnresolvedToolCall" /> codes.</param>
    /// <param name="executedResults">
    ///     Results the dispatcher already produced this turn, if any. Their
    ///     call ids are excluded from the closure so a paired call is never
    ///     answered twice (#2549).
    /// </param>
    /// <returns>
    ///     The persisted closure — one tool-result message holding an error
    ///     entry per outstanding call — or an empty list when every call was
    ///     answered (or the message asked for no tool at all).
    /// </returns>
    private async Task<IReadOnlyList<ToolResultMessage>> CloseUnansweredCallsAsync(
        AssistantMessage assistant,
        ISessionContext session,
        string code,
        IReadOnlyList<ToolResultMessage>? executedResults = null)
    {
        ToolResultMessage? closure = UnresolvedToolCallRepair.Close(
            WithoutAnsweredCalls(assistant, executedResults), code);
        if (closure is null)
        {
            return Array.Empty<ToolResultMessage>();
        }

        // The closure is already-produced work: it rides None so a cancel
        // racing the persist cannot throw OCE into the run and lose the
        // pairing the provider needs.
        await session.AppendMessageAsync(closure, CancellationToken.None).ConfigureAwait(false);
        tokenTracker.RecordAppendedMessage(closure);

        // One end event per call — the unresolved call is named, not hidden.
        // The end of a call is a terminal FACT: it rides None (the same rule
        // the dispatcher's terminal publishes follow), so a cancel racing the
        // publish cannot swallow the fact that a call never got its result.
        for (int i = 0; i < closure.Results.Count; i++)
        {
            ToolResultEntry entry = closure.Results[i];
            // #1760: the event carries the same structured code the persisted
            // entry does, so a renderer reading the event and a policy reading
            // the transcript see the same fact.
            await eventBus.PublishAsync(
                new ToolExecutionEndEvent(
                    entry.ToolCallId,
                    ToolResult.Error(entry.Output) with { ErrorInfo = entry.ErrorInfo },
                    true),
                CancellationToken.None).ConfigureAwait(false);
        }

        return new[] { closure };
    }

    private void EmitContextMetrics(ContextObservabilitySnapshot snapshot)
    {
        metrics.Histogram("session.context.fixed_overhead", ContextObservability.FixedOverheadTokens(snapshot));
        if (snapshot.EstimatedRemainingBudget is int remaining)
        {
            metrics.Histogram("session.context.remaining_budget", remaining);
        }
    }

    /// <summary>
    ///     How long the durability checkpoint may take to settle once the run
    ///     token is gone (#2216). Crush settles a cancelled turn with
    ///     <c>WithTimeout(WithoutCancel(ctx), 5s)</c>: the stop may not reach
    ///     the durable write, but a store that stopped answering must not pin
    ///     the turn forever.
    /// </summary>
    private static readonly TimeSpan CheckpointSettleTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     Take the model-request checkpoint on the run token, and SETTLE it on
    ///     a detached, bounded token when a stop lands on the write (#2216).
    /// </summary>
    /// <remarks>
    ///     A checkpoint is the record that the state committed so far survives a
    ///     crash. A cancel that interrupts that record would leave exactly the
    ///     partial write with no terminal fact the durable-write rule forbids.
    ///     The settle token is a fresh one: the stop cannot cancel it, and its
    ///     5-second bound is the "WithTimeout" half of the crush pattern. A
    ///     retry after an interrupted first attempt is safe. A checkpoint
    ///     captures the current head and its reason, so a second capture
    ///     records the same fact.
    /// </remarks>
    private static async Task<Result> CheckpointBeforeModelRequestAsync(ISessionContext session, CancellationToken ct)
    {
        if (!ct.IsCancellationRequested)
        {
            try
            {
                return await session.CheckpointAsync(ModelRequestCheckpointReason, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The stop landed ON the write. Fall through and settle it on
                // a token the stop cannot reach.
            }
        }

        using var settleCts = new CancellationTokenSource(CheckpointSettleTimeout);
        return await session.CheckpointAsync(ModelRequestCheckpointReason, settleCts.Token).ConfigureAwait(false);
    }
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for the turn pipeline
///     (<see cref="TurnRunner" />, <see cref="TurnStreamExecutor" />).
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class TurnRunnerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Turn {Turn} start: agent={Agent} model={Model}")]
    public static partial void TurnStart(ILogger logger, int turn, string agent, string model);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Transient LLM stream failure on attempt {Attempt}; retrying: {FailureMessage}")]
    public static partial void TransientStreamFailure(ILogger logger, string failureMessage, int attempt);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "LLM stream budget exhausted on turn {Turn}; degrading with partial output ({Parts} parts): {FailureMessage}")]
    public static partial void StreamBudgetExhausted(ILogger logger, string failureMessage, int turn, int parts);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "Turn {Turn}: toolCalls={ToolCalls} malformed={Malformed} stopReason={StopReason}")]
    public static partial void TurnStats(ILogger logger, int turn, int toolCalls, int malformed, StopReason stopReason);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "Turn {Turn} end (no tool calls)")]
    public static partial void TurnEndNoToolCalls(ILogger logger, int turn);

    [LoggerMessage(EventId = 6, Level = LogLevel.Debug, Message = "Turn {Turn} end (with tool results)")]
    public static partial void TurnEndWithResults(ILogger logger, int turn);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Agent hit budget cap ({Limit})")]
    public static partial void BudgetCapHit(ILogger logger, RunLimitKind limit);

    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "Agent reached max steps ({MaxSteps})")]
    public static partial void MaxStepsReached(ILogger logger, int maxSteps);

    [LoggerMessage(EventId = 9, Level = LogLevel.Debug, Message = "Turn {Turn}: terminal stop reason ({StopReason}) with executed tool calls — ending run")]
    public static partial void TerminalStopWithTools(ILogger logger, int turn, StopReason stopReason);

    [LoggerMessage(EventId = 10, Level = LogLevel.Debug, Message = "Message start: turn={Turn}")]
    public static partial void MessageStart(ILogger logger, int turn);

    [LoggerMessage(EventId = 11, Level = LogLevel.Trace, Message = "Stream event: {EventType}")]
    public static partial void StreamEvent(ILogger logger, string eventType);

    [LoggerMessage(EventId = 12, Level = LogLevel.Trace, Message = "ToolCallDelta id={Id} argsDelta={Args}")]
    public static partial void ToolCallDelta(ILogger logger, string id, string args);

    [LoggerMessage(EventId = 13, Level = LogLevel.Debug, Message = "Message end: turn={Turn} stopReason={StopReason}")]
    public static partial void MessageEnd(ILogger logger, int turn, StopReason stopReason);

    [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "Malformed JSON arguments for tool call {CallId} ({ToolName}); raw tail: {ArgsTail}")]
    public static partial void MalformedArgs(ILogger logger, string callId, string toolName, string argsTail);

    [LoggerMessage(EventId = 15, Level = LogLevel.Debug, Message = "Turn carried {Abandoned} abandoned tool call(s) after the accepted stop")]
    public static partial void TurnCarriedAbandoned(ILogger logger, int abandoned);

    [LoggerMessage(EventId = 16, Level = LogLevel.Information, Message = "Turn {Turn} hit a context overflow; compacted {TokensBefore} -> {TokensAfter} estimated tokens and is retrying the request (attempt {Attempt})")]
    public static partial void OverflowRetrying(ILogger logger, int turn, int attempt, int tokensBefore, int tokensAfter);

    [LoggerMessage(EventId = 17, Level = LogLevel.Warning, Message = "Turn {Turn} hit a context overflow and the request was not retried: {Reason}")]
    public static partial void OverflowNotRecovered(ILogger logger, int turn, string reason);

    // #1756. The event id is 18 and not 16: the overflow recovery (#1755)
    // took 16 and 17 when the two branches met, and two messages sharing an
    // id in one class is one event stream wearing two names.
    [LoggerMessage(EventId = 18, Level = LogLevel.Information, Message = "Tool {ToolName} repeated with identical arguments {Count} times in a row; the model was told to change its approach")]
    public static partial void RepeatedToolCall(ILogger logger, string toolName, int count);

    // #1765: the id is 19 and not 18. Dev's #1756 shipped the repeat
    // reminder as 18, and the shipped number wins — the same rule the
    // overflow recovery's 16 and 17 set: two messages sharing an id in one
    // class is one event stream wearing two names. The checkpoint's failure
    // takes the next free id.
    [LoggerMessage(EventId = 19, Level = LogLevel.Error, Message = "Durability checkpoint failed for session {SessionId}; the model request was not dispatched: {Error}")]
    public static partial void DurabilityCheckpointFailed(ILogger logger, string sessionId, string error);

    // #2212: 19 is taken by the durability checkpoint; the loop stop takes the
    // next free id rather than reusing one (two messages sharing an id in one
    // class is one event stream wearing two names).
    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "Loop detected: tool {ToolName} repeated {Repeats} times within the last {WindowSize} calls; ending the run")]
    public static partial void LoopDetected(ILogger logger, string toolName, int repeats, int windowSize);

}
