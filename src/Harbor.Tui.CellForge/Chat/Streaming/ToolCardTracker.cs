using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.Ui.App.Streaming;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     Thin CellForge adapter over the renderer-neutral streaming slice
///     (ADR-088 S14): binds timeline views to the canonical
///     <see cref="ToolCallCardState" /> / <see cref="ReadGroupState" /> objects
///     owned by <see cref="ToolCardStream" />, owns only view geometry, dirty
///     marking, the frame clock and image-card hand-off through
///     <see cref="InlineImageAdapter" />, and routes key/click expand gestures.
/// </summary>
internal sealed class ToolCardTracker
{
    private readonly ChatTimelinePanel _panel;
    private readonly InlineImageAdapter _images;
    private readonly StreamingController _controller;
    private readonly ToolCardStream _stream;
    private readonly Dictionary<string, ToolCallBlock> _views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReadGroupBlock> _groupViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _startedMs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _childStartedMs = new(StringComparer.Ordinal);

    /// <summary>Last frame-loop tick (mirrors the bridge clock).</summary>
    public long NowMs { get; set; }

    public ToolCardTracker(ChatTimelinePanel panel, InlineImageAdapter images)
        : this(panel, images, new StreamingController())
    {
    }

    public ToolCardTracker(ChatTimelinePanel panel, InlineImageAdapter images, StreamingController controller)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
        _images = images ?? throw new ArgumentNullException(nameof(images));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _stream = controller.Cards;
    }

    internal static bool IsTaskTool(string toolName) => ToolCardStream.IsTaskTool(toolName);

    /// <summary>Returns the live card, creating and appending it on first sight.</summary>
    public void EnsureCard(string id, string toolName, JsonElement args, bool restampStarted = false)
    {
        ReadGroupNeighbor neighbor = _stream.IsKnownCard(id) ? ReadGroupNeighbor.None : CurrentNeighbor();
        ToolCardEnsureResult result = _stream.EnsureCard(id, toolName, args, restampStarted, neighbor);
        ApplyEnsure(id, result);
    }

    /// <summary>Returns the live card, creating and appending it on first sight.</summary>
    public void EnsureCard(string id, string toolName, string? argsSummary, string? argsFull = null, bool restampStarted = false)
    {
        ReadGroupNeighbor neighbor = _stream.IsKnownCard(id) ? ReadGroupNeighbor.None : CurrentNeighbor();
        ToolCardEnsureResult result = _stream.EnsureCard(id, toolName, argsSummary, argsFull, restampStarted, neighbor);
        ApplyEnsure(id, result);
    }

    private void ApplyEnsure(string id, ToolCardEnsureResult result)
    {
        if (!result.Created)
        {
            if (result.Restamped)
            {
                _startedMs[id] = NowMs;
            }

            return;
        }

        _startedMs[id] = NowMs;
        var block = new ToolCallBlock(result.Card);
        _views[id] = block;
        switch (result.Placement)
        {
            case ToolCardPlacement.AppendTaskCard:
                ICollapsibleChatBlock taskCard = block;
                taskCard.MaxBodyLines = 0;
                _panel.Timeline.Append(block);
                _panel.Timeline.MarkLastDirty();
                break;
            case ToolCardPlacement.JoinReadGroup:
                if (result.GroupId is { } joinGroupId && _groupViews.TryGetValue(joinGroupId, out ReadGroupBlock? joinGroup))
                {
                    joinGroup.AttachMember(block);
                }

                _panel.Timeline.MarkLastDirty();
                break;
            case ToolCardPlacement.CreateReadGroup:
                if (result.Group is { } groupState && result.GroupId is { } newGroupId && result.PreviousCardId is { } previousId)
                {
                    var groupBlock = new ReadGroupBlock(groupState);
                    if (_views.TryGetValue(previousId, out ToolCallBlock? previous))
                    {
                        groupBlock.AttachMember(previous);
                        _panel.Timeline.Replace(previous, groupBlock);
                    }
                    else
                    {
                        _panel.Timeline.Append(groupBlock);
                    }

                    groupBlock.AttachMember(block);
                    _groupViews[newGroupId] = groupBlock;
                    _panel.Timeline.MarkLastDirty();
                }

                break;
            default:
                _panel.Timeline.Append(block);
                _panel.Timeline.MarkLastDirty();
                break;
        }

        _controller.Publish();
    }

    private ReadGroupNeighbor CurrentNeighbor()
    {
        var timeline = _panel.Timeline;
        if (timeline.Count == 0)
        {
            return ReadGroupNeighbor.None;
        }

        var last = timeline.BlockAt(timeline.Count - 1);
        if (last is ReadGroupBlock group)
        {
            return ReadGroupNeighbor.OfGroup(group.Id);
        }

        if (last is ToolCallBlock card && ReadGroupState.IsReadOnlyTool(card.Info.ToolName))
        {
            return ReadGroupNeighbor.OfReadOnlyCard(card.Info.Id, card.Info.ToolName);
        }

        return new ReadGroupNeighbor(ReadGroupNeighborKind.Other);
    }

    /// <summary>Agent-level error rendered through the same card component.</summary>
    public void CompleteError(string id, string toolName, string summary, string output)
    {
        ToolCardErrorResult result = _stream.CompleteError(id, toolName, summary, output);
        if (result.NewCard is { } created && created.Created)
        {
            _startedMs[id] = NowMs;
            var block = new ToolCallBlock(created.Card);
            if (created.Placement == ToolCardPlacement.AppendTaskCard)
            {
                ICollapsibleChatBlock taskCard = block;
                taskCard.MaxBodyLines = 0;
            }

            _views[id] = block;
            _panel.Timeline.Append(block);
            _panel.Timeline.MarkLastDirty();
        }

        if (!result.Handled || result.Card is null)
        {
            _controller.Publish();
            return;
        }

        _startedMs.Remove(id);
        MarkDirty(id);
        _controller.Publish();
    }

    /// <summary>Ends every still-open card in the given terminal state.</summary>
    public int StopRunningCalls(ToolCallState terminal, string reason)
    {
        IReadOnlyList<ToolCallCardState> stopped = _stream.StopRunningCalls(terminal, reason);
        for (int i = 0; i < stopped.Count; i++)
        {
            string id = stopped[i].Info.Id;
            _startedMs.Remove(id);
            MarkDirty(id);
        }

        if (stopped.Count > 0)
        {
            _childStartedMs.Clear();
            _panel.Timeline.MarkViewportWide();
        }

        _controller.Publish();
        return stopped.Count;
    }

    /// <summary>Completes one tool call with its result.</summary>
    public void CompleteCard(ToolExecutionEndEvent e)
    {
        TimeSpan elapsed = ElapsedFor(e.ToolCallId);
        ToolCardCompletionResult result = _stream.CompleteCard(e.ToolCallId, e.Result, elapsed);
        _startedMs.Remove(e.ToolCallId);
        if (!result.Handled || result.Card is null)
        {
            return;
        }

        MarkDirty(e.ToolCallId);

        if (!result.TaskFinished && e.Result.Attachments is { Count: > 0 } attachments)
        {
            for (int i = 0; i < attachments.Count; i++)
            {
                FileAttachment att = attachments[i];
                if (MimeTypes.IsImage(att.MimeType))
                {
                    _images.AppendImageCard(att.Path, att.MimeType, att.Data.Length, att.Data);
                }
            }
        }

        _controller.Publish();
    }

    private TimeSpan ElapsedFor(string id)
    {
        if (!_startedMs.TryGetValue(id, out long startedMs))
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromMilliseconds(Math.Max(0, NowMs - startedMs));
    }

    private void MarkDirty(string id)
    {
        if (_views.TryGetValue(id, out ToolCallBlock? block))
        {
            _panel.Timeline.MarkDirty(block);
        }

        _panel.Timeline.MarkViewportWide();
    }

    /// <summary>Drops every separate <c>task</c> tool card from the feed and its tracking state.</summary>
    public void RemoveTaskCards()
    {
        _ = _stream.RemoveTaskCards();
        _childStartedMs.Clear();
        var timeline = _panel.Timeline;
        for (int i = timeline.Count - 1; i >= 0; i--)
        {
            if (timeline.BlockAt(i) is ToolCallBlock block && IsTaskTool(block.Info.ToolName))
            {
                _ = timeline.Remove(block);
            }
        }

        List<string>? stale = null;
        foreach (KeyValuePair<string, ToolCallBlock> pair in _views)
        {
            if (IsTaskTool(pair.Value.Info.ToolName))
            {
                (stale ??= []).Add(pair.Key);
            }
        }

        if (stale is not null)
        {
            for (int i = 0; i < stale.Count; i++)
            {
                _views.Remove(stale[i]);
                _startedMs.Remove(stale[i]);
            }
        }

        _controller.Publish();
    }

    /// <summary>True while a <c>task</c> card is live on the feed.</summary>
    public bool TryGetRunningTask(out string taskCallId) => _stream.TryGetRunningTask(out taskCallId);

    /// <summary>True when <paramref name="id" /> already owns a timeline card.</summary>
    public bool IsKnownCard(string id) => _stream.IsKnownCard(id);

    /// <summary>Child sub-agent session announced itself on the running task card.</summary>
    public void NoteSubagentStart(string taskId, string sessionId)
    {
        if (_stream.NoteSubagentStart(taskId, sessionId))
        {
            _panel.Timeline.MarkLastDirty();
            _controller.Publish();
        }
    }

    /// <summary>A child tool started inside the task window.</summary>
    public void NoteTaskChildStart(string taskId, string childId, string toolName, string? summary)
    {
        if (_stream.IsKnownCard(taskId))
        {
            _childStartedMs[childId] = NowMs;
        }

        if (_stream.NoteTaskChildStart(taskId, childId, toolName, summary))
        {
            _panel.Timeline.MarkLastDirty();
            _controller.Publish();
        }
    }

    /// <summary>Closes one child transcript line; false when the child was never tracked.</summary>
    public bool NoteTaskChildEnd(string taskId, string childId, bool isError)
    {
        long started = _childStartedMs.Remove(childId, out long at) ? at : NowMs;
        TimeSpan elapsed = TimeSpan.FromMilliseconds(Math.Max(0, NowMs - started));
        bool tracked = _stream.NoteTaskChildEnd(taskId, childId, isError, elapsed);
        if (tracked && _stream.IsKnownCard(taskId))
        {
            _panel.Timeline.MarkLastDirty();
            _controller.Publish();
        }

        return tracked;
    }

    /// <summary>A retry scheduled inside the task window.</summary>
    public void NoteTaskRetry(string taskId, int attempt, int maxAttempts)
    {
        if (_stream.NoteTaskRetry(taskId, attempt, maxAttempts))
        {
            _panel.Timeline.MarkLastDirty();
            _controller.Publish();
        }
    }

    /// <summary>Buffers one child text delta for the expand transcript.</summary>
    public void AppendTaskText(string taskId, string text) => _stream.AppendTaskText(taskId, text);

    /// <summary>Flushes buffered child text as one transcript paragraph.</summary>
    public void FlushTaskText(string taskId)
    {
        if (_stream.FlushTaskText(taskId))
        {
            _panel.Timeline.MarkLastDirty();
            _controller.Publish();
        }
    }

    /// <summary>Toggles the expanded state of one tool card by id (feed Enter path).</summary>
    public bool ToggleToolCard(string toolCallId)
    {
        if (string.IsNullOrEmpty(toolCallId))
        {
            return false;
        }

        var timeline = _panel.Timeline;
        for (int i = 0; i < timeline.Count; i++)
        {
            if (timeline.BlockAt(i) is ToolCallBlock card
                && string.Equals(card.Info.Id, toolCallId, StringComparison.Ordinal))
            {
                card.ToggleExpanded();
                timeline.MarkDirty(card);
                timeline.MarkViewportWide();
                _controller.Publish();
                return true;
            }

            if (timeline.BlockAt(i) is ReadGroupBlock group
                && (string.Equals(group.Id, toolCallId, StringComparison.Ordinal) || group.ContainsMember(toolCallId)))
            {
                group.ToggleExpanded();
                timeline.MarkDirty(group);
                timeline.MarkViewportWide();
                _controller.Publish();
                return true;
            }
        }

        return false;
    }

    /// <summary>Routes a plain Enter or Space press to the newest collapsible block on the feed.</summary>
    public bool TryRouteToolCardKey(in KeyEvent key)
    {
        if (key.EventType is not (KeyEventType.Press or KeyEventType.Repeat)
            || !key.Modifiers.IsUnmodified())
        {
            return false;
        }

        bool isEnter = key.Key == KeyCode.Enter;
        bool isSpace = key.Key == KeyCode.Char && key.Character == new Rune(' ');
        if (!isEnter && !isSpace)
        {
            return false;
        }

        var timeline = _panel.Timeline;
        int width = CurrentLayoutWidth();
        int viewportH = _panel.Rect.Height;
        for (int i = timeline.Count - 1; i >= 0; i--)
        {
            if (timeline.BlockAt(i) is ICollapsibleChatBlock collapsible
                && collapsible.HasCollapsibleContent(width)
                && IsVisible(i, viewportH))
            {
                collapsible.ToggleExpanded();
                timeline.MarkDirty(collapsible);
                timeline.MarkViewportWide();
                _controller.Publish();
                return true;
            }
        }

        return false;
    }

    private int CurrentLayoutWidth()
    {
        int width = _panel.Timeline.VirtualSize.Width;
        if (width <= 0)
        {
            width = _panel.Rect.Width;
        }

        return width > 0 ? width : 80;
    }

    private bool IsVisible(int index, int viewportH)
    {
        if (viewportH <= 0)
        {
            return true;
        }

        var (first, last) = _panel.Timeline.VisibleRange(viewportH);
        return first < 0 || (index >= first && index <= last);
    }

    /// <summary>Expands or collapses every eligible collapsible block on the feed.</summary>
    public int SetAllExpanded(bool expanded)
    {
        var timeline = _panel.Timeline;
        int width = CurrentLayoutWidth();
        int changed = 0;
        int firstChanged = -1;
        for (int i = 0; i < timeline.Count; i++)
        {
            if (timeline.BlockAt(i) is ICollapsibleChatBlock collapsible
                && collapsible.HasCollapsibleContent(width)
                && collapsible.IsExpanded != expanded)
            {
                collapsible.SetExpanded(expanded);
                if (firstChanged < 0)
                {
                    firstChanged = i;
                }

                changed++;
            }
        }

        if (changed > 0)
        {
            timeline.MarkDirty(timeline.BlockAt(firstChanged));
            timeline.MarkViewportWide();
            _controller.Publish();
        }

        return changed;
    }

    /// <summary>Routes a plain Enter press to the newest image block so the host can open the zoom viewer.</summary>
    public ImageBlock? TryOpenImageViewer(in KeyEvent key)
    {
        if (key.EventType is not (KeyEventType.Press or KeyEventType.Repeat)
            || !key.Modifiers.IsUnmodified()
            || key.Key != KeyCode.Enter)
        {
            return null;
        }

        return NewestImageBlock();
    }

    /// <summary>Newest image block in the feed, or null.</summary>
    public ImageBlock? NewestImageBlock()
    {
        var timeline = _panel.Timeline;
        for (int i = timeline.Count - 1; i >= 0; i--)
        {
            if (timeline.BlockAt(i) is ImageBlock image)
            {
                return image;
            }
        }

        return null;
    }

    /// <summary>Routes a left-button press/click on a collapsible block's header to expand/collapse.</summary>
    public bool TryRouteToolCardClick(in Input.MouseEvent mouse)
    {
        if (mouse.Type is not (Input.MouseEventType.Press or Input.MouseEventType.Click)
            || mouse.Button != Input.MouseButton.Left)
        {
            return false;
        }

        var timeline = _panel.Timeline;
        int viewportH = _panel.Rect.Height;
        for (int i = timeline.Count - 1; i >= 0; i--)
        {
            if (timeline.BlockAt(i) is ICollapsibleChatBlock collapsible
                && IsVisible(i, viewportH)
                && collapsible.TryHitHeader(mouse.Column, mouse.Row))
            {
                collapsible.ToggleExpanded();
                timeline.MarkDirty(collapsible);
                timeline.MarkViewportWide();
                _controller.Publish();
                return true;
            }
        }

        return false;
    }
}
