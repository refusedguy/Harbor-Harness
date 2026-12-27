using System.Text;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;

namespace Harbor.Tui.CellForge.Widgets;


/// <summary>
///     Paints and measures a <see cref="ToolCallBlock" /> from its
///     <see cref="ToolCallCardState" /> snapshot. Owns the card's rail,
///     header, args row, clipped output body, shell tail, diff body and
///     collapse-budget line math; the block keeps widget geometry, expansion
///     and hit-testing.
/// </summary>
internal static class ToolCallCardPainter
{
    internal static void Paint(
        in BlockPaintContext ctx,
        ToolCallCardState state,
        bool isExpanded,
        int maxBodyLines,
        string? liveSuffix,
        bool liveSuffixIsError)
    {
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
        PaintRail(buffer, area, headerBg, surface, ToolCallCardPalette.StatusGlyphStyle(state.Status));

        int contentX = area.X + 1;
        int contentWidth = Math.Max(0, area.Width - 1);
        int y = area.Y;
        PaintHeader(buffer, contentX, y, contentWidth, ctx.Tick, ctx.NowMs, state, liveSuffix, liveSuffixIsError);

        bool showArgs = isExpanded && !string.IsNullOrEmpty(state.ArgsFullText);
        if (state.Body.HasNoValue)
        {
            if (showArgs && area.Bottom - (y + 1) > 0)
            {
                PaintArgsRow(buffer, contentX, y + 1, contentWidth, state.ArgsRowText);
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

            PaintArgsRow(buffer, contentX, y, contentWidth, state.ArgsRowText);
            y++;
        }

        int rows = area.Bottom - y;
        if (state.Body.Value.DiffText is not null)
        {
            PaintDiffBody(buffer, contentX, y, rows, Math.Max(1, contentWidth), surface, state, isExpanded);
            return;
        }

        PaintOutputBody(
            buffer,
            contentX,
            y,
            rows,
            isExpanded ? ToolCallBlock.ExpandedBodyLines : maxBodyLines,
            Math.Max(1, contentWidth),
            state,
            isExpanded,
            maxBodyLines);
    }

    internal static int MeasureLines(
        ToolCallCardState state,
        bool isExpanded,
        int maxBodyLines,
        int width)
    {
        int lines = 1;
        if (isExpanded && !string.IsNullOrEmpty(state.ArgsFullText))
        {
            lines += 1; // full-args row
        }

        if (state.Body.HasValue)
        {
            // Mirror Paint: a present DiffText replaces the output body.
            if (state.Body.Value.DiffText is not null)
            {
                lines += DiffBodyLineCount(state, isExpanded);
            }
            else
            {
                lines += isExpanded ? ExpandedBodyLineCount(state, width) : BodyLineCount(state, maxBodyLines, width);
            }
        }

        return lines;
    }

    internal static bool HasOverflowAtWidth(
        ToolCallCardState state,
        bool isExpanded,
        int maxBodyLines,
        int width) =>
        state.Body.HasValue && ToolOutputCollapse.IsOverflow(
            state.Body.Value.Output.AsSpan().TrimEnd('\n'),
            isExpanded ? ToolCallBlock.ExpandedBodyLines : Math.Max(0, maxBodyLines),
            isExpanded
                ? ToolCallBlock.MaxCharsFor(ToolCallBlock.ExpandedBodyLines, width)
                : ToolCallBlock.MaxCharsFor(Math.Max(0, maxBodyLines), width));

    internal static bool UsesShellTailAtWidth(
        ToolCallCardState state,
        bool isExpanded,
        int maxBodyLines,
        int width) =>
        !isExpanded
        && state.Body.HasValue
        && ToolCallBlock.IsShellTool(state.Info.ToolName)
        && ToolOutputCollapse.IsOverflow(
            state.Body.Value.Output.AsSpan().TrimEnd('\n'),
            Math.Max(0, maxBodyLines),
            ToolCallBlock.MaxCharsFor(Math.Max(0, maxBodyLines), width));

    internal static bool HasCollapsibleContent(
        ToolCallCardState state,
        bool isExpanded,
        int maxBodyLines,
        int width)
    {
        if (state.Body.HasNoValue)
        {
            return false;
        }

        if (state.Body.Value.DiffText is not null)
        {
            return DiffBodyLineCount(state, expanded: true) > DiffBodyLineCount(state, expanded: false);
        }

        ReadOnlySpan<char> output = state.Body.Value.Output.AsSpan().TrimEnd('\n');
        int budget = Math.Max(0, maxBodyLines);
        return ToolOutputCollapse.IsOverflow(output, budget, ToolCallBlock.MaxCharsFor(budget, width));
    }

    private static void PaintRail(
        ScreenBuffer buffer,
        Rect area,
        PackedColor headerBg,
        PackedColor bodyBg,
        CellStyle statusGlyphStyle)
    {
        var rail = new Rune('▎');
        var headStyle = WithBackground(statusGlyphStyle, headerBg);
        buffer.SetRune(area.X, area.Y, rail, in headStyle);
        var bodyStyle = WithBackground(new CellStyle(ChatPalette.Border), bodyBg);
        for (int r = 1; r < area.Height && area.Y + r < buffer.Rows; r++)
        {
            buffer.SetRune(area.X, area.Y + r, rail, in bodyStyle);
        }
    }

    private static void PaintHeader(
        ScreenBuffer buffer,
        int x,
        int y,
        int width,
        long tick,
        long nowMs,
        ToolCallCardState state,
        string? liveSuffix,
        bool liveSuffixIsError)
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
        var glyphStyle = WithBackground(ToolCallCardPalette.StatusGlyphStyle(state.Status), headerBg);
        int cursor = x;
        if (state.Status == ToolCallState.Running)
        {
            long spinnerTick = Math.Max(0, PanelFx.ResolveNowMs(nowMs, tick) / 80);
            buffer.SetText(cursor, y, SpinnerStrip.FrameString(spinnerTick, SpinnerRhythm.Working), glyphStyle);
            cursor++;
        }
        else
        {
            Span<char> glyphRun = stackalloc char[1];
            glyphRun[0] = state.StatusGlyph;
            buffer.SetText(cursor, y, glyphRun, glyphStyle);
            cursor++;
        }

        if (cursor >= x + width)
        {
            return;
        }

        buffer.SetText(cursor, y, " ", WithBackground(CellStyle.Plain, headerBg));
        cursor++;
        string toolName = state.Info.ToolName;
        buffer.SetText(cursor, y, toolName, WithBackground(ChatPalette.ToolName, headerBg));
        cursor += toolName.Length;

        if (state.Body.HasValue)
        {
            // CF-E-012: duration straight from StatusMappers.DurationToText.
            // It returns string.Empty for sub-millisecond (instantaneous) calls,
            // so the column hides instead of rendering " ()". Cached at
            // Complete(); Paint only slices spans (ENG10 #282).
            var durationText = state.DurationText.AsSpan();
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
            buffer.SetText(cursor, y, state.PillText.AsSpan(), WithBackground(ToolCallCardPalette.PillStyle(state.Status), headerBg));
            cursor += state.PillText.Length;

            string diffAddText = state.DiffAddText;
            string diffDelText = state.DiffDelText;
            if (diffAddText.Length > 0 || diffDelText.Length > 0)
            {
                int statAvail = (x + width) - cursor - 1;
                if (statAvail > 0)
                {
                    cursor++;
                    if (diffAddText.Length > 0 && statAvail >= diffAddText.Length)
                    {
                        buffer.SetText(cursor, y, diffAddText, WithBackground(ChatPalette.ToolOk, headerBg));
                        cursor += diffAddText.Length;
                        statAvail -= diffAddText.Length;
                    }

                    if (diffDelText.Length > 0 && statAvail > 1)
                    {
                        buffer.SetText(cursor + 1, y, diffDelText, WithBackground(ChatPalette.ToolError, headerBg));
                        cursor += 1 + diffDelText.Length;
                    }
                }
            }
        }

        string headerArgsText = state.HeaderArgsText;
        if (!string.IsNullOrEmpty(headerArgsText))
        {
            const string sep = "  ";
            int avail = (x + width) - cursor - sep.Length;
            if (avail > 0)
            {
                int shown = Math.Min(avail, headerArgsText.Length);
                buffer.SetText(cursor + sep.Length, y, headerArgsText.AsSpan(0, shown), WithBackground(ChatPalette.ToolArgs, headerBg));
                cursor += sep.Length + shown;
            }
        }

        // [UX5] #265: task-card live suffix — current child tool / retry (red)
        // / finished tally. Null on every other card: no paint, no measure
        // change, existing baselines stay byte-identical.
        if (!string.IsNullOrEmpty(liveSuffix))
        {
            const string suffixSep = "  ";
            int suffixAvail = (x + width) - cursor - suffixSep.Length;
            if (suffixAvail > 0)
            {
                var slice = liveSuffix.AsSpan(0, Math.Min(suffixAvail, liveSuffix.Length));
                buffer.SetText(cursor + suffixSep.Length, y, slice,
                    WithBackground(liveSuffixIsError ? ChatPalette.ToolError : ChatPalette.Dim, headerBg));
            }
        }
    }

    private static void PaintArgsRow(ScreenBuffer buffer, int x, int y, int width, string argsRowText)
    {
        if (width <= 0 || y >= buffer.Rows)
        {
            return;
        }

        // ENG10 #282: ctor-cached row text sliced as a span — no per-frame
        // concat + substring. Identical cells to the former
        // ("  args: " + ArgsFullText)[..avail] paint.
        var text = argsRowText.AsSpan();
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
    private static void PaintOutputBody(
        ScreenBuffer buffer,
        int x,
        int y,
        int rows,
        int maxLines,
        int width,
        ToolCallCardState state,
        bool isExpanded,
        int maxBodyLines)
    {
        // Narrow explicitly instead of `_body!`. Every current caller has already
        // returned early on absence, so this branch is unreachable today — which is
        // exactly why the suppression was safe and also why a fourth entry point
        // would have been an NRE nobody could see (#592). An absent body paints no
        // rows, which is what the header-only card already looks like.
        if (state.Body.HasNoValue)
        {
            return;
        }

        ToolResultBody body = state.Body.Value;
        var surface = ChatPalette.Bg;
        var style = WithBackground(body.IsError ? ChatPalette.ToolError : ChatPalette.ToolBody, surface);
        var overflowStyle = WithBackground(ChatPalette.Dim, surface);
        if (!isExpanded
            && ToolCallBlock.IsShellTool(state.Info.ToolName)
            && UsesShellTailAtWidth(state, isExpanded, maxBodyLines, Math.Max(1, width)))
        {
            string tail = ToolOutputCollapse.CollapseTail(
                body.Output.AsSpan().TrimEnd('\n'), Math.Max(0, maxLines), ToolCallBlock.MaxCharsFor(Math.Max(0, maxLines), width));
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
                && ToolOutputCollapse.IsOverflow(trimmed, maxLines, ToolCallBlock.MaxCharsFor(maxLines, width))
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
    private static int BodyLineCount(ToolCallCardState state, int maxBodyLines, int width)
    {
        if (state.Body.HasNoValue)
        {
            return 0;
        }

        ReadOnlySpan<char> output = state.Body.Value.Output.AsSpan().TrimEnd('\n');
        int budget = Math.Max(0, maxBodyLines);
        bool overflow = ToolOutputCollapse.IsOverflow(output, budget, ToolCallBlock.MaxCharsFor(budget, width));
        if (!overflow)
        {
            return ICollapsibleChatBlock.ClampedBodyLineCount(output, maxBodyLines);
        }

        if (ToolCallBlock.IsShellTool(state.Info.ToolName) && budget > 0)
        {
            return budget;
        }

        int clamped = ICollapsibleChatBlock.ClampedBodyLineCount(output, maxBodyLines);
        if (clamped == 0)
        {
            return 0;
        }

        // Line overflow already carries its marker row inside Clamped; a
        // char-only overflow (lines fit, chars bust) still earns one.
        int logical = output.IsEmpty ? 0 : ICollapsibleChatBlock.CountLogicalLines(output);
        return logical > budget ? clamped : logical + 1;
    }

    private static int ExpandedBodyLineCount(ToolCallCardState state, int width)
    {
        if (state.Body.HasNoValue)
        {
            return 0;
        }

        ReadOnlySpan<char> output = state.Body.Value.Output.AsSpan().TrimEnd('\n');
        // Expanded keeps the head preview; the char budget only forces the
        // marker row via the shared overflow flag (line geometry unchanged).
        bool overflow = ToolOutputCollapse.IsOverflow(
            output,
            ToolCallBlock.ExpandedBodyLines,
            ToolCallBlock.MaxCharsFor(ToolCallBlock.ExpandedBodyLines, width));
        int clamped = ICollapsibleChatBlock.ClampedBodyLineCount(output, ToolCallBlock.ExpandedBodyLines);
        if (!overflow)
        {
            return clamped;
        }

        if (clamped == 0)
        {
            return 0;
        }

        int logical = output.IsEmpty ? 0 : ICollapsibleChatBlock.CountLogicalLines(output);
        return logical > ToolCallBlock.ExpandedBodyLines ? clamped : logical + 1;
    }

    private static int DiffBodyLineCount(ToolCallCardState state, bool expanded)
    {
        if (state.Body.HasNoValue || state.Body.Value.DiffText is not string diff)
        {
            return 0;
        }

        int header = state.DiffHeaderLines.Length;
        if (state.DiffLines.Count > 0)
        {
            int budget = expanded ? ToolCallBlock.ExpandedBodyLines : DiffRenderer.MaxPreviewLines;
            int shown = budget > 0 ? Math.Min(state.DiffLines.Count, budget) : 0;
            int overflow = state.DiffLines.Count > shown && budget > 0 ? 1 : 0;
            return header + shown + overflow;
        }

        int fallbackBudget = expanded ? ToolCallBlock.ExpandedBodyLines : DiffRenderer.MaxPreviewLines;
        return header + DiffRenderer.CountLines(diff, fallbackBudget);
    }

    private static void PaintDiffBody(
        ScreenBuffer buffer,
        int x,
        int y,
        int rows,
        int width,
        PackedColor background,
        ToolCallCardState state,
        bool isExpanded)
    {
        if (state.Body.HasNoValue || state.Body.Value.DiffText is not string diffText || rows <= 0)
        {
            return;
        }

        int row = 0;
        var headerStyle = WithBackground(ChatPalette.ToolBody, background);
        string[] diffHeaderLines = state.DiffHeaderLines;
        for (int i = 0; i < diffHeaderLines.Length && row < rows; i++)
        {
            string line = diffHeaderLines[i];
            if (i == diffHeaderLines.Length - 1 && diffHeaderLines.Length > 1)
            {
                headerStyle = WithBackground(new CellStyle(ChatPalette.SystemToken, attrs: StyleAttr.Bold), background);
            }

            PaintClippedText(buffer, x, y + row, line.AsSpan(), width, headerStyle);
            row++;
        }

        int budget = isExpanded ? ToolCallBlock.ExpandedBodyLines : DiffRenderer.MaxPreviewLines;
        IReadOnlyList<DiffLine> diffLines = state.DiffLines;
        if (diffLines.Count == 0)
        {
            DiffRenderer.RenderPlain(diffText, buffer, x, y + row, rows - row, width, background, budget);
            return;
        }

        int shown = 0;
        while (shown < diffLines.Count && shown < budget && row < rows)
        {
            PaintDiffLine(buffer, x, y + row, width, diffLines[shown], background);
            shown++;
            row++;
        }

        int hidden = diffLines.Count - shown;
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

    internal static CellStyle WithBackground(CellStyle style, PackedColor bg) =>
        new(style.Fg, bg, style.Attrs);
}
