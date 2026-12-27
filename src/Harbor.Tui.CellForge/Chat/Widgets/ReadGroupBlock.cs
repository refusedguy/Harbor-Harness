using System.Collections.Generic;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Collapsed read-only context-gathering run ([UX3] #263, opencode pattern):
/// consecutive <c>read</c>/<c>glob</c>/<c>grep</c>/<c>ls</c>/<c>tree</c>/
/// <c>ripgrep</c> cards collapse into one feed line
/// (<c>◇ gathered context · N read · M search</c>). Enter/click expands to one
/// summary row per member card (tool + args + outcome). Member
/// <see cref="ToolCallBlock" /> paint is untouched: this block only owns the
/// member views and hit geometry, while group membership, counts and expansion
/// live in the renderer-neutral <see cref="ReadGroupState" /> coalesced by
/// <see cref="ToolCardStream" /> (card-creation path). Completed member outputs
/// stay on the members; full text remains in session history.
/// </summary>
public sealed class ReadGroupBlock : ICollapsibleChatBlock
{
    /// <summary>Expanded per-member row budget (mirrors ToolCallBlock.ExpandedBodyLines).</summary>
    public const int MaxExpandedMembers = ReadGroupState.MaxExpandedMembers;

    private readonly ReadGroupState _state;
    private readonly List<ToolCallBlock> _members = new();

    public ReadGroupBlock(string id)
        : this(new ReadGroupState(id))
    {
    }

    internal ReadGroupBlock(ReadGroupState state)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        MaxBodyLines = 0; // collapsed group is always a pure one-liner (no body rows)
    }

    /// <summary>Renderer-neutral group state this block paints (single owner).</summary>
    internal ReadGroupState State => _state;

    /// <summary>Stable group id (<c>readgroup-N</c>) for ToggleToolCard routing.</summary>
    public string Id => _state.Id;

    /// <summary>Member cards in arrival order (completed or still running).</summary>
    public IReadOnlyList<ToolCallBlock> Members => _members;

    /// <summary>Read-only context tools coalesced by this group (opencode gather set).</summary>
    public static bool IsReadOnlyTool(string toolName) => ReadGroupState.IsReadOnlyTool(toolName);

    internal void AttachMember(ToolCallBlock member)
    {
        Ensure.NotNull(member);
        _members.Add(member);
    }

    internal bool ContainsMember(string toolCallId) => _state.ContainsMember(toolCallId);

    public string Kind => "read-group";

    public bool IsStreamContinuation => false;

    public int BudgetBytes
    {
        get
        {
            long total = 96;
            for (int i = 0; i < _members.Count; i++)
            {
                total += Math.Max(0, _members[i].BudgetBytes);
            }

            return total > int.MaxValue ? int.MaxValue : (int)total;
        }
    }

    /// <summary>
    /// Collapsed-body line budget (mixin contract). The collapsed group never
    /// shows body rows — always exactly the header line.
    /// </summary>
    public int MaxBodyLines { get; set; }

    public bool IsExpanded => _state.IsExpanded;

    /// <summary>Flips <see cref="IsExpanded"/> (feed Enter/click path).</summary>
    public void ToggleExpanded() => _state.ToggleExpanded();

    /// <summary>Sets <see cref="IsExpanded"/> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => _state.SetExpanded(expanded);

    /// <summary>True while the group has member rows hidden by the collapse.</summary>
    public bool HasCollapsibleContent(int width) => _state.HasCollapsibleContent;

    /// <summary>
    /// Collapsed header (<c>◇ gathered context · 2 read · 1 search</c>);
    /// zero-count parts are omitted.
    /// </summary>
    public string HeaderText() => _state.HeaderText();

    private int ExpandedRowCount()
    {
        int rows = Math.Min(_members.Count, MaxExpandedMembers);
        if (_members.Count > MaxExpandedMembers)
        {
            rows += 1; // overflow marker
        }

        return rows;
    }

    public BlockMeasure Measure(int width) =>
        BlockMeasure.Exact(1 + (IsExpanded ? ExpandedRowCount() : 0));

    public int CheapEstimate(int width) =>
        Math.Max(1, 1 + (IsExpanded ? ExpandedRowCount() : 0));

    private Rect? _lastPaintRect;
    private int _lastSkipRows;

    /// <summary>
    /// Click hit-test for the group header (mirrors
    /// <see cref="ToolCallBlock.TryHitHeader"/>): true when the group has
    /// painted and (<paramref name="col"/>, <paramref name="row"/>) lands on
    /// its header row.
    /// </summary>
    public bool TryHitHeader(int col, int row)
    {
        if (_lastPaintRect is not { } rect || _lastSkipRows != 0)
        {
            return false;
        }

        return row == rect.Y && col >= rect.X && col < rect.X + rect.Width;
    }

    public void Paint(in BlockPaintContext ctx)
    {
        _lastPaintRect = ctx.Rect;
        _lastSkipRows = ctx.SkipRows;

        var buffer = ctx.Buffer;
        int width = ctx.Rect.Width;
        if (width <= 0 || ctx.Rect.Y >= buffer.Rows)
        {
            return;
        }

        PaintHeader(buffer, ctx.Rect.X, ctx.Rect.Y, width);
        if (!IsExpanded)
        {
            return;
        }

        int y = ctx.Rect.Y + 1;
        int rows = ctx.Rect.Bottom - y;
        int upTo = Math.Min(_members.Count, MaxExpandedMembers);
        int shown = 0;
        for (int i = 0; i < upTo && shown < rows; i++, shown++)
        {
            PaintMemberRow(buffer, ctx.Rect.X, y + shown, width, _members[i]);
        }

        if (_members.Count > MaxExpandedMembers && shown < rows)
        {
            // ENG10 #282: segment paints — identical cells to the former
            // $"… +{n} more" run, no per-frame interpolation or substring.
            PaintOverflowMarker(buffer, ctx.Rect.X, y + shown, _members.Count - MaxExpandedMembers);
        }
    }

    private static void PaintOverflowMarker(ScreenBuffer buffer, int x, int y, int overflow)
    {
        int avail = Math.Max(0, buffer.Cols - x);
        if (avail <= 0 || y >= buffer.Rows)
        {
            return;
        }

        Span<char> digits = stackalloc char[11];
        overflow.TryFormat(digits, out int written);
        var head = "… +".AsSpan();
        var tail = " more".AsSpan();
        int cursor = x;
        int end = x + avail;
        PaintRun(buffer, ref cursor, end, y, head, ChatPalette.Dim);
        PaintRun(buffer, ref cursor, end, y, digits.Slice(0, written), ChatPalette.Dim);
        PaintRun(buffer, ref cursor, end, y, tail, ChatPalette.Dim);
    }

    private static void PaintRun(ScreenBuffer buffer, ref int cursor, int end, int y, ReadOnlySpan<char> run, CellStyle style)
    {
        if (cursor >= end || run.IsEmpty)
        {
            return;
        }

        int shown = Math.Min(end - cursor, run.Length);
        buffer.SetText(cursor, y, run.Slice(0, shown), style);
        cursor += shown;
    }

    private void PaintHeader(ScreenBuffer buffer, int x, int y, int width)
    {
        bool anyRunning = false;
        for (int i = 0; i < _members.Count; i++)
        {
            if (_members[i].State.Body.HasNoValue)
            {
                anyRunning = true;
                break;
            }
        }

        var glyphStyle = anyRunning ? ChatPalette.ToolRunning : ChatPalette.ToolOk;
        buffer.SetText(x, y, [ReadGroupState.Glyph], glyphStyle);
        int cursor = x + 1;
        if (cursor >= x + width)
        {
            return;
        }

        buffer.SetText(cursor, y, " ", CellStyle.Plain);
        cursor++;
        const string label = "gathered context";
        buffer.SetText(cursor, y, label, ChatPalette.ToolName);
        cursor += label.Length;

        // ENG10 #282: transition-cached counts fragment, span slice —
        // no per-frame StringBuilder. Identical cells to the former
        // counts.ToString() run.
        string counts = _state.CountsText;
        if (counts.Length > 0)
        {
            int avail = (x + width) - cursor;
            if (avail > 0)
            {
                var span = counts.AsSpan(0, Math.Min(avail, counts.Length));
                buffer.SetText(cursor, y, span, ChatPalette.Dim);
            }
        }
    }

    private static void PaintMemberRow(ScreenBuffer buffer, int x, int y, int width, ToolCallBlock member)
    {
        if (width <= 0 || y >= buffer.Rows)
        {
            return;
        }

        // Read the member's ToolCallState, not its body (#567): a cancelled/timed-out
        // member HAS a body (so the former `IsError ? ✖ : ✔` logic called it OK)
        // yet is terminal and must not read as success or as still-running.
        buffer.SetText(x, y, [member.State.StatusGlyph], ToolCallCardPalette.StatusGlyphStyle(member.State.Status));
        int cursor = x + 1;
        if (cursor >= x + width)
        {
            return;
        }

        buffer.SetText(cursor, y, " ", CellStyle.Plain);
        cursor++;

        string tool = member.Info.ToolName;
        buffer.SetText(cursor, y, tool, ChatPalette.ToolName);
        cursor += tool.Length;

        // ENG10 #282: segment paints over member state + the transition-cached
        // OutcomeText — no per-frame StringBuilder. Identical cells to the
        // former ' ' + args + " → " + ("ok "/"error ") + FormatDuration run.
        int end = x + width;
        // Same colouring as before the #567 collapse for the three states that
        // existed then: running and success stay in ToolArgs, error goes red.
        // Cancelled is a deliberate stop, so it stays neutral like success;
        // TimedOut is a failure to complete, so it goes red like error.
        bool faulted = member.State.Status is ToolCallState.Error or ToolCallState.TimedOut;
        var detailStyle = faulted ? ChatPalette.ToolError : ChatPalette.ToolArgs;
        if (!string.IsNullOrEmpty(member.Info.ArgsSummary))
        {
            PaintRun(buffer, ref cursor, end, y, " ", detailStyle);
            PaintRun(buffer, ref cursor, end, y, member.Info.ArgsSummary.AsSpan(), detailStyle);
        }

        if (member.State.Status.IsTerminal() && member.State.OutcomeText is { Length: > 0 } outcome)
        {
            PaintRun(buffer, ref cursor, end, y, " → ", detailStyle);
            PaintRun(buffer, ref cursor, end, y, outcome.AsSpan(), detailStyle);
        }
    }

    public string RawText()
    {
        var sb = new StringBuilder(HeaderText());
        for (int i = 0; i < _members.Count; i++)
        {
            sb.Append('\n');
            sb.Append(_members[i].RawText());
        }

        return sb.ToString();
    }
}
