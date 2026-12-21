using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.Framework;
using Harbor.Ui.Framework.State;
using FrameworkStatusMappers = Harbor.Ui.Framework.Converters.StatusMappers;
using VmToolCall = Harbor.Ui.Framework.ViewModels.ToolCallViewModel;

namespace Harbor.Tui.CellForge.Widgets;

// #567: this file used to declare `enum ToolCallStatus : byte
// { Running, Ok, Error }` and convert it to the framework enum through the
// SAME switch written twice (:119-121 and :137-141), both ending in
// `_ => Running`. The shared `ToolCallState` replaces the enum, so there is no
// conversion left to duplicate — and no wildcard arm left to invent a state.

/// <summary>
/// Identity of the call: stable id + display name + truncated args.
/// CF-E-011: optional diff-preview surface filled from
/// <see cref="DiffPreview"/> — <c>FilePath</c> extracted from the
/// args payload, <c>DiffPreview</c> the 6-line inline preview, <c>DiffFull</c>
/// the full (≤80-line) diff backing the expand path. All optional so existing
/// call sites stay source-compatible.
/// Tool cards: <c>ArgsFull</c> carries the complete single-line args payload
/// for the expanded view; <c>ArgsSummary</c> stays the ≤48-char header slice.
/// </summary>
public readonly record struct ToolCallInfo(
    string Id,
    string ToolName,
    string ArgsSummary,
    string? FilePath = null,
    string? DiffPreview = null,
    string? DiffFull = null,
    string? ArgsFull = null);

/// <summary>
/// Final outcome of a tool execution. <see cref="DiffText"/> carries a unified
/// diff when the producing tool supplied one — the feed upgrades to a
/// <c>DiffBlock</c>-style body in that case; otherwise output lines show.
/// </summary>
public sealed class ToolResultBody
{
    public ToolResultBody(
        string output,
        bool isError,
        TimeSpan duration,
        string? diffText = null,
        string? diffHeader = null)
    {
        Output = output ?? string.Empty;
        IsError = isError;
        Duration = duration;
        DiffText = diffText;
        DiffHeader = diffHeader ?? string.Empty;
    }

    public string Output { get; }
    public bool IsError { get; }
    public TimeSpan Duration { get; }
    public string? DiffText { get; }

    /// <summary>Non-diff summary lines painted above <see cref="DiffText" /> (e.g. "Edited …").</summary>
    public string DiffHeader { get; }

    /// <summary>
    /// Back-compat shim over <see cref="FrameworkStatusMappers.DurationToText"/>.
    /// Kept (not deleted, CF-E-012) because
    /// <c>ChatBlockTests.FormatDuration_HumanBuckets</c> pins the legacy
    /// <c>"&lt;1ms"</c> bucket for sub-millisecond durations, while
    /// <c>DurationToText</c> returns <see cref="string.Empty"/> there
    /// (instantaneous calls hide the duration column). Internal paint paths
    /// call <c>DurationToText</c> directly.
    /// </summary>
    public static string FormatDuration(TimeSpan d) =>
        FrameworkStatusMappers.DurationToText(d) is { Length: > 0 } text ? text : "<1ms";
}

/// <summary>
/// Mutable tool-call card (widgets §3.1): created Running on ToolCallStart,
/// completed Success/Error with duration on ToolExecutionEnd, and stopped in a
/// terminal no-result state via <see cref="Stop"/> when the run is cancelled
/// (#567). The timeline marks its slot dirty after each mutation — paint itself
/// is pure over fields.
/// </summary>
public sealed class ToolCallBlock : ICollapsibleChatBlock
{
    private const char PendingGlyph = '◌';
    private const char RunningGlyph = '⚙';
    private const char OkGlyph = '✔';
    private const char ErrorGlyph = '✖';
    private const char CancelledGlyph = '⊘';
    private const char TimedOutGlyph = '⧗';
    private static readonly string[] PathArgKeys = ["path", "file_path", "filePath", "file"];

    private ToolCallState _status;
    // The block has no body until Complete() — a state, not a missing value. It was
    // a bare `ToolResultBody?` with four `!` suppressions in the paint/measure path
    // (each one a place where the `is null` guard lived in a DIFFERENT method than the
    // deref, so the compiler could not see it) (#592).
    private Maybe<ToolResultBody> _body;

    // ENG10 #282: one-shot paints — transition-computed strings, never
    // per-frame heap objects. Assigned once at construction or first
    // completion; Paint only slices spans over them.
    private readonly string _argsRowText;
    private readonly string _headerArgsText;
    private string _durationText = string.Empty;
    private string _pillText = string.Empty;
    private string? _outcomeText;
    private string _diffAddText = string.Empty;
    private string _diffDelText = string.Empty;
    private string[] _diffHeaderLines = [];
    private IReadOnlyList<DiffLine> _diffLines = [];

    public ToolCallBlock(in ToolCallInfo info)
    {
        Info = info;
        _status = ToolCallState.Running;
        MaxBodyLines = ICollapsibleChatBlock.DefaultCollapsedBodyLines;
        _argsRowText = "  args: " + ArgsFullText;
        _headerArgsText = FormatHeaderArgs(info.ArgsSummary);
    }

    private static string FormatHeaderArgs(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw[0] != '{')
        {
            return raw;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return raw;
            }

            foreach (string key in PathArgKeys)
            {
                if (doc.RootElement.TryGetProperty(key, out JsonElement value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } path)
                {
                    return path;
                }
            }
        }
        catch (JsonException)
        {
            // Malformed args stay visible verbatim rather than disappearing.
        }

        return raw;
    }

    public ToolCallInfo Info { get; }

    /// <summary>
    /// Lifecycle phase of the call, in the single shared
    /// <see cref="ToolCallState" /> vocabulary (#567).
    /// </summary>
    public ToolCallState Status => _status;

    /// <summary>
    ///     The tool result, or <see cref="Maybe{T}.None" /> while the call is still
    ///     running. A <see cref="Maybe{T}" /> forces every consumer to handle the
    ///     running case, which a nullable only documented.
    /// </summary>
    public Maybe<ToolResultBody> Body => _body;

    /// <summary>
    /// Framework-level <see cref="VmToolCall"/> snapshot for this block.
    /// Bridges the pure-paint widget into the shared
    /// <c>Harbor.Ui.Framework.ViewModels</c> vocabulary so renderers can
    /// bind against the same status / duration / diff surface used by
    /// Avalonia / WPF / Blazor. <see cref="Status"/> passes straight through —
    /// both sides speak <see cref="ToolCallState"/>, so there is nothing left
    /// to convert.
    /// </summary>
    public VmToolCall ViewModel => new()
    {
        Id = Info.Id,
        ToolName = Info.ToolName,
        ArgsPreview = Info.ArgsSummary,
        Status = _status,
        ResultPreview = _body.HasValue ? _body.Value.Output : string.Empty,
        Duration = _body.HasValue ? _body.Value.Duration : TimeSpan.Zero,
        IsDiffTool = Info.DiffFull is not null,
        DiffFilePath = Info.FilePath,
        DiffPreview = Info.DiffPreview,
        DiffFull = Info.DiffFull,
    };

    /// <summary>
    /// Short status pill label via <c>StatusMappers.ToolCallStateToPill</c>
    /// (<c>"running"</c> / <c>"ok"</c> / <c>"err"</c> / <c>"cancelled"</c> /
    /// <c>"timeout"</c>).
    /// </summary>
    public string StatusPill => FrameworkStatusMappers.ToolCallStateToPill(_status);

    /// <summary>
    /// Resource key for the status brush via
    /// <c>StatusMappers.ToolCallStateToBrushKey</c> (e.g. <c>"MochaGreen"</c>).
    /// Consumed by projector-level style mapping (CF-D-005); cell paint keeps
    /// using <c>ChatPalette</c> styles (the single cell source of truth).
    /// </summary>
    public string StatusBrushKey => FrameworkStatusMappers.ToolCallStateToBrushKey(_status);

    /// <summary>
    /// Collapsed-body line budget (continuation marker when exceeded).
    /// Collapse protocol lives on <c>ICollapsibleChatBlock</c> (PRIM1a #291);
    /// this property satisfies the mixin contract.
    /// </summary>
    public int MaxBodyLines { get; set; }

    /// <summary>
    /// Expanded result line budget (overflow marker when exceeded).
    /// Mirrors <c>ICollapsibleChatBlock.DefaultExpandedBodyLines</c> (kept as
    /// a const: <c>ToolCallCardTests</c> pins it for buffer sizing).
    /// </summary>
    public const int ExpandedBodyLines = 20;

    /// <summary>
    /// Shell tools render the collapsed output as a <b>tail</b> (O11 #1180,
    /// opencode <c>collapseShellOutput</c>): the command keeps a 2-line
    /// budget, the output keeps the last lines behind a
    /// <c>"(N earlier lines)"</c> label so the exit stays visible. All other
    /// tools keep the head preview.
    /// </summary>
    public static bool IsShellTool(string toolName) =>
        string.Equals(toolName, WellKnownTools.Bash, StringComparison.Ordinal);

    /// <summary>Command line budget inside the shell collapse (opencode: 2).</summary>
    public const int ShellCommandLines = 2;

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
        _body.HasValue && ToolOutputCollapse.IsOverflow(
            _body.Value.Output.AsSpan().TrimEnd('\n'),
            IsExpanded ? ExpandedBodyLines : Math.Max(0, MaxBodyLines),
            IsExpanded ? MaxCharsFor(ExpandedBodyLines, width) : MaxCharsFor(Math.Max(0, MaxBodyLines), width));

    /// <summary>Whether this card paints the collapsed shell tail at <paramref name="width"/> (O11 #1180).</summary>
    public bool UsesShellTailAtWidth(int width) => !IsExpanded && _body.HasValue && IsShellTool(Info.ToolName)
        && ToolOutputCollapse.IsOverflow(
            _body.Value.Output.AsSpan().TrimEnd('\n'),
            Math.Max(0, MaxBodyLines),
            MaxCharsFor(Math.Max(0, MaxBodyLines), width));

    /// <summary>
    /// Whether the card is expanded (feed Enter/click toggles via
    /// <see cref="ToggleExpanded"/>). Satisfies the <c>ICollapsibleChatBlock</c>
    /// mixin contract; collapsed paint stays byte-identical to
    /// the pre-card layout (header + <see cref="MaxBodyLines"/> body preview);
    /// expanded adds the full-args row plus the result up to
    /// <see cref="ExpandedBodyLines"/> lines with a <c>…</c> overflow marker.
    /// </summary>
    public bool IsExpanded { get; private set; }

    /// <summary>Flips <see cref="IsExpanded"/> (feed Enter/click path).</summary>
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Sets <see cref="IsExpanded"/> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    /// <summary>True when the result body (or its diff preview) overflows the
    /// collapsed line/char budget at <paramref name="width"/>.</summary>
    public bool HasCollapsibleContent(int width)
    {
        if (!_body.HasValue)
        {
            return false;
        }

        if (_body.Value.DiffText is not null)
        {
            return DiffBodyLineCount(expanded: true) > DiffBodyLineCount(expanded: false);
        }

        ReadOnlySpan<char> output = _body.Value.Output.AsSpan().TrimEnd('\n');
        int budget = Math.Max(0, MaxBodyLines);
        return ToolOutputCollapse.IsOverflow(output, budget, MaxCharsFor(budget, width));
    }

    /// <summary>Live one-line header suffix for task cards ([UX5] #265): the
    /// current child tool while running (<c>› read</c>), the retry fraction
    /// (<c>↻ read 1/3</c>), or the finished tally (<c>· 3 toolcalls</c>).
    /// Null/empty hides the suffix — non-task cards never set it, so their
    /// header paint stays byte-identical.</summary>
    public string? LiveSuffix { get; set; }

    /// <summary>True while <see cref="LiveSuffix"/> reports a retry — painted
    /// in <c>ChatPalette.ToolError</c> (red) instead of dim.</summary>
    public bool LiveSuffixIsError { get; set; }

    /// <summary>Full args text for the expanded row (falls back to the short summary).</summary>
    public string ArgsFullText => Info.ArgsFull ?? Info.ArgsSummary;

    /// <summary>Completed outcome fragment for group rows
    /// (<c>"ok 12ms"</c> / <c>"error &lt;1ms"</c>); null while running.
    /// Computed once at completion — group paint slices it span-wise.</summary>
    internal string? OutcomeText => _outcomeText;

    private Rect? _lastPaintRect;
    private int _lastSkipRows;

    public string Kind => "tool-call";

    public bool IsStreamContinuation => false;

    public int BudgetBytes => 96 + (Info.ToolName.Length * 2) + (Info.ArgsSummary.Length * 2)
        + ((Info.ArgsFull?.Length ?? 0) * 2)
        + ((LiveSuffix?.Length ?? 0) * 2)
        + (_body.HasValue ? 64 + (_body.Value.Output.Length * 2) : 0);

    /// <summary>Completes the card; idempotent — first result wins.</summary>
    public void Complete(ToolResultBody body)
    {
        if (_body.HasValue)
        {
            return;
        }

        _body = Maybe.From(body);
        _status = body.IsError ? ToolCallState.Error : ToolCallState.Success;
        CacheTransitionPaintFragments();
    }

    /// <summary>
    /// Ends the card in a terminal state that produced no result —
    /// <see cref="ToolCallState.Cancelled"/> or
    /// <see cref="ToolCallState.TimedOut"/>. Idempotent — first terminal wins,
    /// so a late <c>ToolExecutionEnd</c> cannot resurrect a stopped card.
    /// </summary>
    /// <remarks>
    ///     Before #567 a stopped call had no way out of
    ///     <see cref="ToolCallState.Running"/>: <see cref="Complete"/> was the
    ///     only exit and it needs a result, so the card kept the running glyph
    ///     and spun forever.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="terminal"/> is not a terminal state — stopping a
    ///     card in a non-terminal phase is a bug, not a no-op. This is the one
    ///     entry point where the value arrives from outside the class, so it
    ///     cannot be routed through the throw-on-undeclared-member switch the
    ///     paint path uses.
    /// </exception>
    public void Stop(ToolCallState terminal, string? reason = null)
    {
        if (!terminal.IsTerminal())
        {
            throw new ArgumentOutOfRangeException(
                nameof(terminal),
                terminal,
                $"Stop() needs a terminal ToolCallState; '{terminal}' is non-terminal.");
        }

        if (_body.HasValue)
        {
            return;
        }

        _body = Maybe.From(new ToolResultBody(reason ?? string.Empty, isError: false, TimeSpan.Zero));
        _status = terminal;
        CacheTransitionPaintFragments();
    }

    // ENG10 #282: transition-computed paint fragments — Paint slices
    // spans over these instead of interpolating per frame. Cells identical
    // to the former $" ({DurationToText})" / $" [{StatusPill}]" runs.
    private void CacheTransitionPaintFragments()
    {
        var body = _body.Value;
        _durationText = FrameworkStatusMappers.DurationToText(body.Duration);
        _pillText = " [" + StatusPill + "]";
        _outcomeText = OutcomeWord(_status) + " " + ToolResultBody.FormatDuration(body.Duration);
        if (body.DiffText is { Length: > 0 } diff)
        {
            int adds = 0, dels = 0;
            var rest = diff.AsSpan();
            while (!rest.IsEmpty)
            {
                int nl = rest.IndexOf('\n');
                var line = nl < 0 ? rest : rest[..nl];
                rest = nl < 0 ? default : rest[(nl + 1)..];
                if (line.Length == 0)
                {
                    continue;
                }

                if (line[0] == '+' && !line.StartsWith("+++ "))
                {
                    adds++;
                }
                else if (line[0] == '-' && !line.StartsWith("--- "))
                {
                    dels++;
                }
            }

            _diffAddText = adds > 0 ? "+" + adds : string.Empty;
            _diffDelText = dels > 0 ? "-" + dels : string.Empty;
            if (UnifiedDiffParser.LooksLikeDiff(diff))
            {
                _diffLines = UnifiedDiffParser.Parse(diff);
            }

            _diffHeaderLines = SplitHeaderLines(body.DiffHeader);
        }
    }

    private static string[] SplitHeaderLines(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            return [];
        }

        var lines = new List<string>(4);
        int start = 0;
        while (start <= header.Length)
        {
            int nl = header.IndexOf('\n', start);
            int end = nl < 0 ? header.Length : nl;
            int len = end - start;
            if (len > 0 && header[end - 1] == '\r')
            {
                len--;
            }

            lines.Add(header.Substring(start, len));
            if (nl < 0)
            {
                break;
            }

            start = nl + 1;
        }

        return lines.ToArray();
    }

    /// <summary>
    /// Group-row outcome fragment for a terminal state. Every member named
    /// explicitly; an undeclared value throws rather than being silently worded
    /// "running" (#567). The Success/Error words are pinned by
    /// <c>ToolCallBlockMapperTests</c> and stay byte-identical.
    /// </summary>
    private static string OutcomeWord(ToolCallState state) => state switch
    {
        ToolCallState.Success => "ok",
        ToolCallState.Error => "error",
        ToolCallState.Cancelled => "cancelled",
        ToolCallState.TimedOut => "timeout",
        ToolCallState.Pending or ToolCallState.Running => "running",
        _ => throw ToolCallStateExtensions.Undeclared(state)
    };

    public BlockMeasure Measure(int width)
    {
        int lines = 1;
        if (IsExpanded && !string.IsNullOrEmpty(ArgsFullText))
        {
            lines += 1; // full-args row
        }

        if (_body.HasValue)
        {
            // Mirror Paint: a present DiffText replaces the output body.
            if (_body.Value.DiffText is not null)
            {
                lines += DiffBodyLineCount(IsExpanded);
            }
            else
            {
                lines += IsExpanded ? ExpandedBodyLineCount(width) : BodyLineCount(width);
            }
        }

        return BlockMeasure.Exact(lines);
    }

    public int CheapEstimate(int width)
    {
        int lines = 1;
        if (IsExpanded && !string.IsNullOrEmpty(ArgsFullText))
        {
            lines += 1;
        }

        if (_body.HasValue)
        {
            if (_body.Value.DiffText is not null)
            {
                lines += DiffBodyLineCount(IsExpanded);
            }
            else
            {
                lines += IsExpanded ? ExpandedBodyLineCount(width) : BodyLineCount(width);
            }
        }

        return Math.Max(1, lines);
    }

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

        var buffer = ctx.Buffer;
        var area = ctx.Rect;
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var surface = ChatPalette.Bg;
        var headerBg = ChatPalette.Bg;
        var bodyFill = Cell.From(new Rune(' '), new CellStyle(bg: surface));
        buffer.Fill(area, in bodyFill);
        var headerFill = Cell.From(new Rune(' '), new CellStyle(bg: headerBg));
        buffer.Fill(new Rect(area.X, area.Y, area.Width, 1), in headerFill);
        PaintRail(buffer, area, headerBg, surface);

        int contentX = area.X + 1;
        int contentWidth = Math.Max(0, area.Width - 1);
        int y = area.Y;
        PaintHeader(buffer, contentX, y, contentWidth, ctx.Tick, ctx.NowMs);

        bool showArgs = IsExpanded && !string.IsNullOrEmpty(ArgsFullText);
        if (_body.HasNoValue)
        {
            if (showArgs && area.Bottom - (y + 1) > 0)
            {
                PaintArgsRow(buffer, contentX, y + 1, contentWidth);
            }

            return;
        }

        y++;
        if (showArgs)
        {
            if (area.Bottom - y <= 0)
            {
                return;
            }

            PaintArgsRow(buffer, contentX, y, contentWidth);
            y++;
        }

        int rows = area.Bottom - y;
        if (_body.Value.DiffText is not null)
        {
            PaintDiffBody(buffer, contentX, y, rows, Math.Max(1, contentWidth), surface);
            return;
        }

        PaintOutputBody(buffer, contentX, y, rows, IsExpanded ? ExpandedBodyLines : MaxBodyLines, Math.Max(1, contentWidth));
    }

    private void PaintRail(ScreenBuffer buffer, Rect area, PackedColor headerBg, PackedColor bodyBg)
    {
        var rail = new Rune('▎');
        var headStyle = WithBackground(StatusGlyphStyle, headerBg);
        buffer.SetRune(area.X, area.Y, rail, in headStyle);
        var bodyStyle = WithBackground(new CellStyle(ChatPalette.Border), bodyBg);
        for (int r = 1; r < area.Height && area.Y + r < buffer.Rows; r++)
        {
            buffer.SetRune(area.X, area.Y + r, rail, in bodyStyle);
        }
    }

    private static CellStyle WithBackground(CellStyle style, PackedColor bg) =>
        new(style.Fg, bg, style.Attrs);

    private CellStyle PillStyle => _status switch
    {
        ToolCallState.Pending or ToolCallState.Running => ChatPalette.ToolPillRunning,
        ToolCallState.Success => ChatPalette.ToolPillOk,
        ToolCallState.Error or ToolCallState.TimedOut => ChatPalette.ToolPillError,
        ToolCallState.Cancelled => ChatPalette.Dim,
        _ => throw ToolCallStateExtensions.Undeclared(_status)
    };

    private void PaintHeader(ScreenBuffer buffer, int x, int y, int width, long tick, long nowMs)
    {
        if (width <= 0 || y >= buffer.Rows)
        {
            return;
        }

        var headerBg = ChatPalette.Bg;

        // Exhaustive switch behind StatusGlyphStyle (#567): an unmapped
        // state throws there instead of falling through to the running glyph
        // and spinning forever. Running animates via SpinnerStrip on the real
        // frame clock; terminal states keep their static glyph.
        var glyphStyle = WithBackground(StatusGlyphStyle, headerBg);
        int cursor = x;
        if (_status == ToolCallState.Running)
        {
            long spinnerTick = Math.Max(0, PanelFx.ResolveNowMs(nowMs, tick) / 80);
            buffer.SetText(cursor, y, SpinnerStrip.FrameString(spinnerTick, SpinnerRhythm.Working), glyphStyle);
            cursor++;
        }
        else
        {
            Span<char> glyphRun = stackalloc char[1];
            glyphRun[0] = StatusGlyph;
            buffer.SetText(cursor, y, glyphRun, glyphStyle);
            cursor++;
        }

        if (cursor >= x + width)
        {
            return;
        }

        buffer.SetText(cursor, y, " ", WithBackground(CellStyle.Plain, headerBg));
        cursor++;
        buffer.SetText(cursor, y, Info.ToolName, WithBackground(ChatPalette.ToolName, headerBg));
        cursor += Info.ToolName.Length;

        if (_body.HasValue)
        {
            // CF-E-012: duration straight from StatusMappers.DurationToText.
            // It returns string.Empty for sub-millisecond (instantaneous) calls,
            // so the column hides instead of rendering " ()". Cached at
            // Complete(); Paint only slices spans (ENG10 #282).
            var durationText = _durationText.AsSpan();
            if (durationText.Length > 0)
            {
                // ENG10 #282: segment paints (no $"..." per-frame string) —
                // identical cells to the former $" ({durationText})" run.
                var dimStyle = WithBackground(ChatPalette.Dim, headerBg);
                buffer.SetText(cursor, y, " (", dimStyle);
                cursor += 2;
                buffer.SetText(cursor, y, durationText, dimStyle);
                cursor += durationText.Length;
                buffer.SetText(cursor, y, ")", dimStyle);
                cursor += 1;
            }

            // Status pill (CF-E-012): painted only once completed, so the Running
            // header stays byte-identical (pinned by StreamingTests +
            // screenshot baselines). StatusPill still reports "running" pre-flight.
            // ENG10 #282: transition-cached fragment, span paint, no per-frame $"...".
            buffer.SetText(cursor, y, _pillText.AsSpan(), WithBackground(PillStyle, headerBg));
            cursor += _pillText.Length;

            if (_diffAddText.Length > 0 || _diffDelText.Length > 0)
            {
                int statAvail = (x + width) - cursor - 1;
                if (statAvail > 0)
                {
                    cursor++;
                    if (_diffAddText.Length > 0 && statAvail >= _diffAddText.Length)
                    {
                        buffer.SetText(cursor, y, _diffAddText, WithBackground(ChatPalette.ToolOk, headerBg));
                        cursor += _diffAddText.Length;
                        statAvail -= _diffAddText.Length;
                    }

                    if (_diffDelText.Length > 0 && statAvail > 1)
                    {
                        buffer.SetText(cursor + 1, y, _diffDelText, WithBackground(ChatPalette.ToolError, headerBg));
                        cursor += 1 + _diffDelText.Length;
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(_headerArgsText))
        {
            const string sep = "  ";
            int avail = (x + width) - cursor - sep.Length;
            if (avail > 0)
            {
                int shown = Math.Min(avail, _headerArgsText.Length);
                buffer.SetText(cursor + sep.Length, y, _headerArgsText.AsSpan(0, shown), WithBackground(ChatPalette.ToolArgs, headerBg));
                cursor += sep.Length + shown;
            }
        }

        // [UX5] #265: task-card live suffix — current child tool / retry (red)
        // / finished tally. Null on every other card: no paint, no measure
        // change, existing baselines stay byte-identical.
        if (!string.IsNullOrEmpty(LiveSuffix))
        {
            const string suffixSep = "  ";
            int suffixAvail = (x + width) - cursor - suffixSep.Length;
            if (suffixAvail > 0)
            {
                var slice = LiveSuffix.AsSpan(0, Math.Min(suffixAvail, LiveSuffix.Length));
                buffer.SetText(cursor + suffixSep.Length, y, slice,
                    WithBackground(LiveSuffixIsError ? ChatPalette.ToolError : ChatPalette.Dim, headerBg));
            }
        }
    }

    private void PaintArgsRow(ScreenBuffer buffer, int x, int y, int width)
    {
        if (width <= 0 || y >= buffer.Rows)
        {
            return;
        }

        // ENG10 #282: ctor-cached row text sliced as a span — no per-frame
        // concat + substring. Identical cells to the former
        // ("  args: " + ArgsFullText)[..avail] paint.
        var text = _argsRowText.AsSpan();
        int avail = Math.Max(0, buffer.Cols - x);
        int shown = Math.Min(avail, text.Length);
        buffer.SetText(x, y, text.Slice(0, shown), WithBackground(ChatPalette.ToolArgs, ChatPalette.Bg));
    }

    /// <summary>
    /// Body paint delegated to the <c>ICollapsibleChatBlock</c> mixin
    /// (PRIM1a #291): geometry in <c>PaintBodyLines</c> (incl. the
    /// [UX5] #265 zero-budget law), colors caller-side.
    /// Byte-identical to the pre-mixin loop.
    /// O11 #1180: collapsed <c>bash</c> cards paint the output <b>tail</b>
    /// (label + last lines) instead of the head, so the exit stays visible;
    /// the char budget only forces the overflow marker, never reshapes lines.
    /// </summary>
    private void PaintOutputBody(ScreenBuffer buffer, int x, int y, int rows, int maxLines, int width)
    {
        // Narrow explicitly instead of `_body!`. Every current caller has already
        // returned early on absence, so this branch is unreachable today — which is
        // exactly why the suppression was safe and also why a fourth entry point
        // would have been an NRE nobody could see (#592). An absent body paints no
        // rows, which is what the header-only card already looks like.
        if (!_body.HasValue)
        {
            return;
        }

        ToolResultBody body = _body.Value;
        var surface = ChatPalette.Bg;
        var style = WithBackground(body.IsError ? ChatPalette.ToolError : ChatPalette.ToolBody, surface);
        var overflowStyle = WithBackground(ChatPalette.Dim, surface);
        if (!IsExpanded && IsShellTool(Info.ToolName) && UsesShellTailAtWidth(Math.Max(1, width)))
        {
            string tail = ToolOutputCollapse.CollapseTail(
                body.Output.AsSpan().TrimEnd('\n'), Math.Max(0, maxLines), MaxCharsFor(Math.Max(0, maxLines), width));
            PaintTailLines(buffer, x, y, rows, tail, width, style);
            return;
        }

        PaintClippedBodyLines(buffer, x, y, rows, body.Output, maxLines, width, style, overflowStyle);
        // Char-only overflow (lines fit, chars bust): the line painter emits no
        // marker (nothing was line-cut), so append the "…" affordance row here
        // to match BodyLineCount's logical + 1. Line overflow already carries
        // its marker inside PaintBodyLines.
        ReadOnlySpan<char> trimmed = body.Output.AsSpan().TrimEnd('\n');
        if (trimmed.Length > 0 && maxLines > 0)
        {
            int logical = ICollapsibleChatBlock.CountLogicalLines(trimmed);
            if (logical <= maxLines
                && ToolOutputCollapse.IsOverflow(trimmed, maxLines, MaxCharsFor(maxLines, width))
                && logical < rows)
            {
                buffer.SetText(x, y + logical, "…", overflowStyle);
            }
        }
    }

    private static void PaintTailLines(
        ScreenBuffer buffer, int x, int y, int rows, string tail, int width, CellStyle bodyStyle)
    {
        if (rows <= 0 || tail.Length == 0)
        {
            return;
        }

        var dimStyle = WithBackground(ChatPalette.Dim, ChatPalette.Bg);
        var rest = tail.AsSpan();
        int cursorY = y;
        int shown = 0;
        int avail = Math.Max(0, Math.Min(width, buffer.Cols - x));
        while (!rest.IsEmpty && shown < rows)
        {
            int nl = rest.IndexOf('\n');
            var line = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];

            // First row is the "(N earlier lines)" label — dim; tail rows body.
            PaintClippedText(buffer, x, cursorY, line, avail, shown == 0 ? dimStyle : bodyStyle);
            cursorY++;
            shown++;
        }
    }

    private static void PaintClippedBodyLines(
        ScreenBuffer buffer,
        int x,
        int y,
        int rows,
        ReadOnlySpan<char> output,
        int maxLines,
        int width,
        CellStyle bodyStyle,
        CellStyle overflowStyle)
    {
        if (maxLines <= 0)
        {
            return;
        }

        var trimmed = output.TrimEnd('\n');
        if (trimmed.IsEmpty || rows <= 0)
        {
            return;
        }

        int avail = Math.Max(0, Math.Min(width, buffer.Cols - x));
        int shown = 0;
        int cursorY = y;
        var rest = trimmed;
        while (!rest.IsEmpty && shown < maxLines && shown < rows)
        {
            int nl = rest.IndexOf('\n');
            var line = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];

            PaintClippedText(buffer, x, cursorY, line, avail, bodyStyle);
            cursorY++;
            shown++;
        }

        bool moreLines = !rest.IsEmpty;
        bool moreCols = trimmed.Length > 0 && ICollapsibleChatBlock.CountLogicalLines(trimmed) > shown;
        if ((moreLines || moreCols) && shown < rows)
        {
            buffer.SetText(x, cursorY, "…", overflowStyle);
        }
    }

    internal static void PaintClippedText(
        ScreenBuffer buffer,
        int x,
        int y,
        ReadOnlySpan<char> text,
        int maxCells,
        CellStyle style)
    {
        if (maxCells <= 0 || text.IsEmpty)
        {
            return;
        }

        if (UnicodeWidth.Width(text) <= maxCells)
        {
            buffer.SetText(x, y, text, style);
            return;
        }

        string clipped = Harbor.Tui.CellForge.Rendering.UnicodeTruncation.Truncate(
            text.ToString(),
            maxCells,
            Harbor.Tui.CellForge.Rendering.UnicodeTruncation.Ellipsis);
        buffer.SetText(x, y, clipped.AsSpan(), style);
    }

    /// <summary>
    /// Collapsed body rows via the <c>ICollapsibleChatBlock</c> mixin
    /// (PRIM1d #294): the [UX5] #265 zero-budget law for task cards
    /// (<c>MaxBodyLines == 0</c> → pure one-liner, not even a marker) lives
    /// in <c>ClampedBodyLineCount</c> — no local guard, byte-identical.
    /// O11 #1180: the char budget joins the line budget — a single long line
    /// that busts <c>MaxCharsFor</c> still earns the overflow marker row, and
    /// collapsed <c>bash</c> overflow paints the tail (label + last lines,
    /// exactly <c>MaxBodyLines</c> rows, no extra marker — the label IS the
    /// affordance).
    /// </summary>
    private int BodyLineCount(int width)
    {
        if (!_body.HasValue)
        {
            return 0;
        }

        ReadOnlySpan<char> output = _body.Value.Output.AsSpan().TrimEnd('\n');
        int budget = Math.Max(0, MaxBodyLines);
        bool overflow = ToolOutputCollapse.IsOverflow(output, budget, MaxCharsFor(budget, width));
        if (!overflow)
        {
            return ICollapsibleChatBlock.ClampedBodyLineCount(output, MaxBodyLines);
        }

        if (!IsExpanded && IsShellTool(Info.ToolName) && budget > 0)
        {
            return budget;
        }

        int clamped = ICollapsibleChatBlock.ClampedBodyLineCount(output, MaxBodyLines);
        if (clamped == 0)
        {
            return 0;
        }

        // Line overflow already carries its marker row inside Clamped; a
        // char-only overflow (lines fit, chars bust) still earns one.
        int logical = output.IsEmpty ? 0 : ICollapsibleChatBlock.CountLogicalLines(output);
        return logical > budget ? clamped : logical + 1;
    }

    private int ExpandedBodyLineCount(int width)
    {
        if (!_body.HasValue)
        {
            return 0;
        }

        ReadOnlySpan<char> output = _body.Value.Output.AsSpan().TrimEnd('\n');
        // Expanded keeps the head preview; the char budget only forces the
        // marker row via the shared overflow flag (line geometry unchanged).
        bool overflow = ToolOutputCollapse.IsOverflow(output, ExpandedBodyLines, MaxCharsFor(ExpandedBodyLines, width));
        int clamped = ICollapsibleChatBlock.ClampedBodyLineCount(output, ExpandedBodyLines);
        if (!overflow)
        {
            return clamped;
        }

        if (clamped == 0)
        {
            return 0;
        }

        int logical = output.IsEmpty ? 0 : ICollapsibleChatBlock.CountLogicalLines(output);
        return logical > ExpandedBodyLines ? clamped : logical + 1;
    }

    private int DiffBodyLineCount(bool expanded)
    {
        if (!_body.HasValue || _body.Value.DiffText is not string diff)
        {
            return 0;
        }

        int header = _diffHeaderLines.Length;
        if (_diffLines.Count > 0)
        {
            int budget = expanded ? ExpandedBodyLines : DiffRenderer.MaxPreviewLines;
            int shown = budget > 0 ? Math.Min(_diffLines.Count, budget) : 0;
            int overflow = _diffLines.Count > shown && budget > 0 ? 1 : 0;
            return header + shown + overflow;
        }

        int fallbackBudget = expanded ? ExpandedBodyLines : DiffRenderer.MaxPreviewLines;
        return header + DiffRenderer.CountLines(diff, fallbackBudget);
    }

    private void PaintDiffBody(ScreenBuffer buffer, int x, int y, int rows, int width, PackedColor background)
    {
        if (!_body.HasValue || _body.Value.DiffText is not string diffText || rows <= 0)
        {
            return;
        }

        int row = 0;
        var headerStyle = WithBackground(ChatPalette.ToolBody, background);
        for (int i = 0; i < _diffHeaderLines.Length && row < rows; i++)
        {
            string line = _diffHeaderLines[i];
            if (i == _diffHeaderLines.Length - 1 && _diffHeaderLines.Length > 1)
            {
                headerStyle = WithBackground(new CellStyle(ChatPalette.SystemToken, attrs: StyleAttr.Bold), background);
            }

            PaintClippedText(buffer, x, y + row, line.AsSpan(), width, headerStyle);
            row++;
        }

        int budget = IsExpanded ? ExpandedBodyLines : DiffRenderer.MaxPreviewLines;
        if (_diffLines.Count == 0)
        {
            DiffRenderer.RenderPlain(diffText, buffer, x, y + row, rows - row, width, background, budget);
            return;
        }

        int shown = 0;
        while (shown < _diffLines.Count && shown < budget && row < rows)
        {
            PaintDiffLine(buffer, x, y + row, width, _diffLines[shown], background);
            shown++;
            row++;
        }

        int hidden = _diffLines.Count - shown;
        if (hidden > 0 && row < rows)
        {
            string tail = ICollapsibleChatBlock.OverflowTail(hidden);
            buffer.SetText(x, y + row, tail.AsSpan(0, Math.Min(width, tail.Length)),
                WithBackground(ChatPalette.Dim, background));
        }
    }

    private static void PaintDiffLine(
        ScreenBuffer buffer, int x, int y, int width, DiffLine line, PackedColor background)
    {
        if (width <= 0)
        {
            return;
        }

        if (line.Kind is DiffLineKind.HunkHeader or DiffLineKind.FileHeader)
        {
            CellStyle headerStyle = line.Kind == DiffLineKind.HunkHeader
                ? new CellStyle(ChatPalette.SystemToken, attrs: StyleAttr.Bold)
                : new CellStyle(attrs: StyleAttr.Bold);
            PaintClippedText(buffer, x, y, line.Text.AsSpan(), width, WithBackground(headerStyle, background));
            return;
        }

        Span<char> gutter = stackalloc char[18];
        int len = 0;
        WriteNumberField(line.OldNo, gutter, ref len);
        gutter[len++] = ' ';
        WriteNumberField(line.NewNo, gutter, ref len);
        gutter[len++] = ' ';
        gutter[len++] = line.Kind switch
        {
            DiffLineKind.Add => '+',
            DiffLineKind.Delete => '-',
            _ => ' ',
        };
        gutter[len++] = ' ';

        int gutterTake = Math.Min(len, width);
        buffer.SetText(x, y, gutter[..gutterTake], WithBackground(ChatPalette.Dim, background));
        int bodyX = x + gutterTake;
        int available = width - gutterTake;
        if (available <= 0)
        {
            return;
        }

        CellStyle bodyStyle = line.Kind switch
        {
            DiffLineKind.Add => ChatPalette.ToolOk,
            DiffLineKind.Delete => ChatPalette.ToolError,
            _ => ChatPalette.ToolBody,
        };
        PaintClippedText(
            buffer,
            bodyX,
            y,
            line.Text.AsSpan(),
            available,
            WithBackground(bodyStyle, background));
    }

    private static void WriteNumberField(int number, Span<char> destination, ref int position)
    {
        const int fieldWidth = 5;
        Span<char> digits = stackalloc char[fieldWidth];
        digits.Fill(' ');
        if (number > 0)
        {
            int value = number;
            int index = fieldWidth - 1;
            while (value > 0 && index >= 0)
            {
                digits[index--] = (char)('0' + (value % 10));
                value /= 10;
            }
        }

        digits.CopyTo(destination[position..]);
        position += fieldWidth;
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
        if (!_body.HasValue)
            return $"{StatusGlyph} {Info.ToolName}";
        return $"{StatusGlyph} {Info.ToolName} → {OutcomeWord(_status)} {ToolResultBody.FormatDuration(_body.Value.Duration)}";
    }

    /// <summary>
    /// Single glyph per <see cref="ToolCallState"/>, shared by
    /// <see cref="Paint"/> and <see cref="RawText"/> so the painted cell grid
    /// and the plain-text pipe can never disagree about a call's state.
    /// Every member named explicitly (#567).
    /// </summary>
    internal char StatusGlyph => _status switch
    {
        ToolCallState.Pending => PendingGlyph,
        ToolCallState.Running => RunningGlyph,
        ToolCallState.Success => OkGlyph,
        ToolCallState.Error => ErrorGlyph,
        ToolCallState.Cancelled => CancelledGlyph,
        ToolCallState.TimedOut => TimedOutGlyph,
        _ => throw ToolCallStateExtensions.Undeclared(_status)
    };

    /// <summary>
    /// Cell style paired with <see cref="StatusGlyph"/>, so the read-group member
    /// rows and the card header cannot disagree about a member's state.
    /// Every member named explicitly (#567).
    /// </summary>
    internal CellStyle StatusGlyphStyle => _status switch
    {
        ToolCallState.Pending or ToolCallState.Running => ChatPalette.ToolRunning,
        ToolCallState.Success => ChatPalette.ToolOk,
        ToolCallState.Error or ToolCallState.TimedOut => ChatPalette.ToolError,
        ToolCallState.Cancelled => ChatPalette.Dim,
        _ => throw ToolCallStateExtensions.Undeclared(_status)
    };

    public bool HasDiffText => _body.HasValue && _body.Value.DiffText is not null;
}

/// <summary>
/// Minimal unified-diff blitter used by tool-card bodies before the dedicated
/// <c>DiffBlock</c> lands (W2.3): sign + colored line, no gutter numbers, no
/// syntax overlay. Pure functions over the diff text.
/// CF-E-011: inline preview budget mirrors <c>HdsDiffCompact.MaxLines</c>
/// (Avalonia) — at most <see cref="DiffPreview.MaxPreviewLines"/> content
/// rows, then a single <c>"… diff truncated"</c> overflow row, so an unbounded
/// foreign <c>DiffText</c> can no longer blow the card's line budget.
/// <para>
///     The budget and the marker text are read from <c>Harbor.Ui.Framework.State.DiffPreview</c>,
///     which builds the very block this class renders and is the one producer of it. They used to
///     come from a second <c>Harbor.Tui.CellForge.Rendering.DiffPreview</c> — a third copy of the
///     same index-alignment walk, in this assembly, with no product caller and identical values
///     (#570). CellForge did not compute a preview here at all: the card's diff text arrives
///     already built, so the copy was reachable only through these two constants. Constants are
///     compile-time inlined, which is why nothing noticed it was never called.
/// </para>
/// </summary>
internal static class DiffRenderer
{
    internal const int MaxPreviewLines = DiffPreview.MaxPreviewLines;

    internal const string TruncatedMarker = DiffPreview.DiffTruncatedSentinel;

    public static int CountLines(string diffText, int maxLines = MaxPreviewLines)
    {
        int count = 0;
        var rest = diffText.AsSpan();
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            count++;
            rest = nl < 0 ? default : rest[(nl + 1)..];
        }

        int limit = Math.Max(0, maxLines);
        return count > limit ? limit + 1 : count;
    }

    public static void RenderPlain(
        string diffText,
        ScreenBuffer buffer,
        int x,
        int y,
        int maxRows,
        int width,
        PackedColor background,
        int maxLines = MaxPreviewLines)
    {
        var rest = diffText.AsSpan();
        int row = 0;
        int shown = 0;
        int limit = Math.Max(0, maxLines);
        int avail = Math.Max(0, Math.Min(width, buffer.Cols - x));
        while (!rest.IsEmpty && row < maxRows && shown < limit)
        {
            int nl = rest.IndexOf('\n');
            var line = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];

            char sign = line.IsEmpty ? ' ' : line[0];
            var style = sign switch
            {
                '+' => WithBackground(ChatPalette.ToolOk, background),
                '-' => WithBackground(ChatPalette.ToolError, background),
                '@' => WithBackground(new CellStyle(ChatPalette.SystemToken, attrs: StyleAttr.Bold), background),
                _ => WithBackground(ChatPalette.ToolBody, background),
            };

            ToolCallBlock.PaintClippedText(buffer, x, y + row, line, avail, style);
            row++;
            shown++;
        }

        // Overflow marker when the preview budget (not the viewport) cut
        // content — the same trailing row HdsDiffCompact appends past MaxLines.
        if (!rest.IsEmpty && row < maxRows)
        {
            buffer.SetText(x, y + row, TruncatedMarker, WithBackground(ChatPalette.Dim, background));
        }
    }

    private static CellStyle WithBackground(CellStyle style, PackedColor bg) =>
        new(style.Fg, bg, style.Attrs);
}
