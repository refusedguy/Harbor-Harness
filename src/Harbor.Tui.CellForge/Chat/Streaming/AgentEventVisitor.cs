using Harbor.Abstractions.Events;
using Harbor.Terminal.Abstractions;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     The single traversal over the <see cref="AgentEvent" /> union on the
///     render path. Every member is named, and <see cref="Accept" /> is the
///     only place that branches on the runtime type. A new kind cannot ride
///     along silently: each walker must declare what it means for it, and an
///     unrecognised runtime type is refused by <see cref="VisitUnknown" />.
/// </summary>
/// <remarks>
///     Mirrors <see cref="LlmEventVisitor" /> (#1494). This is a dispatch
///     helper inside the render path, not a new TUI extension axis (#555 stays
///     frozen). One instance per bridge: a reference-type switch plus virtual
///     calls, no delegates, no dictionary and no per-event allocation on the
///     streaming hot path.
/// </remarks>
internal abstract class AgentEventVisitor
{
    public abstract void Visit(AgentStartEvent e);
    public abstract void Visit(TurnStartEvent e);
    public abstract void Visit(MessageStartEvent e);
    public abstract void Visit(MessageUpdateEvent e);
    public abstract void Visit(MessageEndEvent e);
    public abstract void Visit(ToolExecutionStartEvent e);
    public abstract void Visit(ToolExecutionUpdateEvent e);
    public abstract void Visit(ToolExecutionEndEvent e);
    public abstract void Visit(TurnEndEvent e);
    public abstract void Visit(AgentEndEvent e);
    public abstract void Visit(AgentErrorEvent e);
    public abstract void Visit(PluginBlockedEvent e);
    public abstract void Visit(CompactionStartedEvent e);
    public abstract void Visit(CompactionCompletedEvent e);
    public abstract void Visit(CompactionFailedEvent e);
    public abstract void Visit(SessionStatsEvent e);
    public abstract void Visit(SessionChangedEvent e);

    /// <summary>
    ///     Handle an event whose runtime type is outside the closed union.
    ///     Throws by default; a walker may override to report it, never to
    ///     drop it without a trace.
    /// </summary>
    protected virtual void VisitUnknown(AgentEvent e) =>
        throw new NotSupportedException(
            $"{GetType().Name} has no arm for agent event '{e.GetType().Name}'. "
            + "A new AgentEvent subtype must ship with a Visit arm on AgentEventVisitor, "
            + "an arm in Accept, and an explicit decision in every walker.");

    /// <summary>Dispatch one event to the arm for its kind.</summary>
    public void Accept(AgentEvent e)
    {
        switch (e)
        {
            case AgentStartEvent agentStart:
                Visit(agentStart);
                return;
            case TurnStartEvent turnStart:
                Visit(turnStart);
                return;
            case MessageStartEvent msgStart:
                Visit(msgStart);
                return;
            case MessageUpdateEvent msgUpdate:
                Visit(msgUpdate);
                return;
            case MessageEndEvent msgEnd:
                Visit(msgEnd);
                return;
            case ToolExecutionStartEvent toolStart:
                Visit(toolStart);
                return;
            case ToolExecutionUpdateEvent toolUpdate:
                Visit(toolUpdate);
                return;
            case ToolExecutionEndEvent toolEnd:
                Visit(toolEnd);
                return;
            case TurnEndEvent turnEnd:
                Visit(turnEnd);
                return;
            case AgentEndEvent agentEnd:
                Visit(agentEnd);
                return;
            case AgentErrorEvent agentError:
                Visit(agentError);
                return;
            case PluginBlockedEvent pluginBlocked:
                Visit(pluginBlocked);
                return;
            case CompactionStartedEvent compactionStarted:
                Visit(compactionStarted);
                return;
            case CompactionCompletedEvent compactionCompleted:
                Visit(compactionCompleted);
                return;
            case CompactionFailedEvent compactionFailed:
                Visit(compactionFailed);
                return;
            case SessionStatsEvent sessionStats:
                Visit(sessionStats);
                return;
            case SessionChangedEvent sessionChanged:
                Visit(sessionChanged);
                return;
        }

        VisitUnknown(e);
    }
}
