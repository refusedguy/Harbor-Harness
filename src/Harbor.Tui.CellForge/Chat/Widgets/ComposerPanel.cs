using System.Buffers;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Bottom composer leaf: paints the <see cref="Rendering.ComposerController"/>
/// snapshot with a reverse-video caret cell. Input handling stays in the
/// focus router — this panel is projection-only.
/// </summary>
public sealed class ComposerPanel : Panel
{
    public const string DefaultId = "chat.composer";

    private const long TypingWindowMs = 500;
    private const long BlinkPeriodMs = 140;
    private const string VimInsertBadge = " VIM:INSERT ";
    private const string VimNormalBadge = " VIM:NORMAL ";
    private const string ReadyBadge = " READY ";
    private const string BusyBadge = " BUSY ";
    private const string QueuedBadge = " QUEUED ";
    private const string DictationListenBadge = " ● dictation ";
    private const string DictationTranscribeBadge = " ◌ dictating ";
    private const string DictationErrorBadge = " ✗ dictation ";

    private static readonly CellStyle CaretStyle = new(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Reverse);
    private static readonly CellStyle PlaceholderStyle = ChatPalette.Dim;
    // O7 (#1482): queue depth dock, right-aligned on the prompt rail's top row.
    private static readonly CellStyle QueuedCounterStyle = ChatPalette.ToolRunning;

    private long _lastRevision = -1;
    private long _typingUntilMs = long.MinValue;

    public ComposerPanel(string id, Rendering.ComposerController composer, int minWidth, int minHeight, int priority = 5)
        : base(id, new Size(minWidth, minHeight), priority)
    {
        Composer = composer;
    }

    public Rendering.ComposerController Composer { get; }

    public string? Placeholder { get; set; }

    /// <summary>
    /// Panel chrome (feed/input/status zone separation): when true and the
    /// rect is tall enough to keep at least 2 text rows, row 0 becomes a
    /// titled top rule (<c>─ INPUT ──…</c>, doubling as the feed⇄input
    /// divider) and the last row a bottom rule (the input⇄status divider);
    /// chrome rows sit on the theme Panel surface. Text and caret shift into
    /// the inset content area. False by default — legacy layout paints
    /// byte-identically (goldens). The interactive host enables it; see
    /// CellForgeModule.
    /// </summary>
    public bool ShowChrome { get; set; }

    /// <summary>
    /// Content area inside the chrome (ratatui <c>Block::inner</c>): chromed
    /// and tall enough ⇒ the top title-rule row and bottom rule row are
    /// reserved; card mode subtracts its inset and border. <see cref="Paint"/>
    /// derives text/caret geometry from this, never from <see cref="Panel.Rect"/>
    /// plus hand-rolled pads.
    /// </summary>
    public override Rect ContentRect =>
        UsesCard ? ComposerCardPainter.ContentRect(Rect)
        : ShowChrome && Rect.Height >= 4 ? PanelChrome.Inset(Rect, 0, 1, 0, 1) : Rect;

    /// <summary>Card surface look (shared with the welcome input card); enabled by Build.</summary>
    public bool ShowCard { get; set; }

    /// <summary>True when the panel paints the inset card surface.</summary>
    public bool UsesCard => ShowCard && ShowChrome && ComposerCardPainter.Fits(Rect);

    /// <summary>
    /// Stronger composer feedback (mode badge, prompt glyph, accent caret,
    /// bounded typing blink). Off by default so legacy goldens stay identical;
    /// the interactive host enables it beside <see cref="ShowChrome" />.
    /// </summary>
    public bool ShowFeedback { get; set; }

    /// <summary>Agent is streaming/running (badge source).</summary>
    public bool AgentBusy { get; set; }

    /// <summary>Vim editing layer enabled (mode badge source).</summary>
    public bool VimEnabled { get; set; }

    /// <summary>Vim NORMAL mode active.</summary>
    public bool VimNormalMode { get; set; }

    /// <summary>Terminal window focus — unfocused windows dim the caret.</summary>
    public bool WindowFocused { get; set; } = true;

    /// <summary>Monotonic wall-clock ms for the bounded typing window (-1 in tests).</summary>
    public long NowMs { get; set; } = -1;

    /// <summary>Heartbeat debt: true only while the short post-edit typing window is live.</summary>
    public bool IsAnimating =>
        WindowFocused && !MotionPreference.ReducedMotion && ShowFeedback && NowMs >= 0 && NowMs < _typingUntilMs;


    public override void Paint(ScreenBuffer buffer)
    {
        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            return;
        }

        // Clear the whole composer rect first so every row (chrome and
        // content) shares one width and no stale cell survives a shrink or a
        // layout change outside the text rows.
        var surfaceCell = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Surface));
        buffer.Fill(Rect, CanvasCell());

        // Chrome discipline (#1203): chrome paints on the outer rows; the
        // text/caret below live in ContentRect — rects too short to keep 2
        // text rows fall back to legacy (a 3-row composer would otherwise show
        // only 1 text row and hide multiline input — KittyShiftEnter etc).
        var content = ContentRect;

        long nowMs = NowMs;
        if (ShowFeedback)
        {
            long revision = Composer.Revision;
            if (_lastRevision < 0)
            {
                _lastRevision = revision;
            }
            else if (revision != _lastRevision)
            {
                _lastRevision = revision;
                if (nowMs >= 0)
                {
                    _typingUntilMs = nowMs + TypingWindowMs;
                }
            }
        }

        bool card = UsesCard;
        bool chrome = !card && content.Height != Rect.Height;
        bool elevated = card || chrome;
        if (card)
        {
            string? badge = null;
            CellStyle badgeStyle = default;
            if (ShowFeedback)
            {
                badge = BadgeText(out badgeStyle);
            }

            string? queued = Composer.QueuedCounterText();
            _ = ComposerCardPainter.Paint(
                buffer,
                Rect,
                WindowFocused,
                PanelChrome.ComposerTitle,
                badge,
                ShowFeedback ? badgeStyle : null,
                queued is { Length: > 0 } ? queued : null,
                QueuedCounterStyle);
        }
        else if (chrome)
        {
            PanelChrome.FillPanelBackground(buffer, new Rect(Rect.X, Rect.Y, Rect.Width, 1));
            PanelChrome.PaintTitleRow(buffer, Rect.X, Rect.Y, Rect.Width, PanelChrome.ComposerTitle);
            PaintBadge(buffer, Rect);
            PanelChrome.FillPanelBackground(buffer, new Rect(Rect.X, Rect.Bottom - 1, Rect.Width, 1));
            PanelChrome.PaintBottomRule(buffer, Rect);
        }

        const int gutter = ComposerCardPainter.Gutter;
        const int leftPad = ComposerCardPainter.PadLeft;
        bool feedback = ShowFeedback;
        int pad = elevated ? leftPad : 0;
        int textBaseX = content.X + pad;
        int textX = feedback ? textBaseX + gutter : textBaseX;
        int textWidth = Math.Max(0, content.Width - pad - (feedback ? gutter : 0));

        // Zero-alloc steady-state paint (renderer-moat): wrap and scroll the
        // live char span directly; no SnapshotText(), Split or per-frame string.
        ReadOnlySpan<char> snapshot = Composer.Buffer.AsSpan();
        int caret = Composer.Buffer.Cursor;
        int textRows = card
            ? Math.Min(ComposerCardPainter.MaxTextRows, Math.Max(0, content.Height))
            : Math.Max(0, content.Height);

        // Erase the previous frame's composer content first: the back buffer
        // persists across frames and SetText("") is a no-op, so any shrink
        // (Ctrl+C clear, Ctrl+U/K kill, backspace, shorter history recall)
        // would otherwise leave ghost characters on the emulated grid.
        // Chromed input rides a single elevated card surface with the accent
        // focus rail on the left; legacy mode keeps the plain canvas.
        buffer.Fill(
            new Rect(content.X, content.Y, content.Width, textRows),
            elevated ? surfaceCell : CanvasCell());

        if (card && textRows > 0)
        {
            var railStyle = WindowFocused ? ComposerCardPainter.AccentRailStyle : ComposerCardPainter.BlurRailStyle;
            var railGlyph = new Rune(WindowFocused ? PanelChrome.FocusBarGlyph : PanelChrome.SideGlyph);
            for (int i = 0; i < textRows; i++)
            {
                buffer.SetRune(content.X, content.Y + i, railGlyph, railStyle);
            }
        }
        else if (chrome && textRows > 0)
        {
            PanelChrome.PaintFocusBar(buffer, content.X, content.Y, textRows, WindowFocused);
        }

        if (feedback && textRows > 0)
        {
            buffer.SetText(textBaseX, content.Y, "›", PromptGlyphStyle());
        }

        int caretVisualRow = 0;
        int caretCol = 0;
        bool showCaret = false;
        if (textRows > 0 && textWidth > 0)
        {
            if (snapshot.IsEmpty)
            {
                if (!string.IsNullOrEmpty(Placeholder) && textWidth > 1)
                {
                    buffer.SetText(textX + 1, content.Y, Placeholder, PlaceholderStyle);
                    showCaret = true;
                }
                else if (!string.IsNullOrEmpty(Placeholder))
                {
                    buffer.SetText(textX, content.Y, Placeholder, PlaceholderStyle);
                }
                else
                {
                    showCaret = true;
                }
            }
            else if (snapshot.IndexOf('\n') < 0)
            {
                // Single logical line: keep the legacy head-clipped view so a
                // long pasted prompt shows its start, never a scrolled tail.
                int shownChars = FitDisplayCells(snapshot, textWidth, out _);
                buffer.SetText(textX, content.Y, snapshot[..shownChars], CellStyle.Plain);
                if (caret <= shownChars)
                {
                    caretCol = PromptBuffer.DisplayCells(snapshot[..Math.Clamp(caret, 0, shownChars)]);
                    showCaret = caretCol <= textWidth;
                }
            }
            else
            {
                int totalRows = MeasureWrappedCaret(
                    snapshot, caret, textWidth, out caretVisualRow, out caretCol);
                int scrollTop = totalRows > textRows
                    ? Math.Clamp(caretVisualRow - textRows + 1, 0, totalRows - textRows)
                    : 0;

                PaintWrappedText(buffer, snapshot, textX, content.Y, textWidth, textRows, scrollTop);
                caretVisualRow -= scrollTop;
                showCaret = true;
            }

            if (showCaret && caretVisualRow >= 0 && caretVisualRow < textRows)
            {
                int caretX = Math.Clamp(textX + caretCol, textX, Math.Max(textX, content.Right - 1));
                buffer.SetStyleAt(caretX, content.Y + caretVisualRow, feedback ? CaretStyleFor(nowMs) : CaretStyle);
            }
        }

        // O7 (#1482): visible queue dock in the prompt rail. The composer owns
        // the queue, so the counter is derived from it directly — one source of
        // truth, no new projector or extension axis. An empty queue paints
        // nothing, so every existing golden stays byte-identical. With chrome on
        // (the interactive host) row 0 is the "─ INPUT ──" rule, so the counter
        // sits on dedicated chrome, never over a typed draft.
        if (!card && Composer.QueuedCounterText() is { Length: > 0 } counter)
        {
            int width = PromptBuffer.DisplayCells(counter.AsSpan());
            buffer.SetText(Math.Max(Rect.X, Rect.Right - width), Rect.Y, counter, QueuedCounterStyle);
        }
    }

    private static int FitDisplayCells(ReadOnlySpan<char> text, int maxCells, out int cells)
    {
        cells = 0;
        if (maxCells <= 0 || text.IsEmpty)
        {
            return 0;
        }

        int consumed = 0;
        var rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                size = 1;
            }

            int w = UnicodeWidth.Width(rune);
            if (cells + w > maxCells)
            {
                break;
            }

            cells += w;
            consumed += size;
            rest = rest[size..];
        }

        return consumed;
    }

    /// <summary>Wraps the prompt into visual rows and reports the caret's row/cell plus total rows.</summary>
    private static int MeasureWrappedCaret(
        ReadOnlySpan<char> snapshot, int caret, int width, out int caretRow, out int caretCol)
    {
        caretRow = 0;
        caretCol = 0;
        int row = 0;
        bool caretPlaced = false;
        int lineStart = 0;
        while (true)
        {
            int nl = snapshot[lineStart..].IndexOf('\n');
            int lineEnd = nl < 0 ? snapshot.Length : lineStart + nl;
            int segStart = lineStart;
            while (true)
            {
                int pos = segStart;
                int cells = 0;
                while (pos < lineEnd)
                {
                    var rest = snapshot[pos..lineEnd];
                    if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
                    {
                        rune = Rune.ReplacementChar;
                        size = 1;
                    }

                    int w = UnicodeWidth.Width(rune);
                    if (cells + w > width && pos > segStart)
                    {
                        break;
                    }

                    cells += w;
                    pos += size;
                }

                int segEnd = pos;
                if (!caretPlaced && caret >= segStart && caret <= lineEnd
                    && (caret < segEnd || segEnd == lineEnd || segEnd == segStart))
                {
                    caretRow = row;
                    caretCol = PromptBuffer.DisplayCells(snapshot[segStart..Math.Clamp(caret, segStart, segEnd)]);
                    caretPlaced = true;
                }

                row++;
                if (segEnd >= lineEnd)
                {
                    break;
                }

                segStart = segEnd;
            }

            if (nl < 0)
            {
                break;
            }

            lineStart = lineEnd + 1;
        }

        return Math.Max(1, row);
    }

    /// <summary>Paints the visible slice of wrapped prompt rows without allocating per frame.</summary>
    private static void PaintWrappedText(
        ScreenBuffer buffer, ReadOnlySpan<char> snapshot, int x, int y, int width, int rows, int scrollTop)
    {
        int row = 0;
        int endRow = scrollTop + rows;
        int lineStart = 0;
        while (row < endRow)
        {
            int nl = snapshot[lineStart..].IndexOf('\n');
            int lineEnd = nl < 0 ? snapshot.Length : lineStart + nl;
            int segStart = lineStart;
            while (true)
            {
                int pos = segStart;
                int cells = 0;
                while (pos < lineEnd)
                {
                    var rest = snapshot[pos..lineEnd];
                    if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
                    {
                        rune = Rune.ReplacementChar;
                        size = 1;
                    }

                    int w = UnicodeWidth.Width(rune);
                    if (cells + w > width && pos > segStart)
                    {
                        break;
                    }

                    cells += w;
                    pos += size;
                }

                if (row >= scrollTop)
                {
                    buffer.SetText(x, y + (row - scrollTop), snapshot[segStart..pos], CellStyle.Plain);
                }

                row++;
                if (pos >= lineEnd || row >= endRow)
                {
                    break;
                }

                segStart = pos;
            }

            if (nl < 0 || row >= endRow)
            {
                break;
            }

            lineStart = lineEnd + 1;
        }
    }

    private void PaintBadge(ScreenBuffer buffer, Rect rect)
    {
        if (!ShowFeedback || rect.Width <= 9)
        {
            return;
        }

        var badge = BadgeText(out var style);
        int badgeX = rect.X + 8;
        int avail = rect.Right - badgeX;
        if (avail <= 0)
        {
            return;
        }

        var slice = badge.AsSpan(0, Math.Min(avail, badge.Length));
        buffer.SetText(badgeX, rect.Y, slice, style);
    }

    private string BadgeText(out CellStyle style)
    {
        if (Composer.Dictation.IsActive || Composer.Dictation.Status == DictationStatus.Error)
        {
            switch (Composer.Dictation.Status)
            {
                case DictationStatus.Listening:
                    style = new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold);
                    return DictationListenBadge;
                case DictationStatus.Error:
                    style = new CellStyle(ChatPalette.Error, attrs: StyleAttr.Bold);
                    return DictationErrorBadge;
                default:
                    style = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
                    return DictationTranscribeBadge;
            }
        }

        if (VimEnabled)
        {
            style = VimNormalMode
                ? new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold)
                : ChatPalette.Dim;
            return VimNormalMode ? VimNormalBadge : VimInsertBadge;
        }

        if (Composer.QueuedCount > 0)
        {
            style = ChatPalette.ToolRunning;
            return QueuedBadge;
        }

        if (AgentBusy)
        {
            style = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
            return BusyBadge;
        }

        style = ChatPalette.Dim;
        return ReadyBadge;
    }

    private CellStyle PromptGlyphStyle()
    {
        if (Composer.Dictation.IsActive)
        {
            return ChatPalette.ToolRunning;
        }

        if (VimEnabled && VimNormalMode)
        {
            return new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold);
        }

        return new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
    }

    private CellStyle CaretStyleFor(long nowMs)
    {
        if (!WindowFocused)
        {
            return new CellStyle(ChatPalette.Muted, ChatPalette.Surface, StyleAttr.Reverse);
        }

        if (!MotionPreference.ReducedMotion && nowMs >= 0 && nowMs < _typingUntilMs)
        {
            long phase = ((nowMs - (_typingUntilMs - TypingWindowMs)) / BlinkPeriodMs) & 1;
            return phase == 0
                ? new CellStyle(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Reverse)
                : new CellStyle(ChatPalette.Border, ChatPalette.Surface, StyleAttr.Reverse);
        }

        return new CellStyle(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Reverse);
    }

    private static Cell CanvasCell() =>
        Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg));
}
