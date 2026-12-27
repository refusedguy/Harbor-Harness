using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.Streaming;

namespace Harbor.Tui.CellForge.Widgets;

// #567: this file used to declare `enum ToolCallStatus : byte
// { Running, Ok, Error }` and convert it to the framework enum through the
// SAME switch written twice (:119-121 and :137-141), both ending in
// `_ => Running`. The shared `ToolCallState` replaces the enum, so there is no
// conversion left to duplicate — and no wildcard arm left to invent a state.
//
// WP8a: lifecycle/result state lives in ToolCallCardState, paint and body
// budget math in ToolCallCardPainter, diff blitting in DiffRenderer, and the
// result value in ToolResultBody. This file keeps the widget contract,
// expansion, live suffix and header hit-testing.

/// <summary>
/// Mutable tool-call card (widgets §3.1): created Running on ToolCallStart,
/// completed Success/Error with duration on ToolExecutionEnd, and stopped in a
/// terminal no-result state via <see cref="ToolCallCardState.Stop"/> when the
/// run is cancelled (#567). The timeline marks its slot dirty after each
/// mutation — paint itself is pure over fields.
/// </summary>
public sealed class ToolCallBlock : ICollapsibleChatBlock
{
    /// <summary>
    /// Expanded result line budget (overflow marker when exceeded).
    /// Mirrors <c>ICollapsibleChatBlock.DefaultExpandedBodyLines</c> (kept as
    /// a const: <c>ToolCallCardTests</c> pins it for buffer sizing).
    /// </summary>
    public const int ExpandedBodyLines = 20;

    /// <summary>Command line budget inside the shell collapse (opencode: 2).</summary>
    public const int ShellCommandLines = 2;

    private Rect? _lastPaintRect;
    private int _lastSkipRows;

    public ToolCallBlock(in ToolCallInfo info)
        : this(new ToolCallCardState(info))
    {
    }

    /// <summary>Binds the widget to canonical card state owned by the streaming slice.</summary>
    internal ToolCallBlock(ToolCallCardState state)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        MaxBodyLines = ICollapsibleChatBlock.DefaultCollapsedBodyLines;
    }

    /// <summary>Call identity, read through to the canonical card state.</summary>
    public ToolCallInfo Info => State.Info;

    /// <summary>Lifecycle, result and expansion state of this call (single owner in Ui.App).</summary>
    public ToolCallCardState State { get; }

    /// <summary>
    /// Collapsed-body line budget (continuation marker when exceeded).
    /// Collapse protocol lives on <c>ICollapsibleChatBlock</c> (PRIM1a #291);
    /// this property satisfies the mixin contract.
    /// </summary>
    public int MaxBodyLines { get; set; }

    /// <summary>
    /// Shell tools render the collapsed output as a <b>tail</b> (O11 #1180,
    /// opencode <c>collapseShellOutput</c>): the command keeps a 2-line
    /// budget, the output keeps the last lines behind a
    /// <c>"(N earlier lines)"</c> label so the exit stays visible. All other
    /// tools keep the head preview.
    /// </summary>
    public static bool IsShellTool(string toolName) =>
        string.Equals(toolName, WellKnownTools.Bash, StringComparison.Ordinal);

    /// <summary>
    /// Char budget for a line budget at <paramref name="width"/> columns
    /// (opencode: <c>lines * max(20, width - 6)</c>).
    /// </summary>
    public static int MaxCharsFor(int lines, int width) =>
        Math.Max(1, lines) * Math.Max(20, Math.Max(1, width) - 6);

    /// <summary>
    /// Two-budget overflow at <paramref name="width"/>: either the line or
    /// the char budget is exceeded (opencode <c>overflow</c> flag). Drives the
    /// expand affordance — Enter/click reveals the full body.
    /// </summary>
    public bool HasOverflowAtWidth(int width) =>
        ToolCallCardPainter.HasOverflowAtWidth(State, IsExpanded, MaxBodyLines, width);

    /// <summary>Whether this card paints the collapsed shell tail at <paramref name="width"/> (O11 #1180).</summary>
    public bool UsesShellTailAtWidth(int width) =>
        ToolCallCardPainter.UsesShellTailAtWidth(State, IsExpanded, MaxBodyLines, width);

    /// <summary>
    /// Whether the card is expanded (feed Enter/click toggles via
    /// <see cref="ToggleExpanded"/>). Satisfies the <c>ICollapsibleChatBlock</c>
    /// mixin contract; collapsed paint stays byte-identical to
    /// the pre-card layout (header + <see cref="MaxBodyLines"/> body preview);
    /// expanded adds the full-args row plus the result up to
    /// <see cref="ExpandedBodyLines"/> lines with a <c>…</c> overflow marker.
    /// </summary>
    public bool IsExpanded => State.IsExpanded;

    /// <summary>Flips <see cref="IsExpanded"/> (feed Enter/click path).</summary>
    public void ToggleExpanded() => State.ToggleExpanded();

    /// <summary>Sets <see cref="IsExpanded"/> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => State.SetExpanded(expanded);

    /// <summary>True when the result body (or its diff preview) overflows the
    /// collapsed line/char budget at <paramref name="width"/>.</summary>
    public bool HasCollapsibleContent(int width) =>
        ToolCallCardPainter.HasCollapsibleContent(State, IsExpanded, MaxBodyLines, width);

    /// <summary>Live one-line header suffix for task cards ([UX5] #265): the
    /// current child tool while running (<c>› read</c>), the retry fraction
    /// (<c>↻ read 1/3</c>), or the finished tally (<c>· 3 toolcalls</c>).
    /// Null/empty hides the suffix — non-task cards never set it, so their
    /// header paint stays byte-identical.</summary>
    public string? LiveSuffix
    {
        get => State.LiveSuffix;
        set => State.LiveSuffix = value;
    }

    /// <summary>True while <see cref="LiveSuffix"/> reports a retry — painted
    /// in <c>ChatPalette.ToolError</c> (red) instead of dim.</summary>
    public bool LiveSuffixIsError
    {
        get => State.LiveSuffixIsError;
        set => State.LiveSuffixIsError = value;
    }

    public string Kind => "tool-call";

    public bool IsStreamContinuation => false;

    public int BudgetBytes => 96 + (Info.ToolName.Length * 2) + (Info.ArgsSummary.Length * 2)
        + ((Info.ArgsFull?.Length ?? 0) * 2)
        + ((LiveSuffix?.Length ?? 0) * 2)
        + (State.Body.HasValue ? 64 + (State.Body.Value.Output.Length * 2) : 0);

    public BlockMeasure Measure(int width) =>
        BlockMeasure.Exact(ToolCallCardPainter.MeasureLines(State, IsExpanded, MaxBodyLines, width));

    public int CheapEstimate(int width) =>
        Math.Max(1, ToolCallCardPainter.MeasureLines(State, IsExpanded, MaxBodyLines, width));

    /// <summary>
    /// Click hit-test for the card header (mirrors
    /// <c>ApprovalGateView.TryHitDecision</c>): true when the card has painted
    /// and (<paramref name="col"/>, <paramref name="row"/>) lands on its
    /// header row. Coordinates are screen cells (same space as
    /// <c>MouseEvent.Column</c> / <c>Row</c>).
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

        ToolCallCardPainter.Paint(in ctx, State, IsExpanded, MaxBodyLines, LiveSuffix, LiveSuffixIsError);
    }

    public string RawText()
    {
        // §PERF-006 (#1097): the per-call heap builder is gone —
        // interpolated-string handlers compose this two-segment line over a
        // stackalloc span instead of allocating. No pool here on purpose:
        // Harbor.Extensions is not on this assembly's matrix row
        // (FullLayerMatrixTests), so Presentation renders without the
        // Application-layer pool. Synchronous composition on the cold
        // plain-text pipe path, materialized before return.
        if (State.Body.HasNoValue)
            return $"{State.StatusGlyph} {Info.ToolName}";
        return $"{State.StatusGlyph} {Info.ToolName} → {ToolCallCardState.OutcomeWord(State.Status)} {ToolResultBody.FormatDuration(State.Body.Value.Duration)}";
    }
}
