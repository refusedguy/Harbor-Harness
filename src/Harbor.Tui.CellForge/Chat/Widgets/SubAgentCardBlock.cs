using System.Globalization;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Collapsible live sub-agent card: every child in one card (parallel runs
///     included) with role, model, elapsed time, tokens/cost, the last three
///     tool calls, and a read-only transcript opened with Enter/click and
///     closed with Esc. Owns card paint, collapse, selection and transcript
///     view state; <see cref="SubAgentCardTracker" /> owns the entries/activity.
/// </summary>
public sealed class SubAgentCardBlock : ICollapsibleChatBlock
{
    private const int TranscriptWindowLines = 8;

    private readonly record struct RenderedLine(string Text, CellStyle Style);

    private int _selected;
    private string? _transcriptSessionId;
    private int _transcriptScroll;
    private Rect? _lastPaintRect;
    private int _lastSkipRows;
    private readonly Dictionary<string, Rect> _rowRects = new(StringComparer.Ordinal);

    /// <summary>Stable card id for timeline routing.</summary>
    public string Id { get; }

    /// <summary>Canonical feed/activity/entry state painted by this card (owned by Ui.App).</summary>
    internal SubAgentCardTracker Tracker { get; }

    public SubAgentCardBlock(string id = "subagents")
        : this(id, new SubAgentCardTracker())
    {
    }

    /// <summary>Binds the card to a streaming controller's shared sub-agent tracker.</summary>
    internal SubAgentCardBlock(string id, SubAgentCardTracker tracker)
    {
        Id = string.IsNullOrWhiteSpace(id) ? "subagents" : id;
        Tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        IsExpanded = true;
        MaxBodyLines = ICollapsibleChatBlock.DefaultUniversalBodyLines;
    }

    public string Kind => "sub-agent";

    public bool IsStreamContinuation => false;

    public int BudgetBytes => Tracker.BudgetBytes;

    public int MaxBodyLines { get; set; }

    public bool IsExpanded { get; private set; }

    public bool IsTranscriptOpen
    {
        get { lock (Tracker.Gate) return _transcriptSessionId is not null; }
    }

    public string? OpenTranscriptSessionId
    {
        get { lock (Tracker.Gate) return _transcriptSessionId; }
    }

    public string? SelectedSessionId
    {
        get
        {
            lock (Tracker.Gate)
            {
                SubAgentEntry? selected = SelectedEntryLocked();
                return selected?.SessionId;
            }
        }
    }

    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    public bool HasCollapsibleContent(int width)
    {
        lock (Tracker.Gate)
            return Tracker.Entries.Count > 0;
    }

    public bool TryHitHeader(int col, int row)
    {
        lock (Tracker.Gate)
        {
            if (_lastPaintRect is not { } rect || _lastSkipRows != 0)
                return false;
            return row == rect.Y && col >= rect.X && col < rect.X + rect.Width;
        }
    }

    internal bool TryGetRowRect(string sessionId, out Rect rect)
    {
        lock (Tracker.Gate)
            return _rowRects.TryGetValue(sessionId, out rect);
    }

    public bool HandleKey(UiKey key)
    {
        if (key.Code == UiKeyCode.Char && key.Mods.IsCommandModifier())
            return false;
        lock (Tracker.Gate)
        {
            if (_transcriptSessionId is not null)
                return HandleTranscriptKeyLocked(key);
            int count = Tracker.Entries.Count;
            if (count == 0)
                return false;
            switch (key.Code)
            {
                case UiKeyCode.Up:
                    _selected = Math.Max(0, _selected - 1);
                    return true;
                case UiKeyCode.Down:
                    _selected = Math.Min(count - 1, _selected + 1);
                    return true;
                case UiKeyCode.Enter:
                    OpenTranscriptLocked(SelectedEntryLocked()?.SessionId);
                    return true;
                case UiKeyCode.Char when key.Character is ' ':
                    IsExpanded = !IsExpanded;
                    return true;
                case UiKeyCode.Char when key.Character is 'j' or 'J':
                    _selected = Math.Min(count - 1, _selected + 1);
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
        lock (Tracker.Gate)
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
            IReadOnlyList<SubAgentEntry> entries = Tracker.Entries;
            for (int i = 0; i < entries.Count; i++)
            {
                string sessionId = entries[i].SessionId;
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
        SubAgentEntry? entry = _transcriptSessionId is null ? null : Tracker.FindEntry(_transcriptSessionId);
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
        if (string.IsNullOrEmpty(sessionId) || Tracker.FindEntry(sessionId) is null)
            return;
        _transcriptSessionId = sessionId;
        _transcriptScroll = 0;
        IsExpanded = true;
    }

    private SubAgentEntry? SelectedEntryLocked()
    {
        IReadOnlyList<SubAgentEntry> entries = Tracker.Entries;
        if (entries.Count == 0)
            return null;
        _selected = Math.Clamp(_selected, 0, entries.Count - 1);
        return entries[_selected];
    }

    public BlockMeasure Measure(int width)
    {
        lock (Tracker.Gate)
            return BlockMeasure.Exact(Math.Max(1, BuildLinesLocked().Count));
    }

    public int CheapEstimate(int width)
    {
        lock (Tracker.Gate)
            return Math.Max(1, BuildLinesLocked().Count);
    }

    public void Paint(in BlockPaintContext ctx)
    {
        var area = ctx.Rect;
        lock (Tracker.Gate)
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
        lock (Tracker.Gate)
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
        IReadOnlyList<SubAgentEntry> entries = Tracker.Entries;
        for (int i = ctx.SkipRows; i < lines.Count; i++)
        {
            int screenY = area.Y + (i - ctx.SkipRows);
            if (screenY >= area.Bottom)
                break;
            string text = PanelText.Truncate(lines[i].Text, area.Width);
            ctx.Buffer.SetText(area.X, screenY, text, lines[i].Style);
            if (showRows && ctx.SkipRows == 0 && rowRectsIndex < entries.Count)
            {
                int entryStart = 1;
                for (int e = 0; e < rowRectsIndex; e++)
                    entryStart += 1 + entries[e].Tools.Count;
                if (i == entryStart)
                {
                    SubAgentEntry entry = entries[rowRectsIndex];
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

        if (_transcriptSessionId is { } openId && Tracker.FindEntry(openId) is { } open)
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

        IReadOnlyList<SubAgentEntry> entries = Tracker.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            SubAgentEntry entry = entries[i];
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
                SubAgentToolActivity tool = entry.Tools[t];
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
        IReadOnlyList<SubAgentEntry> entries = Tracker.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            SubAgentEntry entry = entries[i];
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
            $"{marker} subagents ({entries.Count})"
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

    private TimeSpan ElapsedOfLocked(SubAgentEntry entry)
    {
        DateTimeOffset end = entry.EndedAt ?? Tracker.Now;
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
