using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
/// Tool-card lifecycle extracted from <see cref="ChatScreenBridge"/> (#172):
/// live card tracking, completion with duration + unified diff, result image
/// attachments, expand/collapse routing and args shaping. Render-thread only;
/// the bridge owns the clock and mirrors the last frame tick into
/// <see cref="NowMs"/>.
/// </summary>
internal sealed class ToolCardTracker
{
    private readonly ChatTimelinePanel _panel;
    private readonly Dictionary<string, ToolCard> _cards = new(StringComparer.Ordinal);
    private readonly Queue<ChatScreenBridge.InlineImage> _pendingImages = new();

    /// <summary>Last frame-loop tick (mirrors the bridge clock).</summary>
    public long NowMs { get; set; }

    public ToolCardTracker(ChatTimelinePanel panel)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
    }

    private sealed class ToolCard
    {
        public required ToolCallBlock Block { get; init; }
        public long StartedMs { get; set; } = long.MinValue;
    }

    /// <summary>Tool name carrying a sub-agent run ([UX5] #265).</summary>
    internal static readonly ToolName TaskToolName = WellKnownTools.Task;

    internal static bool IsTaskTool(string toolName) =>
        string.Equals(toolName, TaskToolName, StringComparison.Ordinal);

    /// <summary>Shell tools collapse to the output tail (O11 #1180, opencode
    /// <c>collapseShellOutput</c>): 2 lines for the command, tail for the
    /// output via <c>collapseTail</c>. The card owns the geometry
    /// (<see cref="Widgets.ToolCallBlock"/>) — this is the tracker-side
    /// routing predicate so completion paths can tell a tail card apart from
    /// a head card without reaching into the widget.</summary>
    internal static bool IsShellCollapseTool(string toolName) =>
        Widgets.ToolCallBlock.IsShellTool(toolName);

    private const int MaxTranscriptChars = 8000;
    private const int MaxTranscriptLines = 200;
    private const string TranscriptTruncatedMarker = "…[transcript truncated]";
    private const string TranscriptSeparator = "\n───\n";

    /// <summary>Live display state of one running <c>task</c> card ([UX5] #265):
    /// child-tool tallies for the finish suffix, the currently running child
    /// (or retry) for the live header suffix, and the buffered child
    /// transcript revealed on expand. The child run itself is untouched —
    /// this only observes bus events.</summary>
    private sealed class TaskState
    {
        public int CompletedChildCalls;
        public readonly Dictionary<string, ChildRun> Running = new(StringComparer.Ordinal);
        public string LastChildTool = string.Empty;
        public int? RetryAttempt;
        public int? RetryMax;
        public readonly StringBuilder Transcript = new();
        public int TranscriptLines;
        public bool TranscriptTruncated;
        public readonly StringBuilder PendingText = new();
    }

    private sealed record ChildRun(string ToolName, string Summary, long StartedMs);

    private readonly Dictionary<string, TaskState> _tasks = new(StringComparer.Ordinal);

    /// <summary>Returns the live card, creating and appending it on first sight.
    /// With <paramref name="restampStarted"/> the start timestamp is refreshed
    /// even for an existing card (ToolExecutionStart arrives after
    /// ToolCallStart, and durations measure from execution).</summary>
    public void EnsureCard(string id, string toolName, JsonElement args, bool restampStarted = false)
    {
        // #1139: the LLM's ToolCallStart opens the card BEFORE the tool runs,
        // so by the time the ToolExecutionStart arrives (with the args) the
        // card is already there — and the string overload below discards the
        // shaped args for a card that exists. Shaping them anyway materialized
        // the args JSON (GetRawText) plus the summary on EVERY tool call, for
        // a result nobody reads. Same card, same args, no copy.
        if (_cards.TryGetValue(id, out var existing))
        {
            if (restampStarted)
            {
                existing.StartedMs = NowMs;
            }

            return;
        }

        ShapeArgs(args, out string summary, out string full);
        EnsureCard(id, toolName, summary, full, restampStarted);
    }

    /// <summary>Returns the live card, creating and appending it on first sight.
    /// With <paramref name="restampStarted"/> the start timestamp is refreshed
    /// even for an existing card (ToolExecutionStart arrives after
    /// ToolCallStart, and durations measure from execution).</summary>
    public void EnsureCard(string id, string toolName, string? argsSummary, string? argsFull = null, bool restampStarted = false)
    {
        if (_cards.TryGetValue(id, out var existing))
        {
            if (restampStarted)
            {
                existing.StartedMs = NowMs;
            }

            return;
        }

        var block = new ToolCallBlock(new ToolCallInfo(id, toolName, argsSummary ?? string.Empty, ArgsFull: argsFull));
        if (IsTaskTool(toolName))
        {
            // [UX5] #265 + PRIM1d #294: a task card is always exactly one
            // collapsed line — the live suffix in the header carries progress,
            // the full child transcript waits in the expanded body. Collapse
            // state lives on ICollapsibleChatBlock (zero budget = pure
            // one-liner, see ClampedBodyLineCount).
            ICollapsibleChatBlock collapsible = block;
            collapsible.MaxBodyLines = 0;
            _tasks.TryAdd(id, new TaskState());
        }
        else if (ReadGroupBlock.IsReadOnlyTool(toolName))
        {
            // [UX3] #263: consecutive read-only context tools coalesce into
            // one "gathered context" group line (opencode pattern) instead of
            // N cards. Single reads stay plain ToolCallBlocks.
            EnsureReadCard(id, block);
            return;
        }

        _panel.Timeline.Append(block);
        _panel.Timeline.MarkLastDirty();
        var card = new ToolCard { Block = block, StartedMs = NowMs };
        _cards[id] = card;
    }

    // ── Read group ([UX3] #263) ────────────────────────────────────────────
    // Consecutive read-only context tools (read/glob/grep/ls/tree/ripgrep)
    // share one "gathered context" group line: the second adjacent read-only
    // card converts the pair into a ReadGroupBlock (in-place Replace — no
    // timeline removal needed), further adjacent ones extend it. Any other
    // block (tool card, text, gate) breaks the run. Members stay tracked in
    // _cards by id, so completion, durations and toggle routing work unchanged.

    private int _readGroupSeq;

    private string NewReadGroupId() => $"readgroup-{_readGroupSeq++}";

    private void EnsureReadCard(string id, ToolCallBlock block)
    {
        var tl = _panel.Timeline;
        if (tl.Count > 0)
        {
            var last = tl.BlockAt(tl.Count - 1);
            if (last is ReadGroupBlock group)
            {
                group.AddMember(block);
                _cards[id] = new ToolCard { Block = block, StartedMs = NowMs };
                tl.MarkLastDirty();
                return;
            }

            if (last is ToolCallBlock lastCard && ReadGroupBlock.IsReadOnlyTool(lastCard.Info.ToolName))
            {
                var merged = new ReadGroupBlock(NewReadGroupId());
                merged.AddMember(lastCard);
                merged.AddMember(block);
                tl.Replace(last, merged);
                _cards[id] = new ToolCard { Block = block, StartedMs = NowMs };
                tl.MarkLastDirty();
                return;
            }
        }

        tl.Append(block);
        tl.MarkLastDirty();
        _cards[id] = new ToolCard { Block = block, StartedMs = NowMs };
    }

    /// <summary>Agent-level error rendered through the same collapsible
    /// card component as tool calls: error-glyph header with the short
    /// blurb, collapsed by default, Enter/click expands the full text.
    /// No <see cref="ToolExecutionEndEvent" /> is fabricated — completion
    /// lands directly on the block.</summary>
    public void CompleteError(string id, string toolName, string summary, string output)
    {
        EnsureCard(id, toolName, summary, argsFull: output);
        if (!_cards.TryGetValue(id, out var card))
        {
            return;
        }

        // [UX5] #265: a failed task keeps its transcript + tally, collapsed.
        if (_tasks.TryGetValue(id, out var taskState))
        {
            FinishTaskCard(id, taskState, output, isError: true, duration: TimeSpan.Zero, diffText: null);
            return;
        }

        card.Block.State.Complete(new ToolResultBody(output, true, TimeSpan.Zero));
        // PRIM1d #294: error cards collapse through the ICollapsibleChatBlock
        // mixin (default budget) — Enter/click expands the full text.
        ICollapsibleChatBlock errorCard = card.Block;
        errorCard.SetExpanded(false);
        _cards.Remove(id);
        // #1137: the completed card is not necessarily the tail (an approval
        // gate may follow it) — re-measure its own slot, not the last one.
        _panel.Timeline.MarkDirty(card.Block);
        _panel.Timeline.MarkViewportWide();
    }

    /// <summary>
    /// Ends every still-open card in <paramref name="terminal"/>. Used when a
    /// run is cancelled: the agent publishes no
    /// <see cref="ToolExecutionEndEvent" /> for the call it aborts, so without
    /// this sweep the card keeps its running glyph and never stops (#567).
    /// Completed cards are untouched (their result already won), and each
    /// stopped card keeps the idempotence contract — a late end event is a
    /// no-op. Returns the number of cards stopped.
    /// </summary>
    public int StopRunningCalls(ToolCallState terminal, string reason)
    {
        int stopped = 0;
        foreach (var (id, card) in _cards)
        {
            if (card.Block.State.Status.IsTerminal())
            {
                continue;
            }

            card.Block.State.Stop(terminal, reason);
            stopped++;
            // #1137: a stopped card is not necessarily the tail — re-measure
            // its own slot (heights), the viewport-wide pass below repaints.
            _panel.Timeline.MarkDirty(card.Block);

            // [UX5] #265: a task card carries its transcript + tally in the
            // suffix; clearing it stops the header from claiming live progress
            // for a run that no longer exists.
            if (_tasks.Remove(id))
            {
                card.Block.LiveSuffix = null;
                card.Block.LiveSuffixIsError = false;
                ICollapsibleChatBlock taskCard = card.Block;
                taskCard.SetExpanded(false);
            }
        }

        if (stopped > 0)
        {
            _panel.Timeline.MarkViewportWide();
        }

        return stopped;
    }

    public void CompleteCard(ToolExecutionEndEvent e)
    {
        // [UX5] #265: the task's own end composes the transcript + tally.
        if (_tasks.TryGetValue(e.ToolCallId, out var taskState))
        {
            FinishTaskCard(e.ToolCallId, taskState, e.Result.Output, e.Result.IsError, duration: null, diffText: TryExtractDiff(e.Result));
            return;
        }

        if (!_cards.TryGetValue(e.ToolCallId, out var card))
        {
            return;
        }

        long startedAt = card.StartedMs > long.MinValue ? card.StartedMs : NowMs;
        long durationMs = Math.Max(0, NowMs - startedAt);
        _ = TryExtractDiffParts(e.Result, out string? diffHeader, out string? diffText);
        if (diffText is null
            && string.Equals(card.Block.Info.ToolName, WellKnownTools.Write, StringComparison.Ordinal)
            && TrySynthesizeWriteDiff(card.Block.Info, e.Result.Output, out diffHeader, out diffText))
        {
            // Write has no diff in its output; the args carry the new content.
        }

        card.Block.State.Complete(new ToolResultBody(
            e.Result.Output,
            e.Result.IsError,
            TimeSpan.FromMilliseconds(durationMs),
            diffText,
            diffHeader));
        _cards.Remove(e.ToolCallId);

        // Вложенные изображения результата — карточки в таймлайне следом за тулом.
        if (e.Result.Attachments is { Count: > 0 } attachments)
        {
            foreach (var att in attachments)
            {
                if (MimeTypes.IsImage(att.MimeType))
                {
                    AppendImageCard(att.Path, att.MimeType, att.Data.Length, att.Data);
                }
            }
        }

        // #1137: the completed card is not necessarily the tail (an approval
        // gate may follow it) — re-measure its own slot, not the last one.
        // Complete() grows the card from 1 row to header + body; without this
        // the layout keeps the pre-body measurement and the body never paints.
        _panel.Timeline.MarkDirty(card.Block);
        _panel.Timeline.MarkViewportWide();
    }

    public void AppendImageCard(string path, string mime, long sizeBytes, byte[]? data)
    {
        // #387: sample the timeline's inline-image capability at construction so
        // the block reserves graphic height only when it will actually draw one.
        // A text-only session (pipes, CI, tmux/screen) then reserves the
        // two-line card exactly as before — no hole in the feed.
        bool graphics = _panel.Timeline.InlineImages is { Enabled: true };
        _panel.Timeline.Append(new ImageBlock(path, mime, sizeBytes, data, graphics));
        if (data is { Length: > 0 })
        {
            // Inline-image hand-off (osc-sprint §1337): the host frame loop
            // drains payloads and emits them through the terminal backend —
            // the tracker itself never touches I/O.
            _pendingImages.Enqueue(new ChatScreenBridge.InlineImage(path, mime, data));
        }
    }

    /// <summary>Dequeues the next image attachment awaiting inline emission
    /// (kitty APC / OSC 1337 per terminal capability); false when drained.</summary>
    public bool TryTakePendingImage(out ChatScreenBridge.InlineImage image) => _pendingImages.TryDequeue(out image!);

    // ── Task cards ([UX5] #265) ────────────────────────────────────────────

    /// <summary>Drops every separate <c>task</c> tool card from the feed and
    /// its tracking state. Sub-agent work is rendered by the unified live
    /// subagents card, so the task card would be a duplicate representation.</summary>
    public void RemoveTaskCards()
    {
        var timeline = _panel.Timeline;
        for (int i = timeline.Count - 1; i >= 0; i--)
        {
            if (timeline.BlockAt(i) is ToolCallBlock block && IsTaskTool(block.Info.ToolName))
            {
                _ = timeline.Remove(block);
            }
        }

        _tasks.Clear();
        List<string>? ids = null;
        foreach (var (id, card) in _cards)
        {
            if (IsTaskTool(card.Block.Info.ToolName))
            {
                (ids ??= []).Add(id);
            }
        }

        if (ids is not null)
        {
            for (int i = 0; i < ids.Count; i++)
            {
                _cards.Remove(ids[i]);
            }
        }
    }

    /// <summary>True while a <c>task</c> card is live on the feed.</summary>
    public bool TryGetRunningTask(out string taskCallId)
    {
        foreach (var (id, card) in _cards)
        {
            if (IsTaskTool(card.Block.Info.ToolName))
            {
                taskCallId = id;
                return true;
            }
        }

        taskCallId = string.Empty;
        return false;
    }

    /// <summary>True when <paramref name="id"/> already owns a timeline card
    /// (lets the bridge tell a retrying parent tool apart from a retrying
    /// child tool — children never open their own cards).</summary>
    public bool IsKnownCard(string id) => _cards.ContainsKey(id);

    /// <summary>Child sub-agent session announced itself — never a timeline
    /// block of its own, just a transcript header line on the task card.</summary>
    public void NoteSubagentStart(string taskId, string sessionId)
    {
        if (_tasks.TryGetValue(taskId, out var ts))
        {
            AppendTranscript(ts, $"◇ sub-agent {ShortId(sessionId)} started");
            RefreshTaskSuffix(taskId, ts);
        }
    }

    /// <summary>A child tool started inside the task window: no card of its
    /// own — it becomes the live header suffix and (on end) one transcript
    /// line.</summary>
    public void NoteTaskChildStart(string taskId, string childId, string toolName, string? summary)
    {
        if (!_tasks.TryGetValue(taskId, out var ts))
        {
            return;
        }

        FlushPendingText(ts);
        ts.Running[childId] = new ChildRun(toolName, summary ?? string.Empty, NowMs);
        ts.LastChildTool = toolName;
        ts.RetryAttempt = null;
        ts.RetryMax = null;
        RefreshTaskSuffix(taskId, ts);
    }

    /// <summary>Closes one child transcript line (<c>⚙ tool args → ok · 12ms</c>).
    /// False when the child was never tracked — the caller then falls back to
    /// the ordinary card path.</summary>
    public bool NoteTaskChildEnd(string taskId, string childId, bool isError)
    {
        if (!_tasks.TryGetValue(taskId, out var ts) || !ts.Running.Remove(childId, out var run))
        {
            return false;
        }

        FlushPendingText(ts);
        long durationMs = Math.Max(0, NowMs - run.StartedMs);
        string outcome = isError ? "error" : "ok";
        string duration = ToolResultBody.FormatDuration(TimeSpan.FromMilliseconds(durationMs));
        AppendTranscript(ts, string.IsNullOrEmpty(run.Summary)
            ? $"⚙ {run.ToolName} → {outcome} · {duration}"
            : $"⚙ {run.ToolName} {run.Summary} → {outcome} · {duration}");
        ts.CompletedChildCalls++;
        ts.RetryAttempt = null;
        ts.RetryMax = null;
        RefreshTaskSuffix(taskId, ts);
        return true;
    }

    /// <summary>A retry scheduled inside the task window — red suffix
    /// (<c>↻ read 1/3</c>) plus a transcript marker.</summary>
    public void NoteTaskRetry(string taskId, int attempt, int maxAttempts)
    {
        if (!_tasks.TryGetValue(taskId, out var ts))
        {
            return;
        }

        ts.RetryAttempt = attempt;
        ts.RetryMax = maxAttempts;
        AppendTranscript(ts, ts.LastChildTool.Length > 0
            ? $"↻ retry {attempt}/{maxAttempts} {ts.LastChildTool}"
            : $"↻ retry {attempt}/{maxAttempts}");
        RefreshTaskSuffix(taskId, ts);
    }

    /// <summary>Buffers one child text delta for the expand transcript —
    /// flushed as a paragraph on the next child boundary.</summary>
    public void AppendTaskText(string taskId, string text)
    {
        if (string.IsNullOrEmpty(text) || !_tasks.TryGetValue(taskId, out var ts) || ts.TranscriptTruncated)
        {
            return;
        }

        int room = MaxTranscriptChars - ts.Transcript.Length - ts.PendingText.Length;
        if (room <= 0)
        {
            MarkTranscriptTruncated(ts);
            return;
        }

        ts.PendingText.Append(text.Length <= room ? text : text[..room]);
        if (text.Length > room)
        {
            MarkTranscriptTruncated(ts);
        }
    }

    /// <summary>Flushes buffered child text as one transcript paragraph.</summary>
    public void FlushTaskText(string taskId)
    {
        if (_tasks.TryGetValue(taskId, out var ts))
        {
            FlushPendingText(ts);
            RefreshTaskSuffix(taskId, ts);
        }
    }

    private void FinishTaskCard(string taskId, TaskState ts, string output, bool isError, TimeSpan? duration, string? diffText)
    {
        if (!_cards.TryGetValue(taskId, out var card))
        {
            _tasks.Remove(taskId);
            return;
        }

        FlushPendingText(ts);
        TimeSpan elapsed = duration ?? (card.StartedMs > long.MinValue
            ? TimeSpan.FromMilliseconds(Math.Max(0, NowMs - card.StartedMs))
            : TimeSpan.Zero);
        string body = ts.Transcript.Length > 0
            ? ts.Transcript.ToString().TrimEnd('\n') + TranscriptSeparator + output
            : output;
        card.Block.State.Complete(new ToolResultBody(body, isError, elapsed, diffText));
        card.Block.LiveSuffix = ts.CompletedChildCalls > 0
            ? $"· {ts.CompletedChildCalls} toolcall{(ts.CompletedChildCalls == 1 ? string.Empty : "s")}"
            : null;
        card.Block.LiveSuffixIsError = false;
        // PRIM1d #294: finished task cards collapse through the mixin —
        // transcript + tally wait in the expanded body.
        ICollapsibleChatBlock taskCard = card.Block;
        taskCard.SetExpanded(false);
        _cards.Remove(taskId);
        _tasks.Remove(taskId);
        // #1137: same as CompleteCard — the finished task card is not
        // necessarily the tail, so re-measure its own slot.
        _panel.Timeline.MarkDirty(card.Block);
        _panel.Timeline.MarkViewportWide();
    }

    private void RefreshTaskSuffix(string taskId, TaskState ts)
    {
        if (!_cards.TryGetValue(taskId, out var card))
        {
            return;
        }

        if (ts.RetryAttempt is { } attempt && ts.RetryMax is { } max)
        {
            string tool = ts.LastChildTool.Length > 0 ? ts.LastChildTool : TaskToolName.Value;
            card.Block.LiveSuffix = $"↻ {tool} {attempt}/{max}";
            card.Block.LiveSuffixIsError = true;
        }
        else if (ts.Running.Count == 1)
        {
            var run = ts.Running.Values.First();
            card.Block.LiveSuffix = string.IsNullOrEmpty(run.Summary)
                ? $"› {run.ToolName}"
                : $"› {run.ToolName} {TrimSuffix(run.Summary, 32)}";
            card.Block.LiveSuffixIsError = false;
        }
        else if (ts.Running.Count > 1)
        {
            card.Block.LiveSuffix = $"› {ts.LastChildTool} +{ts.Running.Count - 1}";
            card.Block.LiveSuffixIsError = false;
        }
        else if (ts.CompletedChildCalls > 0)
        {
            card.Block.LiveSuffix = $"· {ts.CompletedChildCalls} toolcall{(ts.CompletedChildCalls == 1 ? string.Empty : "s")}";
            card.Block.LiveSuffixIsError = false;
        }
        else
        {
            card.Block.LiveSuffix = null;
            card.Block.LiveSuffixIsError = false;
        }

        _panel.Timeline.MarkLastDirty();
    }

    private static void FlushPendingText(TaskState ts)
    {
        if (ts.PendingText.Length == 0)
        {
            return;
        }

        string text = ts.PendingText.ToString().Trim();
        ts.PendingText.Clear();
        if (text.Length > 0)
        {
            AppendTranscript(ts, text);
        }
    }

    private static void AppendTranscript(TaskState ts, string line)
    {
        if (ts.TranscriptTruncated)
        {
            return;
        }

        if (ts.TranscriptLines >= MaxTranscriptLines || ts.Transcript.Length + line.Length + 1 > MaxTranscriptChars)
        {
            MarkTranscriptTruncated(ts);
            return;
        }

        ts.Transcript.AppendLine(line);
        ts.TranscriptLines++;
    }

    private static void MarkTranscriptTruncated(TaskState ts)
    {
        if (ts.TranscriptTruncated)
        {
            return;
        }

        ts.TranscriptTruncated = true;
        ts.Transcript.AppendLine(TranscriptTruncatedMarker);
        ts.TranscriptLines++;
    }

    private static string TrimSuffix(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        return text[..(max - 1)] + "…";
    }

    private static string ShortId(string sessionId) =>
        sessionId.Length <= 8 ? sessionId : sessionId[..8];

    /// <summary>Typed-ish diff extraction (widgets §5): tools that attach a
    /// unified diff in Metadata win; otherwise a raw diff-shaped Output is
    /// used verbatim, then the embedded Edit/Patch diff blocks are normalized.</summary>
    internal static string? TryExtractDiff(ToolResult result) =>
        TryExtractDiffParts(result, out _, out string? diff) ? diff : null;

    internal static bool TryExtractDiffParts(ToolResult result, out string? header, out string? diff)
    {
        header = null;
        diff = null;
        if (result.Metadata is string meta && UnifiedDiffParser.LooksLikeDiff(meta))
        {
            diff = meta;
            return true;
        }

        string output = result.Output ?? string.Empty;
        if (UnifiedDiffParser.LooksLikeDiff(output))
        {
            diff = output;
            return true;
        }

        return TrySplitEmbeddedDiff(output, out header, out diff);
    }

    private static bool TrySplitEmbeddedDiff(string output, out string? header, out string? diff)
    {
        header = null;
        diff = null;
        if (string.IsNullOrEmpty(output))
        {
            return false;
        }

        string marker = "Diff (context):";
        int markerIndex = output.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            marker = "Patch preview:";
            markerIndex = output.IndexOf(marker, StringComparison.Ordinal);
        }

        if (markerIndex < 0)
        {
            return false;
        }

        int bodyStart = markerIndex + marker.Length;
        int markerLineEnd = output.IndexOf('\n', bodyStart);
        string head = (markerLineEnd < 0 ? output : output[..markerLineEnd]).TrimEnd();
        header = head.Length > 0 ? head : null;
        if (markerLineEnd < 0)
        {
            return false;
        }

        var body = new StringBuilder();
        bool hasHunk = false;
        int contextCount = 0;
        int addCount = 0;
        int deleteCount = 0;
        ReadOnlySpan<char> rest = output.AsSpan(markerLineEnd + 1);
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            ReadOnlySpan<char> rawLine = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];
            if (!rawLine.IsEmpty && rawLine[^1] == '\r')
            {
                rawLine = rawLine[..^1];
            }

            if (rawLine.IsEmpty)
            {
                continue;
            }

            if (rawLine.StartsWith("@@", StringComparison.Ordinal))
            {
                hasHunk = true;
                body.Append(rawLine).Append('\n');
                continue;
            }

            if (rawLine.StartsWith("  ", StringComparison.Ordinal))
            {
                contextCount++;
                body.Append(' ').Append(rawLine[2..]).Append('\n');
            }
            else if (rawLine.StartsWith("- ", StringComparison.Ordinal))
            {
                deleteCount++;
                body.Append('-').Append(rawLine[2..]).Append('\n');
            }
            else if (rawLine.StartsWith("+ ", StringComparison.Ordinal))
            {
                addCount++;
                body.Append('+').Append(rawLine[2..]).Append('\n');
            }
            else if (rawLine[0] is ' ' or '-' or '+')
            {
                char sign = rawLine[0];
                if (sign == ' ')
                {
                    contextCount++;
                }
                else if (sign == '-')
                {
                    deleteCount++;
                }
                else
                {
                    addCount++;
                }

                body.Append(rawLine).Append('\n');
            }
            else
            {
                break;
            }
        }

        if (body.Length == 0)
        {
            return false;
        }

        string text = body.ToString().TrimEnd('\n');
        if (!hasHunk)
        {
            int oldCount = contextCount + deleteCount;
            int newCount = contextCount + addCount;
            text = $"@@ -1,{oldCount} +1,{newCount} @@\n" + text;
        }

        diff = text;
        return true;
    }

    private static bool TrySynthesizeWriteDiff(
        ToolCallInfo info, string output, out string? header, out string? diff)
    {
        header = null;
        diff = null;
        if (string.IsNullOrWhiteSpace(info.ArgsFull) || info.ArgsFull[0] != '{')
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(info.ArgsFull);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("content", out JsonElement contentElement)
                || contentElement.ValueKind != JsonValueKind.String
                || contentElement.GetString() is not { Length: > 0 } content)
            {
                return false;
            }

            string path = root.TryGetProperty("path", out JsonElement pathElement)
                && pathElement.ValueKind == JsonValueKind.String
                ? pathElement.GetString() ?? "file"
                : info.FilePath ?? "file";
            string normalizedPath = path.Replace('\\', '/');
            int lineCount = 0;
            for (int i = 0; i < content.Length; i++)
            {
                if (content[i] == '\n')
                {
                    lineCount++;
                }
            }

            lineCount++;
            if (content.EndsWith('\n'))
            {
                lineCount--;
            }

            if (lineCount <= 0)
            {
                return false;
            }

            var builder = new StringBuilder();
            builder.Append("--- /dev/null\n+++ b/").Append(normalizedPath).Append('\n');
            builder.Append("@@ -0,0 +1,")
                .Append(lineCount.ToString(CultureInfo.InvariantCulture))
                .Append(" @@\n");
            ReadOnlySpan<char> rest = content.AsSpan();
            while (!rest.IsEmpty)
            {
                int nl = rest.IndexOf('\n');
                ReadOnlySpan<char> line = nl < 0 ? rest : rest[..nl];
                rest = nl < 0 ? default : rest[(nl + 1)..];
                if (!line.IsEmpty && line[^1] == '\r')
                {
                    line = line[..^1];
                }

                builder.Append('+').Append(line).Append('\n');
            }

            header = output?.TrimEnd();
            diff = builder.ToString().TrimEnd('\n');
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string Summarize(JsonElement args)
    {
        ShapeArgs(args, out string summary, out _);
        return summary;
    }

    /// <summary>Complete single-line args payload for the expanded card row (bounded for eviction accounting).</summary>
    internal static string FullArgs(JsonElement args)
    {
        ShapeArgs(args, out _, out string full);
        return full;
    }

    /// <summary>Args-shape caps (summary line vs expanded payload).</summary>
    private const int SummaryCap = 48;
    private const int FullArgsCap = 2000;

    /// <summary>Fused per-tool-start args shaping: one <c>GetRawText</c>
    /// materialization feeds both the header summary and the expanded payload.
    /// The previous shape called <c>GetRawText</c> twice (once per helper) plus
    /// up to three <c>Replace</c> temporaries per tool-call start event; this
    /// is one raw string plus one single-pass result per output. The transform
    /// is an exact port of the old chain — <c>'\n' → ' '</c>, one
    /// non-overlapping <c>"  " → " "</c> pass for the summary, truncate at
    /// <c>cap - 1</c> plus <c>"…"</c> — so card text is byte-identical.</summary>
    internal static void ShapeArgs(JsonElement args, out string summary, out string full)
    {
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            summary = string.Empty;
            full = string.Empty;
            return;
        }

        string raw = args.GetRawText();
        ReadOnlySpan<char> span = raw.AsSpan();
        full = SingleLine(span, collapseDoubleSpaces: false, cap: FullArgsCap, clean: raw);
        summary = SingleLine(span, collapseDoubleSpaces: true, cap: SummaryCap, clean: raw);
    }

    /// <summary>Single-pass single-line projection of <paramref name="span"/>
    /// with no intermediate strings. When nothing needs rewriting and the text
    /// fits, <paramref name="clean"/> (the already-materialized raw) is
    /// returned as-is — zero further allocation.</summary>
    private static string SingleLine(ReadOnlySpan<char> span, bool collapseDoubleSpaces, int cap, string clean)
    {
        int dirty = -1;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c == '\n'
                || (collapseDoubleSpaces && c == ' ' && i + 1 < span.Length && span[i + 1] == ' '))
            {
                dirty = i;
                break;
            }
        }

        if (dirty < 0)
        {
            return span.Length <= cap ? clean : clean[..(cap - 1)] + "…";
        }

        char[] buf = ArrayPool<char>.Shared.Rent(cap);
        try
        {
            int n = 0;
            char prev = '\0';
            bool justCollapsed = false;
            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i] == '\n' ? ' ' : span[i];
                if (collapseDoubleSpaces && c == ' ' && prev == ' ' && !justCollapsed)
                {
                    justCollapsed = true;
                    continue;
                }

                justCollapsed = false;
                if (n >= cap - 1)
                {
                    return new string(buf.AsSpan(0, n)) + "…";
                }

                buf[n++] = c;
                prev = c;
            }

            return new string(buf.AsSpan(0, n));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buf);
        }
    }

    /// <summary>
    /// Toggles the expanded state of one tool card by id (feed Enter path).
    /// Returns false when no card carries <paramref name="toolCallId"/>.
    /// </summary>
    public bool ToggleToolCard(string toolCallId)
    {
        if (string.IsNullOrEmpty(toolCallId))
        {
            return false;
        }

        var tl = _panel.Timeline;
        for (int i = 0; i < tl.Count; i++)
        {
            if (tl.BlockAt(i) is ToolCallBlock card
                && string.Equals(card.Info.Id, toolCallId, StringComparison.Ordinal))
            {
                card.ToggleExpanded();
                tl.MarkDirty(card);
                tl.MarkViewportWide();
                return true;
            }

            // [UX3] #263: a read group toggles by its own id or any member id.
            if (tl.BlockAt(i) is ReadGroupBlock group
                && (string.Equals(group.Id, toolCallId, StringComparison.Ordinal) || group.ContainsMember(toolCallId)))
            {
                group.ToggleExpanded();
                tl.MarkDirty(group);
                tl.MarkViewportWide();
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Routes a plain Enter or Space press to the newest collapsible block on
    /// the feed ([UX2] #262: single expand gesture — Enter/click/space —
    /// everywhere). Hosts call this after approval routing and before the
    /// composer so feed-Enter expands blocks while composer-Enter still submits
    /// — ordering stays host-side. Returns false when the key is not a plain
    /// Enter/Space press or the feed holds no collapsible block. Space arrives
    /// as <c>KeyCode.Char(' ')</c> (there is no dedicated Space code); the
    /// <c>ChatKeyMap</c> submit binding is untouched — this stays the single
    /// feed-level expand ingress, as before.
    /// </summary>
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

        var tl = _panel.Timeline;
        int width = CurrentLayoutWidth();
        int viewportH = _panel.Rect.Height;
        for (int i = tl.Count - 1; i >= 0; i--)
        {
            // [UX3] #263: ReadGroupBlock implements the mixin, so the generic
            // route covers tool cards and read groups alike. Skip blocks with
            // nothing hidden (short notices, empty cards) and rows scrolled off
            // the viewport so trailing system messages never steal Enter/Space.
            if (tl.BlockAt(i) is ICollapsibleChatBlock collapsible
                && collapsible.HasCollapsibleContent(width)
                && IsVisible(i, viewportH))
            {
                collapsible.ToggleExpanded();
                tl.MarkDirty(collapsible);
                tl.MarkViewportWide();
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
            return true; // host/tests that have not laid out the panel yet
        }

        var (first, last) = _panel.Timeline.VisibleRange(viewportH);
        return first < 0 || (index >= first && index <= last);
    }

    /// <summary>Expands or collapses every eligible collapsible block on the
    /// feed and returns how many changed state.</summary>
    public int SetAllExpanded(bool expanded)
    {
        var tl = _panel.Timeline;
        int width = CurrentLayoutWidth();
        int changed = 0;
        int firstChanged = -1;
        for (int i = 0; i < tl.Count; i++)
        {
            if (tl.BlockAt(i) is ICollapsibleChatBlock collapsible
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
            tl.MarkDirty(tl.BlockAt(firstChanged));
            tl.MarkViewportWide();
        }

        return changed;
    }

    /// <summary>
    /// Image rows are focusable (KILLER_FEATURES §2.7 Feature 12, issue #387):
    /// a plain Enter opens the fullscreen zoom viewer on the NEWEST image
    /// block, mirroring how the expand gesture targets the newest collapsible
    /// card. Returns the block to show, or null when the key is not a plain
    /// Enter or the feed holds no image row.
    ///
    /// <para>Ordering note: the host calls this BEFORE
    /// <see cref="TryRouteToolCardKey" />, so when an image row is the newer of
    /// the two it wins — a screenshot is the thing you asked to look at, the
    /// collapsible card beneath it is not.</para>
    /// </summary>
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

    /// <summary>
    /// Newest image block in the feed, or null — the "which picture does Enter
    /// open" lookup, split out so the host can wire the overlay without
    /// re-deriving the scan.
    /// </summary>
    public ImageBlock? NewestImageBlock()
    {
        var tl = _panel.Timeline;
        for (int i = tl.Count - 1; i >= 0; i--)
        {
            if (tl.BlockAt(i) is ImageBlock image)
            {
                return image;
            }
        }

        return null;
    }

    /// <summary>
    /// Routes a left-button press/click on a collapsible block's header to
    /// expand/collapse ([UX2] #262: single expand gesture — Enter/click/space —
    /// everywhere; mirrors approval-click routing).
    /// Returns false when the click lands outside every collapsible header —
    /// callers keep normal scroll/selection behavior.
    /// </summary>
    public bool TryRouteToolCardClick(in Input.MouseEvent mouse)
    {
        if (mouse.Type is not (Input.MouseEventType.Press or Input.MouseEventType.Click)
            || mouse.Button != Input.MouseButton.Left)
        {
            return false;
        }

        var tl = _panel.Timeline;
        int viewportH = _panel.Rect.Height;
        for (int i = tl.Count - 1; i >= 0; i--)
        {
            // [UX3] #263: group headers toggle like card headers via the mixin.
            // Skip rows scrolled outside the viewport so stale paint geometry
            // cannot claim a click on an off-screen block.
            if (tl.BlockAt(i) is ICollapsibleChatBlock collapsible
                && IsVisible(i, viewportH)
                && collapsible.TryHitHeader(mouse.Column, mouse.Row))
            {
                collapsible.ToggleExpanded();
                tl.MarkDirty(collapsible);
                tl.MarkViewportWide();
                return true;
            }
        }

        return false;
    }

    internal void QueuePendingImage(string path, string mime, byte[] data) =>
        _pendingImages.Enqueue(new ChatScreenBridge.InlineImage(path, mime, data));
}
