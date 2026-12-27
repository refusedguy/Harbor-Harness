using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;

namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Renderer-neutral adaptation state for the agent-event dispatcher
///     (ADR-088 S14): the known parent session id, run-error flag, tool-retry
///     mirror and error-card sequence, plus the child/foreign-traffic gates that
///     depend on known sub-agent sessions and a live task card. The CellForge
///     dispatcher still owns status/quips/history and forwards every decision
///     here; this class holds no timeline or block state.
/// </summary>
public sealed class AgentEventAdaptationState
{
    private int _errorCardSeq;

    /// <summary>Known parent session id (set by AgentStart/SessionChanged).</summary>
    public string? ParentSessionId { get; private set; }

    /// <summary>True once the current run reported an agent-level error.</summary>
    public bool RunHadError { get; private set; }

    /// <summary>True while the tool-retry footer line is showing.</summary>
    public bool ToolRetryShown { get; private set; }

    /// <summary>Monotonic sequence backing generated error card ids.</summary>
    public int ErrorCardSeq => _errorCardSeq;

    /// <summary>Allocate the next error card id (<c>err-N</c>).</summary>
    public string NewErrorCardId() => $"err-{_errorCardSeq++}";

    /// <summary>
    ///     One-line header blurb for an error card (the full text lives in the
    ///     collapsed body, expandable like any tool card).
    /// </summary>
    public static string ErrorBlurb(string message)
    {
        int nl = message.IndexOf('\n');
        string first = nl >= 0 ? message[..nl] : message;
        return first.Length <= 200 ? first : first[..200] + "…";
    }

    /// <summary>Parent run started for <paramref name="sessionId" />.</summary>
    public void OnAgentStart(string sessionId)
    {
        ParentSessionId = sessionId;
        RunHadError = false;
    }

    /// <summary>Session switched: keep the child-traffic filter aligned.</summary>
    public void OnSessionChanged(string? sessionId) => ParentSessionId = sessionId;

    /// <summary>Record that the current run reported an agent-level error.</summary>
    public void NoteAgentError() => RunHadError = true;

    /// <summary>Record that a tool-retry footer line was shown.</summary>
    public void NoteToolRetryShown() => ToolRetryShown = true;

    /// <summary>Clear the tool-retry mirror (tool execution ended).</summary>
    public void ClearToolRetryShown() => ToolRetryShown = false;

    /// <summary>True when <paramref name="sessionId" /> is a known child session.</summary>
    public bool IsChildSession(string? sessionId, SubAgentCardTracker subAgents) =>
        sessionId is not null
        && !string.Equals(sessionId, ParentSessionId, StringComparison.Ordinal)
        && subAgents.HasSubAgent(sessionId);

    /// <summary>
    ///     [UX5] #265: true for traffic from a non-parent session while a
    ///     <c>task</c> card runs or a known sub-agent owns the session. Gated on a
    ///     known parent for the legacy foreground-task path, and on a live task /
    ///     known child (no task, no children).
    /// </summary>
    public bool IsForeignChild(string? sessionId, SubAgentCardTracker subAgents, ToolCardStream cards) =>
        sessionId is not null
        && !string.Equals(sessionId, ParentSessionId, StringComparison.Ordinal)
        && (subAgents.HasSubAgent(sessionId)
            || (ParentSessionId is not null && cards.TryGetRunningTask(out _)));

    /// <summary>True when a turn end belongs to foreign child traffic.</summary>
    public bool IsForeignTurn(TurnEndEvent turnEnd, SubAgentCardTracker subAgents, ToolCardStream cards) =>
        turnEnd.SessionId is not null && IsForeignChild(turnEnd.SessionId, subAgents, cards);

    /// <summary>
    ///     True when an agent end belongs to a child/foreign run and must not
    ///     idle the parent footer, bounce the mascot or flush parent streams.
    /// </summary>
    public bool IsForeignAgentEnd(AgentEndEvent agentEnd, SubAgentCardTracker subAgents, ToolCardStream cards)
    {
        if (agentEnd.NewMessages.Count == 0)
        {
            return false;
        }

        bool hasLegacyTask = cards.TryGetRunningTask(out _);
        if (ParentSessionId is null && !hasLegacyTask)
        {
            return false;
        }

        foreach (var message in agentEnd.NewMessages)
        {
            if (string.Equals(message.SessionId, ParentSessionId, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var message in agentEnd.NewMessages)
        {
            if (subAgents.HasSubAgent(message.SessionId))
            {
                return true;
            }
        }

        return hasLegacyTask;
    }
}
