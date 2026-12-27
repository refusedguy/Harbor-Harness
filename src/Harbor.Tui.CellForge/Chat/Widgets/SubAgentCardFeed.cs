using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Streaming;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Translates the child-session traffic on an <see cref="IEventBus" /> into
///     <see cref="SubAgentCardTracker" /> updates for a
///     <see cref="SubAgentCardBlock" />. Owns the feed-side tracking maps (tool
///     call → child session, non-child tool calls, pending streamed text and
///     errored sessions). Only events belonging to a session announced with
///     <c>AgentStartEvent(Kind=Subagent)</c> are folded; parent traffic passes
///     through untouched.
/// </summary>
public sealed class SubAgentCardFeed : IDisposable
{
    private readonly SubAgentCardTracker _tracker;
    private readonly EventSubscription _subscription;
    private readonly Dictionary<string, string> _toolSessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nonChildToolCalls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StringBuilder> _pendingText = new(StringComparer.Ordinal);
    private readonly HashSet<string> _erroredSessions = new(StringComparer.Ordinal);

    public SubAgentCardFeed(SubAgentCardBlock block, IEventBus bus, bool autoSubscribe = true)
    {
        Ensure.NotNull(block);
        Ensure.NotNull(bus);
        _tracker = block.Tracker;
        _subscription = new EventSubscription(bus, (AgentEvent evt, CancellationToken ct) =>
        {
            Apply(evt);
            return ValueTask.CompletedTask;
        }, autoSubscribe);
    }

    public void Dispose() => _subscription.Dispose();

    /// <summary>True when the last event passed to <see cref="Apply" /> belonged
    /// to a child sub-agent session (including a child tool call). Parent
    /// session state, footers and stores must ignore these events.</summary>
    public bool LastEventWasChild { get; private set; }

    /// <summary>Fold one event into the card. Exposed for tests and event sources.</summary>
    public void Apply(AgentEvent evt)
    {
        LastEventWasChild = false;
        switch (evt)
        {
            case AgentStartEvent started:
                ApplyStart(started);
                return;
            case TurnStartEvent turnStart:
                LastEventWasChild = IsKnownChild(turnStart.SessionId);
                return;
            case MessageStartEvent messageStart:
                ApplyMessageStart(messageStart);
                return;
            case MessageUpdateEvent update:
                ApplyUpdate(update);
                return;
            case MessageEndEvent messageEnd:
                ApplyMessageEnd(messageEnd);
                return;
            case ToolExecutionStartEvent toolStart:
                ApplyToolStart(toolStart);
                return;
            case ToolExecutionUpdateEvent update:
                LastEventWasChild = _toolSessions.ContainsKey(update.ToolCallId);
                return;
            case ToolExecutionEndEvent toolEnd:
                ApplyToolEnd(toolEnd);
                return;
            case TurnEndEvent turnEnd:
                LastEventWasChild = IsKnownChild(turnEnd.SessionId);
                return;
            case AgentErrorEvent error:
                ApplyAgentError(error);
                return;
            case AgentEndEvent ended:
                ApplyAgentEnd(ended);
                return;
            case CompactionStartedEvent started:
                LastEventWasChild = IsKnownChild(started.SessionId);
                return;
            case CompactionCompletedEvent completed:
                LastEventWasChild = IsKnownChild(completed.SessionId);
                return;
            case CompactionFailedEvent failed:
                LastEventWasChild = IsKnownChild(failed.SessionId);
                return;
            case SessionStatsEvent stats:
                if (_tracker.HasSubAgent(stats.SessionId))
                {
                    LastEventWasChild = true;
                    _tracker.Refresh(stats.Timestamp);
                    _tracker.UpdateStats(stats.SessionId, stats.Metadata);
                }

                return;
            case SessionChangedEvent:
                LastEventWasChild = false;
                return;
        }
    }

    private bool IsKnownChild(string? sessionId) =>
        !string.IsNullOrEmpty(sessionId) && _tracker.HasSubAgent(sessionId);

    private void ApplyStart(AgentStartEvent started)
    {
        if (started.Kind != SessionKind.Subagent)
            return;
        LastEventWasChild = true;
        string role = "subagent";
        string model = string.Empty;
        for (int i = 0; i < started.Messages.Count; i++)
        {
            if (started.Messages[i] is UserMessage user)
            {
                if (!string.IsNullOrWhiteSpace(user.Agent))
                    role = user.Agent;
                model = user.Model;
                break;
            }
        }

        if (string.IsNullOrEmpty(model) && started.Model is { } info)
            model = info.Id;
        _tracker.Refresh(started.Timestamp);
        _tracker.StartSubAgent(started.SessionId, role, model, started.Timestamp);
    }

    private void ApplyMessageStart(MessageStartEvent messageStart)
    {
        string sessionId = messageStart.Message.SessionId;
        if (!_tracker.HasSubAgent(sessionId))
            return;
        LastEventWasChild = true;
        _tracker.Refresh(messageStart.Timestamp);
        _pendingText[sessionId] = new StringBuilder();
    }

    private void ApplyUpdate(MessageUpdateEvent update)
    {
        string sessionId = update.Partial.SessionId;
        if (!_tracker.HasSubAgent(sessionId))
        {
            if (update.LlmEvent is ToolCallStartEvent parentStart)
            {
                _nonChildToolCalls.Add(parentStart.Id);
            }
            else if (update.LlmEvent is ToolCallEndEvent parentEnd)
            {
                _nonChildToolCalls.Add(parentEnd.Id);
            }

            return;
        }

        LastEventWasChild = true;
        _tracker.Refresh(update.Timestamp);
        switch (update.LlmEvent)
        {
            case TextDeltaEvent delta:
            {
                StringBuilder builder = PendingFor(sessionId);
                if (builder.Length < 4000)
                    builder.Append(delta.Delta);
                return;
            }
            case StepFinishEvent { Usage: { } usage }:
                _tracker.AddStepUsage(sessionId, usage.InputTokens, usage.OutputTokens);
                return;
            case ToolCallStartEvent toolStart:
                _toolSessions[toolStart.Id] = sessionId;
                return;
            case ToolCallEndEvent toolEnd:
                _toolSessions[toolEnd.Id] = sessionId;
                return;
        }
    }

    private void ApplyMessageEnd(MessageEndEvent ended)
    {
        string sessionId = ended.Message.SessionId;
        if (!_tracker.HasSubAgent(sessionId))
            return;
        LastEventWasChild = true;
        _tracker.Refresh(ended.Timestamp);
        bool hadPending = _pendingText.TryGetValue(sessionId, out StringBuilder? pending)
            && pending is { Length: > 0 };
        FlushPendingText(sessionId);
        if (!hadPending)
        {
            string text = ExtractText(ended.Message.Parts);
            if (text.Length > 0)
                _tracker.AppendTranscriptLine(sessionId, text);
        }
    }

    private void ApplyToolStart(ToolExecutionStartEvent started)
    {
        if (string.Equals(started.ToolName, WellKnownTools.Task.Value, StringComparison.Ordinal))
        {
            _nonChildToolCalls.Add(started.ToolCallId);
            return;
        }

        string? sessionId = ResolveToolSession(started.ToolCallId);
        if (sessionId is null)
            return;
        LastEventWasChild = true;
        _tracker.Refresh(started.Timestamp);
        FlushPendingText(sessionId);
        string? summary = SummarizeArgs(started.Args);
        _tracker.NoteToolStart(
            sessionId,
            started.ToolName,
            summary,
            started.ToolCallId,
            started.Timestamp);
        _tracker.AppendTranscriptLine(
            sessionId,
            string.IsNullOrEmpty(summary) ? $"⚙ {started.ToolName}" : $"⚙ {started.ToolName} {summary}");
    }

    private void ApplyToolEnd(ToolExecutionEndEvent ended)
    {
        if (_nonChildToolCalls.Remove(ended.ToolCallId))
            return;
        string? sessionId = ResolveToolSession(ended.ToolCallId);
        if (sessionId is null)
            return;
        LastEventWasChild = true;
        _tracker.Refresh(ended.Timestamp);
        _tracker.NoteToolEnd(sessionId, ended.ToolCallId, ended.IsError, duration: null, at: ended.Timestamp);
        _toolSessions.Remove(ended.ToolCallId);
    }

    private void ApplyAgentError(AgentErrorEvent error)
    {
        string? sessionId = _tracker.SingleRunningSessionId ?? _tracker.FirstRunningSessionId;
        if (sessionId is null)
            return;
        LastEventWasChild = true;
        _tracker.Refresh(error.Timestamp);
        _erroredSessions.Add(sessionId);
        _tracker.UpdateSubAgentStatus(sessionId, SessionStatus.Error, error.Timestamp);
        _tracker.AppendTranscriptLine(sessionId, "error: " + error.Message);
    }

    private void ApplyAgentEnd(AgentEndEvent ended)
    {
        string? sessionId = null;
        for (int i = 0; i < ended.NewMessages.Count; i++)
        {
            string messageSession = ended.NewMessages[i].SessionId;
            if (_tracker.HasSubAgent(messageSession))
            {
                sessionId = messageSession;
                break;
            }
        }

        if (sessionId is null && ended.NewMessages.Count == 0)
            sessionId = _tracker.SingleRunningSessionId;

        if (sessionId is null)
            return;
        LastEventWasChild = true;
        _tracker.Refresh(ended.Timestamp);
        FlushPendingText(sessionId);
        SessionStatus status = ended.Cancelled
            ? SessionStatus.Aborted
            : _erroredSessions.Contains(sessionId) ? SessionStatus.Error : SessionStatus.Done;
        if (ended.Cancelled)
            _tracker.AppendTranscriptLine(sessionId, "(cancelled)");
        _tracker.CompleteSubAgent(sessionId, status, ended.Timestamp);
    }

    private string? ResolveToolSession(string toolCallId)
    {
        if (_nonChildToolCalls.Contains(toolCallId))
        {
            return null;
        }

        if (_toolSessions.TryGetValue(toolCallId, out string? mapped)
            && mapped is not null
            && _tracker.HasSubAgent(mapped))
        {
            return mapped;
        }
        string? single = _tracker.SingleRunningSessionId;
        if (single is not null)
        {
            _toolSessions[toolCallId] = single;
            return single;
        }

        return null;
    }

    private StringBuilder PendingFor(string sessionId)
    {
        if (!_pendingText.TryGetValue(sessionId, out StringBuilder? builder) || builder is null)
        {
            builder = new StringBuilder();
            _pendingText[sessionId] = builder;
        }

        return builder;
    }

    private void FlushPendingText(string sessionId)
    {
        if (!_pendingText.Remove(sessionId, out StringBuilder? builder) || builder is null)
            return;
        string text = builder.ToString().Trim();
        if (text.Length > 0)
            _tracker.AppendTranscriptLine(sessionId, text);
    }

    private static string ExtractText(IReadOnlyList<ContentPart> parts)
    {
        string? joined = null;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i] is not TextPart part || string.IsNullOrWhiteSpace(part.Text))
                continue;
            joined = joined is null ? part.Text : joined + " " + part.Text;
        }

        return joined ?? string.Empty;
    }

    private static string? SummarizeArgs(JsonElement args)
    {
        try
        {
            if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                return null;
            string raw = args.GetRawText().Replace('\n', ' ').Replace('\r', ' ');
            while (raw.Contains("  ", StringComparison.Ordinal))
                raw = raw.Replace("  ", " ", StringComparison.Ordinal);
            return raw.Length <= 32 ? raw : raw[..31] + "…";
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
