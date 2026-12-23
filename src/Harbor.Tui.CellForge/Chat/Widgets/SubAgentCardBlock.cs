using System.Globalization;
using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Collapsible live sub-agent card: every child in one card (parallel runs
///     included) with role, model, elapsed time, tokens/cost, the last three
///     tool calls, and a read-only transcript opened with Enter/click and
///     closed with Esc.
/// </summary>
public sealed class SubAgentCardBlock : ICollapsibleChatBlock
{
    private const int MaxRecentTools = 3;
    private const int MaxTranscriptLines = 200;
    private const int TranscriptWindowLines = 8;

    private readonly record struct RenderedLine(string Text, CellStyle Style);

    private sealed class ToolActivity
    {
        public string CallId = string.Empty;
        public string Name = string.Empty;
        public string? Summary;
        public bool IsDone;
        public bool IsError;
        public TimeSpan? Duration;
    }

    private sealed class Entry
    {
        public string SessionId = string.Empty;
        public string Role = "subagent";
        public string Model = string.Empty;
        public DateTimeOffset StartedAt;
        public DateTimeOffset? EndedAt;
        public SessionStatus Status = SessionStatus.Working;
        public int InputTokens;
        public int OutputTokens;
        public int StepInputTokens;
        public int StepOutputTokens;
        public decimal Cost;
        public bool CostKnown = true;
        public readonly List<ToolActivity> Tools = new();
        public readonly List<string> Transcript = new();
    }

    private readonly object _gate = new();
    private readonly List<Entry> _entries = new();
    private DateTimeOffset _now;
    private int _selected;
    private string? _transcriptSessionId;
    private int _transcriptScroll;
    private Rect? _lastPaintRect;
    private int _lastSkipRows;
    private readonly Dictionary<string, Rect> _rowRects = new(StringComparer.Ordinal);

    /// <summary>Stable card id for timeline routing.</summary>
    public string Id { get; }

    public SubAgentCardBlock(string id = "subagents")
    {
        Id = string.IsNullOrWhiteSpace(id) ? "subagents" : id;
        IsExpanded = true;
        MaxBodyLines = ICollapsibleChatBlock.DefaultUniversalBodyLines;
    }

    public string Kind => "sub-agent";

    public bool IsStreamContinuation => false;

    public int BudgetBytes
    {
        get
        {
            lock (_gate)
            {
                int size = 128;
                for (int i = 0; i < _entries.Count; i++)
                {
                    Entry entry = _entries[i];
                    size += (entry.Role.Length + entry.Model.Length) * 2;
                    for (int t = 0; t < entry.Tools.Count; t++)
                        size += (entry.Tools[t].Name.Length + (entry.Tools[t].Summary?.Length ?? 0)) * 2;
                    for (int l = 0; l < entry.Transcript.Count; l++)
                        size += entry.Transcript[l].Length * 2;
                }

                return size;
            }
        }
    }

    public int MaxBodyLines { get; set; }

    public bool IsExpanded { get; private set; }

    /// <summary>Number of child runs carried by this card.</summary>
    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>Number of child runs still working.</summary>
    public int RunningCount
    {
        get
        {
            lock (_gate)
            {
                int count = 0;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Status == SessionStatus.Working)
                    {
                        count++;
                    }
                }

                return count;
            }
        }
    }

    public bool IsTranscriptOpen
    {
        get { lock (_gate) return _transcriptSessionId is not null; }
    }

    public string? OpenTranscriptSessionId
    {
        get { lock (_gate) return _transcriptSessionId; }
    }

    public string? SelectedSessionId
    {
        get
        {
            lock (_gate)
            {
                Entry? selected = SelectedEntryLocked();
                return selected?.SessionId;
            }
        }
    }

    /// <summary>Session id when exactly one child is running; null otherwise.</summary>
    public string? SingleRunningSessionId
    {
        get
        {
            lock (_gate)
            {
                string? found = null;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Status != SessionStatus.Working)
                        continue;
                    if (found is not null)
                        return null;
                    found = _entries[i].SessionId;
                }

                return found;
            }
        }
    }

    public bool HasSubAgent(string sessionId)
    {
        lock (_gate)
            return FindEntryLocked(sessionId) is not null;
    }

    internal string? FirstRunningSessionId
    {
        get
        {
            lock (_gate)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Status == SessionStatus.Working)
                        return _entries[i].SessionId;
                }

                return null;
            }
        }
    }

    public void Refresh(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_entries.Count == 0 || now > _now)
                _now = now;
        }
    }

    public void StartSubAgent(
        string sessionId,
        string role,
        string model,
        DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            Entry? existing = FindEntryLocked(sessionId);
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(role))
                    existing.Role = role;
                if (!string.IsNullOrWhiteSpace(model))
                    existing.Model = model;
                if (existing.Status != SessionStatus.Working)
                {
                    existing.Status = SessionStatus.Working;
                    existing.EndedAt = null;
                }

                if (timestamp > _now)
                    _now = timestamp;
                return;
            }

            _entries.Add(new Entry
            {
                SessionId = sessionId,
                Role = string.IsNullOrWhiteSpace(role) ? "subagent" : role,
                Model = model,
                StartedAt = timestamp,
                Status = SessionStatus.Working
            });
            if (_entries.Count == 1)
            {
                _selected = 0;
                _now = timestamp;
            }
            else if (timestamp > _now)
            {
                _now = timestamp;
            }
        }
    }

    public void UpdateSubAgentStatus(string sessionId, SessionStatus status, DateTimeOffset? at = null)
    {
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.Status = status;
            if (status is SessionStatus.Done or SessionStatus.Error or SessionStatus.Aborted)
            {
                entry.EndedAt = timestamp < entry.StartedAt ? entry.StartedAt : timestamp;
            }
            else
            {
                entry.EndedAt = null;
            }

            if (timestamp > _now)
                _now = timestamp;
        }
    }

    public void CompleteSubAgent(string sessionId, SessionStatus status, DateTimeOffset? at = null)
    {
        UpdateSubAgentStatus(sessionId, status, at);
    }

    public void NoteToolStart(
        string sessionId,
        string toolName,
        string? summary = null,
        string? callId = null,
        DateTimeOffset? at = null)
    {
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            string id = callId ?? string.Empty;
            if (id.Length > 0)
            {
                for (int i = 0; i < entry.Tools.Count; i++)
                {
                    if (string.Equals(entry.Tools[i].CallId, id, StringComparison.Ordinal))
                    {
                        entry.Tools[i].Name = toolName;
                        entry.Tools[i].Summary = summary;
                        return;
                    }
                }
            }

            entry.Tools.Add(new ToolActivity
            {
                CallId = id,
                Name = toolName,
                Summary = summary
            });
            while (entry.Tools.Count > MaxRecentTools)
                entry.Tools.RemoveAt(0);
            if (timestamp > _now)
                _now = timestamp;
        }
    }

    public void NoteToolEnd(
        string sessionId,
        string? callId,
        bool isError,
        TimeSpan? duration = null,
        DateTimeOffset? at = null)
    {
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null || entry.Tools.Count == 0)
                return;
            ToolActivity? target = null;
            if (!string.IsNullOrEmpty(callId))
            {
                for (int i = entry.Tools.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(entry.Tools[i].CallId, callId, StringComparison.Ordinal))
                    {
                        target = entry.Tools[i];
                        break;
                    }
                }
            }

            if (target is null)
            {
                for (int i = entry.Tools.Count - 1; i >= 0; i--)
                {
                    if (!entry.Tools[i].IsDone)
                    {
                        target = entry.Tools[i];
                        break;
                    }
                }
            }

            target ??= entry.Tools[^1];
            target.IsDone = true;
            target.IsError = isError;
            target.Duration = duration;
            if (timestamp > _now)
                _now = timestamp;
        }
    }

    public void UpdateUsage(
        string sessionId,
        int inputTokens,
        int outputTokens,
        decimal? costUsd = null,
        bool costKnown = true)
    {
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.InputTokens = Math.Max(entry.InputTokens, Math.Max(0, inputTokens));
            entry.OutputTokens = Math.Max(entry.OutputTokens, Math.Max(0, outputTokens));
            if (costUsd is { } cost)
                entry.Cost = Math.Max(entry.Cost, cost);
            entry.CostKnown = costKnown;
        }
    }

    /// <summary>Accumulates one provider step's usage for a child session so
    /// the header total spans every step and cannot shrink when a later
    /// cumulative snapshot is smaller.</summary>
    public void AddStepUsage(string sessionId, int inputTokens, int outputTokens)
    {
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.StepInputTokens = SaturatingAdd(entry.StepInputTokens, inputTokens);
            entry.StepOutputTokens = SaturatingAdd(entry.StepOutputTokens, outputTokens);
            entry.InputTokens = Math.Max(entry.InputTokens, entry.StepInputTokens);
            entry.OutputTokens = Math.Max(entry.OutputTokens, entry.StepOutputTokens);
        }
    }

    public void UpdateStats(string sessionId, SessionMetadata metadata)
    {
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.InputTokens = Math.Max(entry.InputTokens, Math.Max(0, metadata.TokensInput));
            entry.OutputTokens = Math.Max(entry.OutputTokens, Math.Max(0, metadata.TokensOutput));
            if (metadata.IsCostKnown)
            {
                entry.Cost = Math.Max(entry.Cost, metadata.Cost);
                entry.CostKnown = true;
            }
            else
            {
                entry.CostKnown = false;
            }
        }
    }

    private static int SaturatingAdd(int left, int right)
    {
        if (right <= 0)
            return left;
        long sum = (long)left + right;
        return sum >= int.MaxValue ? int.MaxValue : (int)sum;
    }

    public void AppendTranscriptLine(string sessionId, string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        string single = PanelText.SingleLine(line);
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.Transcript.Add(single);
            while (entry.Transcript.Count > MaxTranscriptLines)
                entry.Transcript.RemoveAt(0);
        }
    }

    public void SetTranscript(string sessionId, IReadOnlyList<string> lines)
    {
        Ensure.NotNull(lines);
        lock (_gate)
        {
            Entry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.Transcript.Clear();
            for (int i = 0; i < lines.Count && entry.Transcript.Count < MaxTranscriptLines; i++)
            {
                string single = PanelText.SingleLine(lines[i]).Trim();
                if (single.Length > 0)
                    entry.Transcript.Add(single);
            }
        }
    }

    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    public bool HasCollapsibleContent(int width)
    {
        lock (_gate)
            return _entries.Count > 0;
    }

    public bool TryHitHeader(int col, int row)
    {
        lock (_gate)
        {
            if (_lastPaintRect is not { } rect || _lastSkipRows != 0)
                return false;
            return row == rect.Y && col >= rect.X && col < rect.X + rect.Width;
        }
    }

    internal bool TryGetRowRect(string sessionId, out Rect rect)
    {
        lock (_gate)
            return _rowRects.TryGetValue(sessionId, out rect);
    }

    public bool HandleKey(UiKey key)
    {
        if (key.Code == UiKeyCode.Char && key.Mods.IsCommandModifier())
            return false;
        lock (_gate)
        {
            if (_transcriptSessionId is not null)
                return HandleTranscriptKeyLocked(key);
            if (_entries.Count == 0)
                return false;
            switch (key.Code)
            {
                case UiKeyCode.Up:
                    _selected = Math.Max(0, _selected - 1);
                    return true;
                case UiKeyCode.Down:
                    _selected = Math.Min(_entries.Count - 1, _selected + 1);
                    return true;
                case UiKeyCode.Enter:
                    OpenTranscriptLocked(SelectedEntryLocked()?.SessionId);
                    return true;
                case UiKeyCode.Char when key.Character is ' ':
                    IsExpanded = !IsExpanded;
                    return true;
                case UiKeyCode.Char when key.Character is 'j' or 'J':
                    _selected = Math.Min(_entries.Count - 1, _selected + 1);
                    return true;
                case UiKeyCode.Char when key.Character is 'k' or 'K':
                    _selected = Math.Max(0, _selected - 1);
                    return true;
                default:
                    return false;
            }
        }
    }

    public bool HandleClick(int col, int row)
    {
        lock (_gate)
        {
            if (_lastPaintRect is not { } rect || _lastSkipRows != 0)
                return false;
            if (row == rect.Y && col >= rect.X && col < rect.X + rect.Width)
            {
                IsExpanded = !IsExpanded;
                return true;
            }

            if (_transcriptSessionId is not null)
                return false;
            for (int i = 0; i < _entries.Count; i++)
            {
                string sessionId = _entries[i].SessionId;
                if (_rowRects.TryGetValue(sessionId, out Rect hit)
                    && col >= hit.X && col < hit.Right
                    && row >= hit.Y && row < hit.Bottom)
                {
                    _selected = i;
                    OpenTranscriptLocked(sessionId);
                    return true;
                }
            }

            return false;
        }
    }

    private bool HandleTranscriptKeyLocked(UiKey key)
    {
        Entry? entry = _transcriptSessionId is null ? null : FindEntryLocked(_transcriptSessionId);
        if (entry is null)
        {
            _transcriptSessionId = null;
            _transcriptScroll = 0;
            return true;
        }

        int maxStart = Math.Max(0, entry.Transcript.Count - TranscriptWindowLines);
        switch (key.Code)
        {
            case UiKeyCode.Escape:
                _transcriptSessionId = null;
                _transcriptScroll = 0;
                return true;
            case UiKeyCode.Up:
                _transcriptScroll = Math.Max(0, _transcriptScroll - 1);
                return true;
            case UiKeyCode.Down:
                _transcriptScroll = Math.Min(maxStart, _transcriptScroll + 1);
                return true;
            case UiKeyCode.PageUp:
                _transcriptScroll = Math.Max(0, _transcriptScroll - TranscriptWindowLines);
                return true;
            case UiKeyCode.PageDown:
                _transcriptScroll = Math.Min(maxStart, _transcriptScroll + TranscriptWindowLines);
                return true;
            case UiKeyCode.Char when key.Character is 'k' or 'K':
                _transcriptScroll = Math.Max(0, _transcriptScroll - 1);
                return true;
            case UiKeyCode.Char when key.Character is 'j' or 'J':
                _transcriptScroll = Math.Min(maxStart, _transcriptScroll + 1);
                return true;
            case UiKeyCode.Enter:
                return true;
            default:
                return false;
        }
    }

    private void OpenTranscriptLocked(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || FindEntryLocked(sessionId) is null)
            return;
        _transcriptSessionId = sessionId;
        _transcriptScroll = 0;
        IsExpanded = true;
    }

    private Entry? SelectedEntryLocked()
    {
        if (_entries.Count == 0)
            return null;
        _selected = Math.Clamp(_selected, 0, _entries.Count - 1);
        return _entries[_selected];
    }

    private Entry? FindEntryLocked(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
            return null;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].SessionId, sessionId, StringComparison.Ordinal))
                return _entries[i];
        }

        return null;
    }

    public BlockMeasure Measure(int width)
    {
        lock (_gate)
            return BlockMeasure.Exact(Math.Max(1, BuildLinesLocked().Count));
    }

    public int CheapEstimate(int width)
    {
        lock (_gate)
            return Math.Max(1, BuildLinesLocked().Count);
    }

    public void Paint(in BlockPaintContext ctx)
    {
        var area = ctx.Rect;
        lock (_gate)
        {
            _lastPaintRect = area;
            _lastSkipRows = ctx.SkipRows;
            _rowRects.Clear();
            if (area.Width <= 0 || area.Height <= 0)
                return;
            List<RenderedLine> lines = BuildLinesLocked();
            PaintLinesLocked(ctx, area, lines);
        }
    }

    public string RawText()
    {
        lock (_gate)
        {
            List<RenderedLine> lines = BuildLinesLocked();
            var builder = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                    builder.Append('\n');
                builder.Append(lines[i].Text);
            }

            return builder.ToString();
        }
    }

    private void PaintLinesLocked(in BlockPaintContext ctx, Rect area, List<RenderedLine> lines)
    {
        int rowRectsIndex = 0;
        bool showRows = IsExpanded && _transcriptSessionId is null;
        for (int i = ctx.SkipRows; i < lines.Count; i++)
        {
            int screenY = area.Y + (i - ctx.SkipRows);
            if (screenY >= area.Bottom)
                break;
            string text = PanelText.Truncate(lines[i].Text, area.Width);
            ctx.Buffer.SetText(area.X, screenY, text, lines[i].Style);
            if (showRows && ctx.SkipRows == 0 && rowRectsIndex < _entries.Count)
            {
                int entryStart = 1;
                for (int e = 0; e < rowRectsIndex; e++)
                    entryStart += 1 + _entries[e].Tools.Count;
                if (i == entryStart)
                {
                    Entry entry = _entries[rowRectsIndex];
                    _rowRects[entry.SessionId] = new Rect(area.X, screenY, area.Width, 1 + entry.Tools.Count);
                    rowRectsIndex++;
                }
            }
        }
    }

    private List<RenderedLine> BuildLinesLocked()
    {
        var lines = new List<RenderedLine> { new(BuildHeaderLocked(), ChatPalette.ToolName) };
        if (!IsExpanded)
            return lines;

        if (_transcriptSessionId is { } openId && FindEntryLocked(openId) is { } open)
        {
            lines.Add(new RenderedLine(
                $"  transcript · {open.Role} · {open.Model}",
                ChatPalette.Dim));
            if (open.Transcript.Count == 0)
            {
                lines.Add(new RenderedLine("  (no messages yet)", ChatPalette.Dim));
            }
            else
            {
                _transcriptScroll = Math.Clamp(
                    _transcriptScroll, 0, Math.Max(0, open.Transcript.Count - TranscriptWindowLines));
                int end = Math.Min(open.Transcript.Count, _transcriptScroll + TranscriptWindowLines);
                for (int i = _transcriptScroll; i < end; i++)
                    lines.Add(new RenderedLine("  " + open.Transcript[i], ChatPalette.ToolBody));
            }

            lines.Add(new RenderedLine("  Esc back · ↑↓ scroll", ChatPalette.Dim));
            return lines;
        }

        for (int i = 0; i < _entries.Count; i++)
        {
            Entry entry = _entries[i];
            string marker = i == _selected ? "› " : "  ";
            char glyph;
            CellStyle rowStyle;
            switch (entry.Status)
            {
                case SessionStatus.Working:
                    glyph = '●';
                    rowStyle = ChatPalette.ToolRunning;
                    break;
                case SessionStatus.Done:
                    glyph = '✔';
                    rowStyle = ChatPalette.ToolOk;
                    break;
                case SessionStatus.Error:
                    glyph = '✖';
                    rowStyle = ChatPalette.ToolError;
                    break;
                case SessionStatus.Aborted:
                    glyph = '⊘';
                    rowStyle = ChatPalette.Dim;
                    break;
                default:
                    glyph = '○';
                    rowStyle = ChatPalette.Dim;
                    break;
            }

            string tokensCell = StatusBarText.TokensCell(entry.InputTokens, entry.OutputTokens) ?? "0 tokens";
            string line =
                $"{marker}{glyph} {entry.Role} · {entry.Model} · {FormatElapsed(ElapsedOfLocked(entry))} "
                + $"· {tokensCell} · {FormatCost(entry.Cost, entry.CostKnown)} "
                + $"· {SubagentsModel.StatusText(entry.Status)}";
            lines.Add(new RenderedLine(line, rowStyle));
            for (int t = 0; t < entry.Tools.Count; t++)
            {
                ToolActivity tool = entry.Tools[t];
                string outcome = !tool.IsDone
                    ? "running"
                    : tool.IsError ? "error" : "ok";
                string duration = tool.Duration is { } elapsed && elapsed > TimeSpan.Zero
                    ? " " + ToolResultBody.FormatDuration(elapsed)
                    : string.Empty;
                string summary = string.IsNullOrEmpty(tool.Summary) ? string.Empty : " " + tool.Summary;
                CellStyle toolStyle = !tool.IsDone
                    ? ChatPalette.ToolRunning
                    : tool.IsError ? ChatPalette.ToolError : ChatPalette.Dim;
                lines.Add(new RenderedLine(
                    $"    ⚙ {tool.Name}{summary} → {outcome}{duration}",
                    toolStyle));
            }
        }

        return lines;
    }

    private string BuildHeaderLocked()
    {
        int running = 0;
        int done = 0;
        int failed = 0;
        int aborted = 0;
        long input = 0;
        long output = 0;
        decimal cost = 0;
        bool costKnown = true;
        for (int i = 0; i < _entries.Count; i++)
        {
            Entry entry = _entries[i];
            switch (entry.Status)
            {
                case SessionStatus.Working:
                    running++;
                    break;
                case SessionStatus.Done:
                    done++;
                    break;
                case SessionStatus.Error:
                    failed++;
                    break;
                case SessionStatus.Aborted:
                    aborted++;
                    break;
            }

            input += entry.InputTokens;
            output += entry.OutputTokens;
            cost += entry.Cost;
            if (!entry.CostKnown)
                costKnown = false;
        }

        string marker = IsExpanded ? "▾" : "▸";
        var parts = new List<string>(5)
        {
            $"{marker} subagents ({_entries.Count})"
        };
        if (running > 0)
            parts.Add($"{running} running");
        if (done > 0)
            parts.Add($"{done} done");
        if (failed > 0)
            parts.Add($"{failed} error");
        if (aborted > 0)
            parts.Add($"{aborted} aborted");
        parts.Add(StatusBarText.TokensCell(input, output) ?? "0 tokens");
        parts.Add(FormatCost(cost, costKnown));
        return string.Join(" · ", parts);
    }

    private TimeSpan ElapsedOfLocked(Entry entry)
    {
        DateTimeOffset end = entry.EndedAt ?? _now;
        return end < entry.StartedAt ? TimeSpan.Zero : end - entry.StartedAt;
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        if (elapsed.TotalSeconds < 60)
            return elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s";
        if (elapsed.TotalMinutes < 60)
            return ((int)elapsed.TotalMinutes).ToString(CultureInfo.InvariantCulture)
                + "m" + elapsed.Seconds.ToString(CultureInfo.InvariantCulture) + "s";
        return ((int)elapsed.TotalHours).ToString(CultureInfo.InvariantCulture)
            + "h" + elapsed.Minutes.ToString(CultureInfo.InvariantCulture) + "m";
    }

    private static string FormatCost(decimal cost, bool costKnown) =>
        costKnown ? UsdCell.ToUsd(cost) : UsdCell.Unpriced;
}

/// <summary>
///     Translates the child-session traffic on an <see cref="IEventBus" /> into
///     <see cref="SubAgentCardBlock" /> updates. Only events belonging to a
///     session announced with <c>AgentStartEvent(Kind=Subagent)</c> are folded;
///     parent traffic passes through untouched.
/// </summary>
public sealed class SubAgentCardFeed : IDisposable
{
    private readonly SubAgentCardBlock _block;
    private readonly EventSubscription _subscription;
    private readonly Dictionary<string, string> _toolSessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nonChildToolCalls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StringBuilder> _pendingText = new(StringComparer.Ordinal);
    private readonly HashSet<string> _erroredSessions = new(StringComparer.Ordinal);

    public SubAgentCardFeed(SubAgentCardBlock block, IEventBus bus, bool autoSubscribe = true)
    {
        Ensure.NotNull(block);
        Ensure.NotNull(bus);
        _block = block;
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
                if (_block.HasSubAgent(stats.SessionId))
                {
                    LastEventWasChild = true;
                    _block.Refresh(stats.Timestamp);
                    _block.UpdateStats(stats.SessionId, stats.Metadata);
                }

                return;
            case SessionChangedEvent:
                LastEventWasChild = false;
                return;
        }
    }

    private bool IsKnownChild(string? sessionId) =>
        !string.IsNullOrEmpty(sessionId) && _block.HasSubAgent(sessionId);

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
        _block.Refresh(started.Timestamp);
        _block.StartSubAgent(started.SessionId, role, model, started.Timestamp);
    }

    private void ApplyMessageStart(MessageStartEvent messageStart)
    {
        string sessionId = messageStart.Message.SessionId;
        if (!_block.HasSubAgent(sessionId))
            return;
        LastEventWasChild = true;
        _block.Refresh(messageStart.Timestamp);
        _pendingText[sessionId] = new StringBuilder();
    }

    private void ApplyUpdate(MessageUpdateEvent update)
    {
        string sessionId = update.Partial.SessionId;
        if (!_block.HasSubAgent(sessionId))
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
        _block.Refresh(update.Timestamp);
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
                _block.AddStepUsage(sessionId, usage.InputTokens, usage.OutputTokens);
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
        if (!_block.HasSubAgent(sessionId))
            return;
        LastEventWasChild = true;
        _block.Refresh(ended.Timestamp);
        bool hadPending = _pendingText.TryGetValue(sessionId, out StringBuilder? pending)
            && pending is { Length: > 0 };
        FlushPendingText(sessionId);
        if (!hadPending)
        {
            string text = ExtractText(ended.Message.Parts);
            if (text.Length > 0)
                _block.AppendTranscriptLine(sessionId, text);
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
        _block.Refresh(started.Timestamp);
        FlushPendingText(sessionId);
        string? summary = SummarizeArgs(started.Args);
        _block.NoteToolStart(
            sessionId,
            started.ToolName,
            summary,
            started.ToolCallId,
            started.Timestamp);
        _block.AppendTranscriptLine(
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
        _block.Refresh(ended.Timestamp);
        _block.NoteToolEnd(sessionId, ended.ToolCallId, ended.IsError, duration: null, at: ended.Timestamp);
        _toolSessions.Remove(ended.ToolCallId);
    }

    private void ApplyAgentError(AgentErrorEvent error)
    {
        string? sessionId = _block.SingleRunningSessionId ?? _block.FirstRunningSessionId;
        if (sessionId is null)
            return;
        LastEventWasChild = true;
        _block.Refresh(error.Timestamp);
        _erroredSessions.Add(sessionId);
        _block.UpdateSubAgentStatus(sessionId, SessionStatus.Error, error.Timestamp);
        _block.AppendTranscriptLine(sessionId, "error: " + error.Message);
    }

    private void ApplyAgentEnd(AgentEndEvent ended)
    {
        string? sessionId = null;
        for (int i = 0; i < ended.NewMessages.Count; i++)
        {
            string messageSession = ended.NewMessages[i].SessionId;
            if (_block.HasSubAgent(messageSession))
            {
                sessionId = messageSession;
                break;
            }
        }

        if (sessionId is null && ended.NewMessages.Count == 0)
            sessionId = _block.SingleRunningSessionId;

        if (sessionId is null)
            return;
        LastEventWasChild = true;
        _block.Refresh(ended.Timestamp);
        FlushPendingText(sessionId);
        SessionStatus status = ended.Cancelled
            ? SessionStatus.Aborted
            : _erroredSessions.Contains(sessionId) ? SessionStatus.Error : SessionStatus.Done;
        if (ended.Cancelled)
            _block.AppendTranscriptLine(sessionId, "(cancelled)");
        _block.CompleteSubAgent(sessionId, status, ended.Timestamp);
    }

    private string? ResolveToolSession(string toolCallId)
    {
        if (_nonChildToolCalls.Contains(toolCallId))
        {
            return null;
        }

        if (_toolSessions.TryGetValue(toolCallId, out string? mapped)
            && mapped is not null
            && _block.HasSubAgent(mapped))
        {
            return mapped;
        }
        string? single = _block.SingleRunningSessionId;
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
            _block.AppendTranscriptLine(sessionId, text);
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
