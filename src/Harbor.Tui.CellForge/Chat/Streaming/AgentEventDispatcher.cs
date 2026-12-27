using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Terminal.Abstractions.Renderers;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     Render-path walker for <see cref="AgentEvent" /> (#1485). Every arm
///     is the old HandleEvent case body verbatim, with bridge state reached
///     through the owner. Child-traffic gates, history replay, retry and
///     compaction/status wiring are unchanged. The agent-event adaptation state
///     (parent session id, run error flag, tool-retry mirror and error card
///     sequence) lives in the renderer-neutral
///     <see cref="AgentEventAdaptationState" /> owned by the shared
///     <see cref="StreamingController" />; this visitor only forwards decisions.
/// </summary>
internal sealed class AgentEventDispatcher(ChatScreenBridge bridge) : AgentEventVisitor
{
    private AgentEventAdaptationState Adaptation => bridge.Streaming.Agent;

    private SubAgentCardTracker SubAgents => bridge.Streaming.SubAgents;

    private bool IsChildSession(string? sessionId) => Adaptation.IsChildSession(sessionId, SubAgents);

    private bool IsForeignChild(string? sessionId) => Adaptation.IsForeignChild(sessionId, SubAgents, bridge.Streaming.Cards);

    private bool IsForeignTurn(TurnEndEvent turnEnd) => Adaptation.IsForeignTurn(turnEnd, SubAgents, bridge.Streaming.Cards);

    private bool IsForeignAgentEnd(AgentEndEvent agentEnd) => Adaptation.IsForeignAgentEnd(agentEnd, SubAgents, bridge.Streaming.Cards);

    /// <summary>[UX5] #265: foreign (child-session) LLM traffic never touches
    /// the parent stream — text deltas buffer into the running task card for
    /// its expand view, tool announcements are dropped (the execution pair
    /// carries the transcript line), child token usage never rewrites the
    /// parent footer.</summary>
    private void RouteChildUpdate(MessageUpdateEvent update)
    {
        if (!bridge.Cards.TryGetRunningTask(out var taskId))
        {
            return;
        }

        if (update.LlmEvent is TextDeltaEvent text)
        {
            bridge.Cards.AppendTaskText(taskId, text.Delta);
        }
    }

    public override void Visit(AgentStartEvent started)
    {
        // [UX5] #265: a child sub-agent announces on the same bus —
        // it never replays into the parent timeline; its session just
        // opens a transcript header on the running task card.
        if (started.Kind == SessionKind.Subagent)
        {
            if (bridge.Cards.TryGetRunningTask(out var subTaskId))
            {
                bridge.Cards.NoteSubagentStart(subTaskId, started.SessionId);
            }

            return;
        }

        Adaptation.OnAgentStart(started.SessionId);
        bridge.History.Replay(started.Messages);
        bridge.Context.RememberContextWindow(started.Model);
        bridge.Status.Phase = AgentPhase.Auto;
        bridge.Status.Mode = StatusBarMode.Running;
        bridge.Streaming.Publish();
    }

    /// <summary>The bridge draws nothing for a turn start; the parent's
    /// status line is already in Running from AgentStart. The old switch
    /// had no arm here either.</summary>
    public override void Visit(TurnStartEvent started) { }

    public override void Visit(MessageStartEvent started)
    {
        // [UX5] #265: child text never streams into the parent feed.
        if (bridge.CurrentEventIsChild || IsForeignChild(started.Message.SessionId))
        {
            return;
        }

        bridge.History.MarkSeen(started.Message);
        bridge.Streams.StartStream();
    }

    public override void Visit(MessageUpdateEvent update)
    {
        // [UX5] #265: child deltas buffer into the task transcript.
        if (bridge.CurrentEventIsChild || IsForeignChild(update.Partial.SessionId))
        {
            RouteChildUpdate(update);
            return;
        }

        // #1494: the nested LlmEvent dispatch stays with the shared visitor.
        bridge.LlmEvents.Accept(update.LlmEvent);
    }

    public override void Visit(MessageEndEvent ended)
    {
        // [UX5] #265: a child message close flushes its buffered text
        // as one transcript paragraph — never a parent stream block.
        if (bridge.CurrentEventIsChild || IsForeignChild(ended.Message.SessionId))
        {
            if (bridge.Cards.TryGetRunningTask(out var textTaskId))
            {
                bridge.Cards.FlushTaskText(textTaskId);
            }

            return;
        }

        bridge.History.MarkSeen(ended.Message);
        bridge.Streams.FinishStream();
    }

    public override void Visit(ToolExecutionStartEvent execStart)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        _ = bridge.Quips.OnTool(execStart.ToolName);

        // [UX5] #265: while a task card runs, non-task executions
        // are its child tools — they feed the live suffix and the
        // transcript instead of opening their own cards.
        if (bridge.Cards.TryGetRunningTask(out var ownerTaskId)
            && !ToolCardTracker.IsTaskTool(execStart.ToolName))
        {
            bridge.Cards.NoteTaskChildStart(ownerTaskId, execStart.ToolCallId, execStart.ToolName, ToolArgsShaper.Summarize(execStart.Args));
            return;
        }

        bridge.Cards.EnsureCard(execStart.ToolCallId, execStart.ToolName, execStart.Args, restampStarted: true);
        bridge.Status.Phase = AgentPhase.ToolCall;
        bridge.Status.Mode = StatusBarMode.Running;
    }

    public override void Visit(ToolExecutionUpdateEvent update)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        if (update.RetryAttempt is null || update.RetryMaxAttempts is null)
        {
            // Ordinary progress updates carry no retry fraction; the old
            // guarded switch arm did not run for them either.
            return;
        }

        // #76: tool-retry mirror — render-only. Precomputed once per change
        // (never interpolated per frame); cleared on ToolExecutionEndEvent.
        bridge.Status.Retry = RetryCountdown.Line(
            update.RetryAttempt.Value,
            update.RetryMaxAttempts.Value,
            Math.Max(0, (int)Math.Ceiling(update.RetryBackoffSeconds ?? 0)));
        Adaptation.NoteToolRetryShown();

        // [UX5] #265: retries also surface on the task suffix in red —
        // the task's own id, or any id without a card (live children
        // never open their own cards) while a task card runs.
        if (bridge.Cards.TryGetRunningTask(out var retryTaskId)
            && (string.Equals(update.ToolCallId, retryTaskId, StringComparison.Ordinal)
                || !bridge.Cards.IsKnownCard(update.ToolCallId)))
        {
            bridge.Cards.NoteTaskRetry(retryTaskId, update.RetryAttempt.Value, update.RetryMaxAttempts.Value);
        }
    }

    public override void Visit(ToolExecutionEndEvent execEnd)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        // [UX5] #265: a live child end only closes its transcript line.
        // Only the task's own end completes the card.
        if (bridge.Cards.TryGetRunningTask(out var finishedOwnerId)
            && !string.Equals(execEnd.ToolCallId, finishedOwnerId, StringComparison.Ordinal)
            && bridge.Cards.NoteTaskChildEnd(finishedOwnerId, execEnd.ToolCallId, execEnd.IsError))
        {
            return;
        }

        bridge.Cards.CompleteCard(execEnd);
        if (Adaptation.ToolRetryShown)
        {
            bridge.Status.Retry = null;
            Adaptation.ClearToolRetryShown();
            bridge.Streaming.Publish();
        }
    }

    public override void Visit(TurnEndEvent turnEnd)
    {
        // [UX5] #265: child turns never mark parent history.
        if (IsForeignTurn(turnEnd))
        {
            return;
        }

        bridge.History.MarkSeen(turnEnd.AssistantMessage);
        foreach (var toolResults in turnEnd.ToolResults)
        {
            bridge.History.MarkSeen(toolResults);
        }
    }

    public override void Visit(AgentEndEvent agentEnd)
    {
        // [UX5] #265: the child run's AgentEnd must not idle the
        // parent footer, bounce the mascot, or flush parent streams.
        if (bridge.CurrentEventIsChild || IsForeignAgentEnd(agentEnd))
        {
            return;
        }

        foreach (var message in agentEnd.NewMessages)
        {
            bridge.History.MarkSeen(message);
        }

        bridge.Streams.FlushStreamNow();

        // #567: a cancelled run publishes AgentEndEvent(Cancelled: true)
        // and never a ToolExecutionEndEvent for the call it was aborting,
        // so the in-flight card kept its running glyph and spun forever.
        // Sweep the open calls into an explicit terminal state; before the
        // enum collapse there was no such state and no way to say "stopped".
        if (agentEnd.Cancelled)
        {
            bridge.Cards.StopRunningCalls(ToolCallState.Cancelled, "cancelled by user");
            bridge.Status.Phase = AgentPhase.Errored;
            bridge.Status.SignalMascot(MascotReaction.ErrorBlink);
            bridge.Status.Mode = StatusBarMode.Idle;
            _ = bridge.Quips.OnAbort();
            return;
        }

        bridge.Status.Phase = Adaptation.RunHadError ? AgentPhase.Errored : AgentPhase.Succeeded;
        if (!Adaptation.RunHadError)
        {
            bridge.Status.SignalMascot(MascotReaction.SuccessBounce);
        }

        bridge.Status.Mode = StatusBarMode.Idle;
        bridge.Streaming.Publish();
    }

    public override void Visit(AgentErrorEvent error)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        bridge.Streams.FlushStreamNow();
        bridge.Cards.CompleteError(Adaptation.NewErrorCardId(), "error", AgentEventAdaptationState.ErrorBlurb(error.Message), error.Message);
        Adaptation.NoteAgentError();
        bridge.Status.Phase = AgentPhase.Errored;
        bridge.Status.SignalMascot(MascotReaction.ErrorBlink);
        bridge.Status.Mode = StatusBarMode.Idle;
        _ = bridge.Quips.OnError();
        bridge.Streaming.Publish();
    }

    /// <summary>Sandbox enforcement is audited elsewhere; the feed has no
    /// card for it, matching the old switch's missing arm.</summary>
    public override void Visit(PluginBlockedEvent blocked) { }

    public override void Visit(CompactionStartedEvent started)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        bridge.AppendSystem("compacting history…");
        bridge.Status.Mode = StatusBarMode.Compacting;
        _ = bridge.Quips.OnCompacting();
    }

    public override void Visit(CompactionCompletedEvent completed)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        bridge.AppendSystem("history compacted");
        bridge.Status.Mode = StatusBarMode.Running;
    }

    // #840: the third member of a family the old switch declared twice,
    // and the arm that was missing is the expensive one — CompactionBehavior
    // calls its truncation fallback irreversible and then continues the
    // run, so nothing downstream of this event would have told the user.
    //
    // NOT a duplicate of #839. That fix added a ChatRole.System line to
    // HarborUiState.Chat.Lines, and this timeline never reads it:
    // ChatScreenProjector (issue #1202; reached via
    // CellForgeTuiRenderer.ProjectStateIntoWidgets) hands the store's
    // HarborUiState to Status.ProjectedState and the sidebar and nothing else.
    // The store projection feeds the desktop app transcript.
    // This ring is what HARBOR_TUI=cellforge paints.
    public override void Visit(CompactionFailedEvent failed)
    {
        if (bridge.CurrentEventIsChild)
        {
            return;
        }

        bridge.AppendSystem(CompactionLifecycleLines.Failed(failed.Error));
        bridge.Status.Mode = StatusBarMode.Running;
    }

    public override void Visit(SessionStatsEvent stats)
    {
        // Child session totals update the sub-agent card only; the
        // parent footer keeps its own honest cached/costed snapshot.
        if (bridge.CurrentEventIsChild || IsChildSession(stats.SessionId))
        {
            return;
        }

        // #623: the ctx segment is NOT fed from here. These totals are
        // session-cumulative spend (SessionMetadata.AddUsage), so
        // rendering them as occupancy pinned the bar at 100% by turn 4
        // on a 128k window while the actual request never grew.
        // StepFinishEvent.Usage.InputTokens is the request just sent.
        // #651: the token cell takes the SAME figure for the same reason
        // — the sum is the bill, and a cell that reported it answered
        // "what am I paying" with a number that read as "how full am I".
        // DisplayedInputTokens keeps the total as the fallback for a
        // session whose totals arrive with no request behind them.
        // #653: the cost is the core's, and null (→ "—") is the core's
        // own answer for a model that publishes no price — this bridge
        // used to never receive this event at all, so its footer showed
        // no cost while the projection showed a fabricated one.
        bridge.Status.SetUsage(
            ContextUsage.DisplayedInputTokens(
                bridge.Context.LastRequestTokens,
                stats.Metadata.TokensInput),
            stats.Metadata.TokensOutput,
            stats.Metadata.IsCostKnown ? stats.Metadata.Cost : null);
        bridge.Status.SetCache(
            stats.Metadata.TokensInput,
            stats.Metadata.TokensCacheRead,
            stats.Metadata.TokensCacheWrite);
        long promptTotal = stats.Metadata.TokensInput
            + stats.Metadata.TokensCacheRead
            + stats.Metadata.TokensCacheWrite;
        if (promptTotal > 0 && stats.Metadata.TokensCacheRead + stats.Metadata.TokensCacheWrite > 0)
        {
            double hit = (stats.Metadata.TokensCacheRead + stats.Metadata.TokensCacheWrite) * 100.0 / promptTotal;
            _ = bridge.Quips.OnCacheHit(hit);
        }
    }

    public override void Visit(SessionChangedEvent changed)
    {
        // [UX5] #265: keep the child-traffic filter aligned when the
        // user switches sessions.
        Adaptation.OnSessionChanged(changed.SessionId);
        bridge.Streaming.Publish();
    }
}
