using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Streaming;

/// <summary>Shape of the timeline block immediately before a newly created card.</summary>
public enum ReadGroupNeighborKind
{
    /// <summary>Empty or non-read block (or history/other block): breaks a read run.</summary>
    None,

    /// <summary>Another block type that breaks a read run.</summary>
    Other,

    /// <summary>An existing read group immediately precedes the new card.</summary>
    ReadGroup,

    /// <summary>A plain read-only tool card immediately precedes the new card.</summary>
    ReadOnlyCard,
}

/// <summary>
///     Renderer-neutral description of the timeline tail handed to
///     <see cref="ToolCardStream.EnsureCard(string, string, string?, string?, bool, ReadGroupNeighbor)" />
///     so read-group coalescing stays a pure transition in this assembly.
/// </summary>
/// <param name="Kind">What kind of block currently ends the feed.</param>
/// <param name="Id">Read group id or previous tool call id, depending on <paramref name="Kind" />.</param>
/// <param name="ToolName">Previous card's tool name (read-only classification for group creation).</param>
public readonly record struct ReadGroupNeighbor(ReadGroupNeighborKind Kind, string? Id = null, string? ToolName = null)
{
    /// <summary>No relevant neighbor (empty feed or breaking block).</summary>
    public static readonly ReadGroupNeighbor None = new(ReadGroupNeighborKind.None);

    /// <summary>An existing read group ends the feed.</summary>
    public static ReadGroupNeighbor OfGroup(string groupId) => new(ReadGroupNeighborKind.ReadGroup, groupId);

    /// <summary>A plain read-only tool card ends the feed.</summary>
    public static ReadGroupNeighbor OfReadOnlyCard(string toolCallId, string toolName) =>
        new(ReadGroupNeighborKind.ReadOnlyCard, toolCallId, toolName);
}

/// <summary>Where a newly ensured tool card belongs in the feed.</summary>
public enum ToolCardPlacement
{
    /// <summary>Append a plain tool card to the timeline.</summary>
    AppendCard,

    /// <summary>Append a task card (rendered as a one-line live task card).</summary>
    AppendTaskCard,

    /// <summary>The new read-only card joins the existing read group.</summary>
    JoinReadGroup,

    /// <summary>The previous read-only card plus the new card become one group replacing the previous card.</summary>
    CreateReadGroup,
}

/// <summary>Transition result of ensuring one tool card exists.</summary>
public readonly record struct ToolCardEnsureResult(
    ToolCardPlacement Placement,
    ToolCallCardState Card,
    bool Created,
    bool Restamped,
    string? GroupId,
    string? PreviousCardId,
    ReadGroupState? Group);

/// <summary>Transition result of completing one tool call.</summary>
public readonly record struct ToolCardCompletionResult(
    bool Handled,
    bool TaskFinished,
    ToolCallCardState? Card);

/// <summary>Transition result of rendering an agent-level error card.</summary>
public readonly record struct ToolCardErrorResult(
    bool Handled,
    bool TaskFinished,
    ToolCardEnsureResult? NewCard,
    ToolCallCardState? Card);

/// <summary>
///     Renderer-neutral tool-card, task-card and read-group state machine
///     (ADR-088 S14). Owns the live card map, task child-run state and read
///     group coalescing decisions; CellForge's tracker binds timeline blocks and
///     owns only view geometry, dirty marking, clocks and image hand-off.
/// </summary>
public sealed class ToolCardStream
{
    private sealed class Entry(ToolCallCardState card)
    {
        public ToolCallCardState Card { get; } = card;
    }

    private readonly Dictionary<string, Entry> _cards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCardState> _tasks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReadGroupState> _groups = new(StringComparer.Ordinal);
    private int _readGroupSeq;

    /// <summary>Tool name carrying a sub-agent run ([UX5] #265).</summary>
    public static readonly ToolName TaskToolName = WellKnownTools.Task;

    /// <summary>True when <paramref name="toolName" /> is the task tool.</summary>
    public static bool IsTaskTool(string toolName) =>
        string.Equals(toolName, TaskToolName.Value, StringComparison.Ordinal);

    /// <summary>Live tracked cards keyed by tool call id (running/in-flight cards).</summary>
    public IEnumerable<KeyValuePair<string, ToolCallCardState>> Entries
    {
        get
        {
            foreach (KeyValuePair<string, Entry> pair in _cards)
            {
                yield return new KeyValuePair<string, ToolCallCardState>(pair.Key, pair.Value.Card);
            }
        }
    }

    /// <summary>Read groups created by coalescing, in creation order.</summary>
    public IEnumerable<ReadGroupState> Groups => _groups.Values;

    /// <summary>Task child-run state for a tracked task id (null when unknown).</summary>
    public TaskCardState? TryGetTask(string taskId) =>
        _tasks.TryGetValue(taskId, out TaskCardState? task) ? task : null;

    /// <summary>True when <paramref name="id" /> already owns a timeline card.</summary>
    public bool IsKnownCard(string id) => _cards.ContainsKey(id);

    /// <summary>True while a <c>task</c> card is live on the feed.</summary>
    public bool TryGetRunningTask(out string taskCallId)
    {
        foreach (KeyValuePair<string, Entry> pair in _cards)
        {
            if (IsTaskTool(pair.Value.Card.Info.ToolName))
            {
                taskCallId = pair.Key;
                return true;
            }
        }

        taskCallId = string.Empty;
        return false;
    }

    /// <summary>
    ///     Ensures a card exists for <paramref name="id" /> from shaped args.
    ///     With <paramref name="restampStarted" /> an existing card reports a
    ///     refreshed start timestamp (the caller owns the clock).
    /// </summary>
    public ToolCardEnsureResult EnsureCard(
        string id,
        string toolName,
        JsonElement args,
        bool restampStarted,
        ReadGroupNeighbor neighbor)
    {
        if (_cards.ContainsKey(id))
        {
            return Existing(id, restampStarted);
        }

        ToolArgsShaper.ShapeArgs(args, out string summary, out string full);
        return EnsureCard(id, toolName, summary, full, restampStarted, neighbor);
    }

    /// <summary>Ensures a card exists for <paramref name="id" /> from already shaped args.</summary>
    public ToolCardEnsureResult EnsureCard(
        string id,
        string toolName,
        string? argsSummary,
        string? argsFull,
        bool restampStarted,
        ReadGroupNeighbor neighbor)
    {
        if (_cards.ContainsKey(id))
        {
            return Existing(id, restampStarted);
        }

        var info = new ToolCallInfo(id, toolName, argsSummary ?? string.Empty, ArgsFull: argsFull);
        var card = new ToolCallCardState(info);
        if (IsTaskTool(toolName))
        {
            _tasks.TryAdd(id, new TaskCardState());
            _cards[id] = new Entry(card);
            return new ToolCardEnsureResult(
                ToolCardPlacement.AppendTaskCard,
                card,
                Created: true,
                Restamped: false,
                GroupId: null,
                PreviousCardId: null,
                Group: null);
        }

        if (ReadGroupState.IsReadOnlyTool(toolName))
        {
            return EnsureReadCard(id, toolName, card, neighbor);
        }

        _cards[id] = new Entry(card);
        return new ToolCardEnsureResult(
            ToolCardPlacement.AppendCard,
            card,
            Created: true,
            Restamped: false,
            GroupId: null,
            PreviousCardId: null,
            Group: null);
    }

    private ToolCardEnsureResult Existing(string id, bool restampStarted)
    {
        ToolCallCardState card = _cards[id].Card;
        return new ToolCardEnsureResult(
            ToolCardPlacement.AppendCard,
            card,
            Created: false,
            Restamped: restampStarted,
            GroupId: null,
            PreviousCardId: null,
            Group: null);
    }

    private ToolCardEnsureResult EnsureReadCard(string id, string toolName, ToolCallCardState card, ReadGroupNeighbor neighbor)
    {
        if (neighbor.Kind == ReadGroupNeighborKind.ReadGroup
            && neighbor.Id is { } groupId
            && _groups.TryGetValue(groupId, out ReadGroupState? existing))
        {
            existing.AddMember(id, toolName);
            _cards[id] = new Entry(card);
            return new ToolCardEnsureResult(
                ToolCardPlacement.JoinReadGroup,
                card,
                Created: true,
                Restamped: false,
                GroupId: groupId,
                PreviousCardId: null,
                Group: existing);
        }

        if (neighbor.Kind == ReadGroupNeighborKind.ReadOnlyCard
            && neighbor.Id is { } previousId
            && neighbor.ToolName is { } previousTool)
        {
            string newGroupId = $"readgroup-{_readGroupSeq++}";
            var group = new ReadGroupState(newGroupId);
            group.AddMember(previousId, previousTool);
            group.AddMember(id, toolName);
            _groups[newGroupId] = group;
            _cards[id] = new Entry(card);
            return new ToolCardEnsureResult(
                ToolCardPlacement.CreateReadGroup,
                card,
                Created: true,
                Restamped: false,
                GroupId: newGroupId,
                PreviousCardId: previousId,
                Group: group);
        }

        _cards[id] = new Entry(card);
        return new ToolCardEnsureResult(
            ToolCardPlacement.AppendCard,
            card,
            Created: true,
            Restamped: false,
            GroupId: null,
            PreviousCardId: null,
            Group: null);
    }

    /// <summary>
    ///     Agent-level error rendered through the same card component: completes
    ///     the error card directly with no fabricated tool-end event.
    /// </summary>
    public ToolCardErrorResult CompleteError(string id, string toolName, string summary, string output)
    {
        ToolCardEnsureResult ensured = EnsureCard(
            id,
            toolName,
            summary,
            argsFull: output,
            restampStarted: false,
            neighbor: ReadGroupNeighbor.None);
        ToolCardEnsureResult? newCard = ensured.Created ? ensured : null;
        if (!_cards.TryGetValue(id, out Entry? entry))
        {
            return new ToolCardErrorResult(Handled: false, TaskFinished: false, NewCard: newCard, Card: null);
        }

        ToolCallCardState card = entry.Card;
        if (_tasks.TryGetValue(id, out TaskCardState? taskState))
        {
            ToolCallCardState? finished = FinishTaskCard(id, taskState, output, isError: true, TimeSpan.Zero, diffText: null);
            return new ToolCardErrorResult(Handled: finished is not null, TaskFinished: true, NewCard: newCard, Card: finished);
        }

        card.Complete(new ToolResultBody(output, true, TimeSpan.Zero));
        card.SetExpanded(false);
        _cards.Remove(id);
        return new ToolCardErrorResult(Handled: true, TaskFinished: false, NewCard: newCard, Card: card);
    }

    /// <summary>
    ///     Ends every still-open card in <paramref name="terminal" /> (cancel
    ///     sweep). Completed cards are untouched; returns stopped cards in
    ///     enumeration order.
    /// </summary>
    public IReadOnlyList<ToolCallCardState> StopRunningCalls(ToolCallState terminal, string reason)
    {
        var stopped = new List<ToolCallCardState>();
        foreach (KeyValuePair<string, Entry> pair in _cards)
        {
            ToolCallCardState card = pair.Value.Card;
            if (card.Status.IsTerminal())
            {
                continue;
            }

            card.Stop(terminal, reason);
            stopped.Add(card);
            if (_tasks.Remove(pair.Key))
            {
                card.LiveSuffix = null;
                card.LiveSuffixIsError = false;
                card.SetExpanded(false);
            }
        }

        return stopped;
    }

    /// <summary>Completes one tool call with its result (duration supplied by the clock owner).</summary>
    public ToolCardCompletionResult CompleteCard(string id, ToolResult result, TimeSpan elapsed)
    {
        if (_tasks.TryGetValue(id, out TaskCardState? taskState))
        {
            ToolCallCardState? finished = FinishTaskCard(
                id,
                taskState,
                result.Output,
                result.IsError,
                elapsed,
                ToolDiffExtractor.TryExtractDiff(result));
            return new ToolCardCompletionResult(Handled: finished is not null, TaskFinished: true, Card: finished);
        }

        if (!_cards.TryGetValue(id, out Entry? entry))
        {
            return new ToolCardCompletionResult(Handled: false, TaskFinished: false, Card: null);
        }

        ToolCallCardState card = entry.Card;
        _ = ToolDiffExtractor.TryExtractDiffParts(result, out string? diffHeader, out string? diffText);
        if (diffText is null
            && string.Equals(card.Info.ToolName, WellKnownTools.Write, StringComparison.Ordinal)
            && ToolDiffExtractor.TrySynthesizeWriteDiff(card.Info, result.Output, out string? synthHeader, out string? synthDiff))
        {
            diffHeader = synthHeader;
            diffText = synthDiff;
        }

        card.Complete(new ToolResultBody(
            result.Output,
            result.IsError,
            elapsed,
            diffText,
            diffHeader));
        _cards.Remove(id);
        return new ToolCardCompletionResult(Handled: true, TaskFinished: false, Card: card);
    }

    private ToolCallCardState? FinishTaskCard(
        string taskId,
        TaskCardState ts,
        string output,
        bool isError,
        TimeSpan elapsed,
        string? diffText)
    {
        if (!_cards.TryGetValue(taskId, out Entry? entry))
        {
            _tasks.Remove(taskId);
            return null;
        }

        ToolCallCardState card = entry.Card;
        string body = ts.BuildFinalBody(output);
        card.Complete(new ToolResultBody(body, isError, elapsed, diffText));
        card.LiveSuffix = ts.BuildFinalSuffix();
        card.LiveSuffixIsError = false;
        card.SetExpanded(false);
        _cards.Remove(taskId);
        _tasks.Remove(taskId);
        return card;
    }

    /// <summary>Drops every separate <c>task</c> tool card and its tracking state.</summary>
    public IReadOnlyList<string> RemoveTaskCards()
    {
        var ids = new List<string>();
        foreach (KeyValuePair<string, Entry> pair in _cards)
        {
            if (IsTaskTool(pair.Value.Card.Info.ToolName))
            {
                ids.Add(pair.Key);
            }
        }

        for (int i = 0; i < ids.Count; i++)
        {
            _cards.Remove(ids[i]);
        }

        _tasks.Clear();
        return ids;
    }

    /// <summary>Child sub-agent session announced itself on the task card transcript.</summary>
    public bool NoteSubagentStart(string taskId, string sessionId)
    {
        if (!_tasks.TryGetValue(taskId, out TaskCardState? ts))
        {
            return false;
        }

        ts.NoteSubagentStart(sessionId);
        return RefreshTaskSuffix(taskId, ts);
    }

    /// <summary>A child tool started inside the task window.</summary>
    public bool NoteTaskChildStart(string taskId, string childId, string toolName, string? summary)
    {
        if (!_tasks.TryGetValue(taskId, out TaskCardState? ts))
        {
            return false;
        }

        ts.StartChild(childId, toolName, summary);
        return RefreshTaskSuffix(taskId, ts);
    }

    /// <summary>Closes one child transcript line; false when the child was never tracked.</summary>
    public bool NoteTaskChildEnd(string taskId, string childId, bool isError, TimeSpan elapsed)
    {
        if (!_tasks.TryGetValue(taskId, out TaskCardState? ts) || !ts.TryEndChild(childId, isError, elapsed))
        {
            return false;
        }

        _ = RefreshTaskSuffix(taskId, ts);
        return true;
    }

    /// <summary>A retry scheduled inside the task window.</summary>
    public bool NoteTaskRetry(string taskId, int attempt, int maxAttempts)
    {
        if (!_tasks.TryGetValue(taskId, out TaskCardState? ts))
        {
            return false;
        }

        ts.NoteRetry(attempt, maxAttempts);
        return RefreshTaskSuffix(taskId, ts);
    }

    /// <summary>Buffers one child text delta for the expand transcript.</summary>
    public void AppendTaskText(string taskId, string text)
    {
        if (_tasks.TryGetValue(taskId, out TaskCardState? ts))
        {
            ts.AppendText(text);
        }
    }

    /// <summary>Flushes buffered child text as one transcript paragraph.</summary>
    public bool FlushTaskText(string taskId)
    {
        if (!_tasks.TryGetValue(taskId, out TaskCardState? ts))
        {
            return false;
        }

        _ = ts.FlushPendingText();
        return RefreshTaskSuffix(taskId, ts);
    }

    private bool RefreshTaskSuffix(string taskId, TaskCardState ts)
    {
        if (!_cards.TryGetValue(taskId, out Entry? entry))
        {
            return false;
        }

        (string? suffix, bool isError) = ts.BuildLiveSuffix(TaskToolName.Value);
        entry.Card.LiveSuffix = suffix;
        entry.Card.LiveSuffixIsError = isError;
        return true;
    }
}
