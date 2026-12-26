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

    internal static Cell CanvasCell() =>
        Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg));
}

/// <summary>
/// Status footer leaf: spinner glyph (mode-driven rhythm) + fitted
/// <see cref="StatusViewModel"/> segments on one row, with an ambient
/// <see cref="AmbientMascot"/> framed at the trailing edge on wide terminals
/// (sprint UI-V2 P6.1 — the mascot is ambient, so it never competes with
/// status segments on narrow rows).
/// CF-D-002: when <see cref="ProjectedState"/> is set, segments come from
/// <see cref="StatusProjectorPanel"/> over <see cref="UiState"/> (glyphs +
/// scroll from <c>StatusProjector</c>, numbers via <c>StatusMappers</c>)
/// instead of <see cref="StatusViewModel.BuildSegments"/>; geometry, spinner
/// rhythm mapping, truncation and mascot behavior are unchanged.
/// </summary>
public sealed class StatusPanel : Panel
{
    private const int MascotGap = 2;

    /// <summary>Minimum row width for the mascot (frame + gap + usable segments) when chrome is on.</summary>
    public const int MascotMinWidth = 80;

    /// <summary>Legacy chrome-off width floor — keeps standalone goldens byte-identical.</summary>
    public const int MascotLegacyMinWidth = 100;

    /// <summary>Idle uptime (ms) before the mascot dozes off.</summary>
    public const int MascotSleepAfterMs = 60_000;

    /// <summary>
    /// HARBOR_MASCOT=off disables the ambient cat (accessibility, CI determinism);
    /// resolved once via <see cref="MascotModeEnv" />, never per-frame.
    /// </summary>
    private static bool MascotEnabled => MascotModeEnv.Current is not MascotMode.Off;

    /// <summary>
    /// The frame's single status-mode snapshot: the projected state wins when
    /// present, otherwise the view model. The status bar and mascot both read
    /// this value so they cannot disagree about Running/Idle.
    /// </summary>
    internal static StatusBarMode ResolveMode(UiState? projected, StatusViewModel vm) =>
        projected is not null ? StatusProjectorPanel.MapMode(projected.Chat.Status) : vm.Mode;

    /// <summary>
    /// Footer-cat gate — <see cref="ChatScreen.Build" /> clears it when the
    /// panel mode owns the cat or the mascot is off entirely.
    /// </summary>
    public bool FooterMascotEnabled { get; set; } = true;

    /// <summary>Transient shell action hint (rail icon hover/focus), empty in legacy chrome.</summary>
    public string ShellHint { get; set; } = string.Empty;

    /// <summary>Custom pack supplying footer glyphs; built-in keeps the cat frames.</summary>
    public MascotPack FooterPack { get; set; } = MascotPack.BuiltIn;

    private static readonly MascotColorMode FooterColorMode = MascotEnvironment.DetectColorMode();

    private readonly StatusSeg[] _compose = new StatusSeg[14];
    private readonly MascotDirector _director;
    private string? _footerRetrySource;
    private bool _footerRetryReconnecting;
    private MascotVisualState? _footerSignalState;
    private int _footerSignalFramesLeft;
    private byte _lastMode;
    private bool _modeSeen;
    private long _modeFlipMs = long.MinValue;
    private StatusBarMode _lastElapsedMode = StatusBarMode.Idle;
    private long _runStartedMs = long.MinValue;
    private string? _modelTruncSource;
    private int _modelTruncMaxCells = -1;
    private string? _modelTruncResult;
    private int _ctxPctCache = -1;
    private string? _ctxPctText;
    private long _elapsedTicksCache = long.MinValue;
    private string? _elapsedTextCache;

    /// <summary>Creates a status footer bound to <paramref name="status"/>.</summary>
    /// <param name="id">Panel id.</param>
    /// <param name="status">Status payload this footer renders.</param>
    /// <param name="minWidth">Solver minimum width.</param>
    /// <param name="minHeight">Solver minimum height.</param>
    /// <param name="priority">Collapse priority.</param>
    /// <param name="timeProvider">
    /// Clock for the mood latch (#1026). Production leaves the default
    /// (<see cref="TimeProvider.System"/>); tests inject a manual clock so a
    /// latch assertion is a function of declared time, not runner speed —
    /// the same seam <see cref="MascotDirector"/> exposes (#1007).
    /// </param>
    public StatusPanel(string id, StatusViewModel status, int minWidth, int minHeight, int priority = int.MaxValue, TimeProvider? timeProvider = null)
        : base(id, new Size(minWidth, minHeight), priority)
    {
        Vm = status;
        _director = new MascotDirector(timeProvider: timeProvider);
    }

    public StatusViewModel Vm { get; }

    /// <summary>
    /// CF-D-002 projector feed: when set, the row projects
    /// <see cref="StatusProjectorPanel.BuildSegments"/> from this snapshot
    /// instead of <see cref="StatusViewModel.BuildSegments"/>. Null (default)
    /// keeps the legacy view-model path, so existing hosts are unaffected.
    /// Mascot mood/phase still derive from <see cref="Vm"/>; only the mode
    /// (spinner rhythm + flip crossfade) derives from the projected status.
    /// </summary>
    public UiState? ProjectedState { get; set; }

    /// <summary>
    /// Precomputed <see cref="RetryCountdown.Line"/> text for the projected
    /// path (set once per change via <see cref="SetProjectedRetry"/>, never
    /// interpolated per frame). Null when no retry is pending.
    /// </summary>
    public string? ProjectedRetry { get; set; }

    /// <summary>
    /// Optional run duration for the projected path, formatted via
    /// <c>StatusMappers.DurationToText</c> (sub-ms hides the segment).
    /// </summary>
    public TimeSpan? ProjectedElapsed { get; set; }

    /// <summary>
    /// Default-on skill-freshness pill source (#384). When set, the footer
    /// appends the aggregate <c>skills ●N changed</c> segment, re-derived only
    /// when the model's <see cref="SkillFreshnessModel.Revision" /> moves — so
    /// <c>/skills refresh</c> / <c>/skills update</c> update the pill in place
    /// and a clean snapshot costs the row zero cells. Null (default) on hosts
    /// that do not seed skills — the row is byte-identical to before.
    /// </summary>
    public SkillFreshnessModel? ProjectedSkills
    {
        get => _projectedSkills;
        set
        {
            if (!ReferenceEquals(_projectedSkills, value))
            {
                _projectedSkills = value;
                _skillsRevision = -1;
            }
        }
    }

    private SkillFreshnessModel? _projectedSkills;
    private SkillFreshnessSummary? _skillsSummary;
    private int _skillsRevision = -1;

    /// <summary>Feeds the projected retry slot from attempt counters.</summary>
    public void SetProjectedRetry(int attempt, int maxAttempts, int secondsRemaining) =>
        ProjectedRetry = RetryCountdown.Line(attempt, maxAttempts, secondsRemaining);

    private UiState? _projectedCacheState;
    private string? _projectedCacheRetry;
    private TimeSpan? _projectedCacheElapsed;
    private SkillFreshnessSummary? _projectedCacheSkills;
    private int _projectedCacheContextUsed;
    private int _projectedCacheContextWindow;
    private readonly StatusSeg[] _projectedCache = new StatusSeg[StatusProjectorPanel.MaxSegments];
    private int _projectedCacheCount;

    /// <summary>
    /// Aggregate freshness pill for the current model revision — recomputed
    /// only on a revision bump, never per frame (the footer is the hottest
    /// paint path; ENG5/ENG12 keep it allocation-free on steady frames).
    /// </summary>
    private SkillFreshnessSummary? SkillsSummary()
    {
        var model = _projectedSkills;
        if (model is null)
        {
            return null;
        }

        int revision = model.Revision;
        if (revision != _skillsRevision)
        {
            _skillsSummary = SkillFreshnessAggregate.Of(model.GetEntries());
            _skillsRevision = revision;
        }

        return _skillsSummary;
    }

    /// <summary>
    /// Cached projection: <see cref="UiState"/> snapshots are immutable, so a
    /// steady frame reuses the last row (zero-alloc); only the spinner slot
    /// above it is tick-dependent. Invalidated on snapshot/retry/elapsed/skills
    /// change.
    /// </summary>
    private int ProjectProjected(
        UiState state, Span<StatusSeg> target, TimeSpan? elapsedOverride = null, int contextUsed = 0, int contextWindow = 0)
    {
        string? retry = ProjectedRetry;
        TimeSpan? elapsed = elapsedOverride ?? ProjectedElapsed;
        var skills = SkillsSummary();
        if (!ReferenceEquals(_projectedCacheState, state)
            || _projectedCacheRetry != retry
            || _projectedCacheElapsed != elapsed
            || !ReferenceEquals(_projectedCacheSkills, skills)
            || _projectedCacheContextUsed != contextUsed
            || _projectedCacheContextWindow != contextWindow)
        {
            _projectedCacheCount = StatusProjectorPanel.BuildSegments(
                state, _projectedCache, retry, elapsed, skills, contextUsed, contextWindow);
            _projectedCacheState = state;
            _projectedCacheRetry = retry;
            _projectedCacheElapsed = elapsed;
            _projectedCacheSkills = skills;
            _projectedCacheContextUsed = contextUsed;
            _projectedCacheContextWindow = contextWindow;
        }

        _projectedCache.AsSpan(0, _projectedCacheCount).CopyTo(target);
        return _projectedCacheCount;
    }

    /// <summary>Frame tick source — incremented once per paint by the pipeline.</summary>
    public long Tick { get; private set; }

    /// <summary>Deterministic test seam: when set, every paint reads this tick instead of advancing.</summary>
    internal long? FixedTick { get; set; }

    /// <summary>
    /// ENG5 background animation clock (issue #276): when set, paints read the
    /// clock's wall-clock tick (~10 Hz) instead of incrementing per paint, so
    /// the spinner/reactions animate on steady time rather than frame count.
    /// Null (default) keeps the legacy per-paint increment — existing hosts
    /// and snapshots paint byte-identically. The interactive host attaches it;
    /// see CellForgeModule ownership notes.
    /// </summary>
    public Harbor.Ui.Framework.Rendering.AnimationClock? AnimationClock { get; set; }

    /// <summary>
    /// Animation debt for the frame-loop heartbeat (#170): a reaction is armed
    /// or the mood latch is live. The bridge polls this (same assembly).
    /// A footer that never paints stays quiet — its director never arms.
    /// </summary>
    internal bool IsMascotAnimating =>
        WindowFocused && !MotionPreference.ReducedMotion && _director.HasActiveAnimation;

    /// <summary>Monotonic wall-clock ms supplied by the host frame loop (-1 in tests).</summary>
    public long NowMs { get; set; } = -1;

    /// <summary>Terminal window focus — idle micro-motion parks while unfocused.</summary>
    public bool WindowFocused { get; set; } = true;

    /// <summary>Heartbeat debt from the status-accent mode crossfade.</summary>
    public bool IsAnimating => WindowFocused && !MotionPreference.ReducedMotion && _modeFlipMs != long.MinValue;

    /// <summary>
    /// True when a visible, focused footer mascot is idle and owes its rare
    /// slow-clock blink. The host arms a slow timer for this instead of keeping
    /// fast frames alive.
    /// </summary>
    public bool WantsIdleMicroMotion
    {
        get
        {
            if (!MascotEnabled || !FooterMascotEnabled || !ShowChrome || !WindowFocused || MotionPreference.ReducedMotion || Rect.Width < MascotMinWidth)
            {
                return false;
            }

            StatusBarMode mode = ResolveMode(ProjectedState, Vm);
            return mode == StatusBarMode.Idle && !_director.HasActiveAnimation;
        }
    }

    /// <summary>
    /// Milliseconds until the next slow-clock mascot frame boundary (blink
    /// start or end). Keeps the idle timer asleep between rare blinks.
    /// </summary>
    public int IdleMicroMotionDelayMs
    {
        get
        {
            if (NowMs < 0)
            {
                return 500;
            }

            const int slotMs = 500;
            long inSlot = NowMs % slotMs;
            long slot = (NowMs / slotMs) & 7;
            long slotsUntil = slot == 0 ? 1 : 8 - slot;
            return (int)Math.Clamp(slotsUntil * slotMs - inSlot, 1, 4 * slotMs);
        }
    }

    /// <summary>
    /// Panel chrome (input⇄status zone separation): when true, the row sits on
    /// the theme Panel surface so the footer reads as its own zone against the
    /// default-background feed. False by default — legacy paint is
    /// byte-identical (goldens). The interactive host enables it; see CellForgeModule.
    /// </summary>
    public bool ShowChrome { get; set; }

    /// <summary>
    /// The status chrome is background-only (single-row footer), so the
    /// content is the whole rect — stated explicitly so a future frame that
    /// reserves cells must update this contract, not its callers.
    /// </summary>
    public override Rect ContentRect => Rect;

    public override void Paint(ScreenBuffer buffer)
    {
        // ENG5: a background AnimationClock (when attached) owns the tick, so
        // animation timing survives skipped frames; otherwise legacy per-paint.
        Tick = FixedTick ?? AnimationClock?.Tick ?? Tick + 1;
        if (Rect.Width <= 2 || Rect.Height <= 0)
        {
            return;
        }

        // Clear the whole rect (every row) before painting: a status panel
        // taller than one row must not leave stale caller/panel cells under
        // the single status line.
        buffer.Fill(Rect, ComposerPanel.CanvasCell());
        if (ShowChrome)
        {
            PanelChrome.FillPanelBackground(buffer, Rect);
        }

        // Smooth state transition: on a mode flip (running ⇄ approval-wait ⇄
        // compaction …) crossfade the whole row in over the HDS micro fade.
        // CF-D-002: the projected path derives the mode from UiState.Chat.Status.
        bool reduced = MotionPreference.ReducedMotion;
        UiState? projected = ProjectedState;
        StatusBarMode effectiveMode = ResolveMode(projected, Vm);
        byte mode = (byte)effectiveMode;
        if (!_modeSeen)
        {
            _lastMode = mode;
            _modeSeen = true;
        }
        else if (mode != _lastMode)
        {
            _lastMode = mode;
            _modeFlipMs = reduced || !WindowFocused
                ? long.MinValue
                : PanelFx.ResolveNowMs(NowMs, Tick);
        }

        TimeSpan? elapsed = ProjectedElapsed;
        if (effectiveMode is StatusBarMode.Running or StatusBarMode.Compacting or StatusBarMode.AwaitingApproval)
        {
            if (NowMs >= 0)
            {
                if (_lastElapsedMode == StatusBarMode.Idle || _runStartedMs == long.MinValue)
                {
                    _runStartedMs = NowMs;
                }

                long elapsedSeconds = Math.Max(0, (NowMs - _runStartedMs) / 1000);
                elapsed ??= TimeSpan.FromSeconds(elapsedSeconds);
            }
        }
        else
        {
            _runStartedMs = long.MinValue;
        }

        _lastElapsedMode = effectiveMode;

        int contextUsed = 0;
        int contextWindow = 0;
        if (Vm.TryGetContextTokens(out int usedTokens) && Vm.ContextWindow > 0)
        {
            contextUsed = usedTokens;
            contextWindow = Vm.ContextWindow;
        }

        int n;
        if (projected is not null)
        {
            n = ProjectProjected(projected, _compose.AsSpan(1), elapsed, contextUsed, contextWindow);
        }
        else
        {
            n = Vm.BuildSegments(_compose.AsSpan(1));
            if (n > 0 && Vm.Mode is StatusBarMode.Running or StatusBarMode.Idle)
            {
                for (int i = n; i >= 2; i--)
                {
                    _compose[i + 1] = _compose[i];
                }

                _compose[2] = new StatusSeg(
                    Vm.Mode == StatusBarMode.Running ? "running" : "idle",
                    Vm.Mode == StatusBarMode.Running ? StatusAccent.Accent : StatusAccent.Dim,
                    FixedPriority: true);
                n++;
            }

            if (elapsed.HasValue)
            {
                long ticks = elapsed.Value.Ticks;
                string elapsedText;
                if (_elapsedTicksCache != ticks)
                {
                    elapsedText = StatusProjectorPanel.FormatElapsed(elapsed.Value);
                    _elapsedTicksCache = ticks;
                    _elapsedTextCache = elapsedText;
                }
                else
                {
                    elapsedText = _elapsedTextCache ?? string.Empty;
                }

                if (!string.IsNullOrEmpty(elapsedText) && n < _compose.Length - 2)
                {
                    _compose[1 + n] = new StatusSeg(elapsedText, StatusAccent.Dim, FixedPriority: false);
                    n++;
                }
            }

            if (contextWindow > 0 && n < _compose.Length - 2)
            {
                int pct = ContextUsage.PercentUsed(contextUsed, contextWindow);
                if (_ctxPctCache != pct || _ctxPctText is null)
                {
                    _ctxPctText = "ctx " + pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
                    _ctxPctCache = pct;
                }

                _compose[1 + n] = new StatusSeg(_ctxPctText, StatusAccent.Dim, FixedPriority: false);
                n++;
            }
        }

        int total = n + 1;

        SpinnerRhythm? rhythm = StatusProjectorPanel.MapRhythm(effectiveMode);

        if (rhythm is null)
        {
            ShiftLeft(n); // drop the reserved slot
            total = n;
        }
        else
        {
            long spinTick = reduced ? 0 : Tick;
            _compose[0] = new StatusSeg(SpinnerStrip.FrameString(spinTick, rhythm.Value), StatusAccent.Accent, FixedPriority: true);
        }

        bool footerMascot = MascotEnabled && FooterMascotEnabled
            && Rect.Width >= (ShowChrome ? MascotMinWidth : MascotLegacyMinWidth);
        string? mascot = null;
        var mascotStyle = ChatPalette.Dim;
        if (footerMascot)
        {
            // Footer mode: the footer owns the one-shot event signal.
            MascotReaction signal = Vm.ConsumeMascotSignal();
            if (FooterPack.IsThreeD)
            {
                if (!reduced && signal != MascotReaction.None)
                {
                    _director.Notify(signal, Tick);
                    _footerSignalState = MascotStateMap.FromReaction(signal);
                    _footerSignalFramesLeft = MascotDirector.ReactionFrames;
                }

                MascotMood mood = reduced
                    ? _director.Advance(Vm, effectiveMode, 0)
                    : _director.Advance(Vm, effectiveMode, Tick);
                bool reconnecting = SyncFooterRetryReconnecting();
                MascotVisualState state = MascotStateMap.FromMood(mood, effectiveMode, reconnecting);
                if (_footerSignalState is { } reactionState && _footerSignalFramesLeft > 0)
                {
                    state = reactionState;
                    _footerSignalFramesLeft--;
                    if (_footerSignalFramesLeft == 0)
                    {
                        _footerSignalState = null;
                    }
                }

                mascot = FooterColorMode == MascotColorMode.Ascii
                    ? MascotCandidates.FooterAsciiGlyph(FooterPack.ThreeDCandidate, state)
                    : MascotCandidates.FooterGlyph(FooterPack.ThreeDCandidate, state);
                mascotStyle = state switch
                {
                    MascotVisualState.Error or MascotVisualState.Reconnecting => new CellStyle(ChatPalette.Error),
                    MascotVisualState.Approval => new CellStyle(ChatPalette.Warning),
                    MascotVisualState.Success => new CellStyle(ChatPalette.Success),
                    _ => ChatPalette.Dim,
                };
            }
            else if (!FooterPack.IsBuiltIn)
            {
                long glyphMs = reduced ? 0 : (NowMs >= 0 ? NowMs : Tick * 80);
                mascot = FooterPack.FooterGlyphAt(glyphMs);
            }
            else if (reduced)
            {
                MascotMood mood = _director.Advance(Vm, effectiveMode, 0);
                mascot = AmbientMascot.Frame(0, mood);
            }
            else
            {
                if (signal != MascotReaction.None)
                {
                    _director.Notify(signal, Tick);
                }

                MascotMood mood = _director.Advance(Vm, effectiveMode, Tick);
                if (_director.TryReactionFrame(Tick, out MascotReaction active, out int ridx))
                {
                    mascot = AmbientMascot.ReactionFramesOf(active)[ridx];
                    mascotStyle = MascotDirector.ReactionStyle(active);
                }
                else if (NowMs >= 0 && ShowChrome && mood == MascotMood.Idle)
                {
                    mascot = AmbientMascot.IdleMicroFrame(NowMs);
                }
                else
                {
                    mascot = AmbientMascot.Frame(Tick, mood);
                }
            }
        }

        string shellHintText = string.Empty;
        bool showShellHint = false;
        if (ShellHint.Length > 0 && Rect.Width >= 28)
        {
            shellHintText = PanelChrome.FitOverlayText(ShellHint, Math.Max(1, Rect.Width / 3));
            int hintCells = UnicodeWidth.Width(shellHintText) + 2;
            if (hintCells < Rect.Width - 8)
            {
                showShellHint = true;
                mascot = null;
            }
        }

        Span<StatusSeg> span = _compose;
        int hintReserve = showShellHint ? UnicodeWidth.Width(shellHintText) + 2 : 0;
        int budget = Rect.Width - 1 - hintReserve - (mascot is null ? 0 : AmbientMascot.Width(mascot) + MascotGap);
        TruncateModelSegment(span[..total], rhythm is null ? 0 : 1, budget);
        int kept = StatusBarLayout.Fit(span[..total], budget);
        StatusBarWidget.Paint(buffer, new Rect(Rect.X, Rect.Y, Rect.Width, 1), span[..kept]);

        if (mascot is not null)
        {
            buffer.SetText(Rect.Right - mascot.Length, Rect.Y, mascot, mascotStyle);
        }

        if (showShellHint)
        {
            buffer.SetText(Rect.Right - hintReserve + 1, Rect.Y, shellHintText, ChatPalette.Dim);
        }

        if (ShowChrome)
        {
            // Every painted cell — segment gaps and mascot included — shares the
            // status chrome surface, so no default-background seams appear.
            var panelBg = PanelChrome.PanelBackground;
            for (int x = Rect.X; x < Rect.Right; x++)
            {
                Cell cell = buffer.Get(x, Rect.Y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                buffer.SetStyleAt(x, Rect.Y, new CellStyle(cell.Style.Fg, panelBg, cell.Style.Attrs));
            }
        }

        long flip = _modeFlipMs;
        bool rowCrossfading = false;
        if (flip != long.MinValue)
        {
            if (reduced || !WindowFocused)
            {
                _modeFlipMs = long.MinValue;
            }
            else
            {
                long nowMs = PanelFx.ResolveNowMs(NowMs, Tick);
                if (nowMs > flip)
                {
                    double ramp = PanelFx.AccentRampMs(flip, nowMs);
                    if (ramp >= 1.0)
                    {
                        _modeFlipMs = long.MinValue;
                    }
                    else
                    {
                        PanelFx.BlendRegion(buffer, new Rect(Rect.X, Rect.Y, Rect.Width, 1), ramp);
                        rowCrossfading = true;
                    }
                }
            }
        }

        // Mascot-region crossfades (mascot-brand T1/T3) — skipped while the
        // whole-row mode crossfade already covers them; the reaction overlay
        // wins over the mood crossfade while it owns the cells.
        if (!rowCrossfading && mascot is not null && !reduced)
        {
            var mascotRect = new Rect(Rect.Right - mascot.Length, Rect.Y, mascot.Length, 1);
            if (!_director.BlendReaction(buffer, mascotRect, Tick))
            {
                _ = _director.BlendMoodCrossfade(buffer, mascotRect, Tick);
            }
        }
    }

    private bool SyncFooterRetryReconnecting()
    {
        string? retry = Vm.Retry;
        if (string.IsNullOrEmpty(retry))
        {
            _footerRetrySource = null;
            _footerRetryReconnecting = false;
            return false;
        }

        if (!string.Equals(retry, _footerRetrySource, StringComparison.Ordinal))
        {
            _footerRetrySource = retry;
            _footerRetryReconnecting = retry.Contains("reconnecting", StringComparison.OrdinalIgnoreCase);
        }

        return _footerRetryReconnecting;
    }

    private void TruncateModelSegment(Span<StatusSeg> segments, int modelIndex, int budget)
    {
        if ((uint)modelIndex >= (uint)segments.Length || budget <= 0)
        {
            return;
        }

        string model = segments[modelIndex].Text;
        if (string.IsNullOrEmpty(model))
        {
            return;
        }

        int modelWidth = UnicodeWidth.Width(model.AsSpan());
        if (modelWidth <= 1)
        {
            return;
        }

        int total = StatusBarLayout.TotalWidth(segments);
        if (total <= budget)
        {
            return;
        }

        int maxModel = Math.Max(1, budget - (total - modelWidth));
        if (maxModel >= modelWidth)
        {
            return;
        }

        string cut;
        if (_modelTruncMaxCells != maxModel || !string.Equals(_modelTruncSource, model, StringComparison.Ordinal))
        {
            cut = UnicodeTruncation.Truncate(model, maxModel, UnicodeTruncation.Ellipsis);
            _modelTruncSource = model;
            _modelTruncMaxCells = maxModel;
            _modelTruncResult = cut;
        }
        else
        {
            cut = _modelTruncResult ?? string.Empty;
        }

        if (cut.Length > 0)
        {
            segments[modelIndex] = new StatusSeg(cut, segments[modelIndex].Accent, segments[modelIndex].FixedPriority);
        }
    }

    private void ShiftLeft(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _compose[i] = _compose[i + 1];
        }
    }
}

/// <summary>
/// Sidebar leaf (sprint UI-V2 P4): paints <see cref="SideBarView" />
/// into the resolved rect. Minimum width pins the default 42-column context
/// panel on wide terminals; priority 5 makes it collapse first when the
/// terminal is too narrow (auto-show policy lives in <see cref="SideBarLayout" />).
/// </summary>
public sealed class SideBarPanel : Panel
{
    public const string DefaultId = "chat.sidebar";

    private volatile SideBarState _state = SideBarState.Empty;

    public SideBarPanel(string id, int minWidth = SideBarLayout.DefaultWidth, int priority = 5)
        : base(id, new Size(minWidth, 1), priority)
    {
    }

    /// <summary>Which chrome surface this leaf paints (legacy context, shell sidebar, rail or header).</summary>
    public ShellSidebarDisplayMode DisplayMode { get; set; } = ShellSidebarDisplayMode.Context;

    /// <summary>W16 shell config used by the shell paint path.</summary>
    public ShellChromeConfig Shell { get; set; } = ShellChromeConfig.None;

    /// <summary>Latest W16 shell sidebar snapshot.</summary>
    public ShellSidebarState ShellState { get; set; } = ShellSidebarState.Empty;

    /// <summary>Latest W16 top strip/header snapshot.</summary>
    public ShellHeaderState HeaderState { get; set; } = ShellHeaderState.Empty;

    /// <summary>Updates the solver minimum while the user drags the divider.</summary>
    public void SetWidthFloor(int minWidth)
    {
        SetMinWidth(SideBarLayout.ClampWidth(minWidth));
    }

    /// <summary>Compact chrome hides the expanded context sidebar below the 120×30 breakpoint.</summary>
    public override int CollapseBelowHeight =>
        DisplayMode == ShellSidebarDisplayMode.Context ? SideBarLayout.AutoShowMinHeight : 0;

    /// <summary>Latest sidebar snapshot — replaced wholesale by the host.</summary>
    public SideBarState State
    {
        get => _state;
        set => _state = value ?? SideBarState.Empty;
    }

    /// <summary>Plugin-contributed slots painted below the built-in sections.</summary>
    public IReadOnlyList<SideBarSlot>? Slots { get; set; }

    /// <summary>
    /// Content area inside the sidebar chrome (ratatui <c>Block::inner</c>):
    /// the left <c>│</c> hairline + 1 padding column, the <c>CONTEXT</c> title
    /// row and the 1-cell right margin stay outside — sections start at
    /// (<c>X+2, Y+1</c>) with width <c>W-3</c> (see <see cref="SideBarView"/>).
    /// </summary>
    public override Rect ContentRect => PanelChrome.Inset(Rect, 2, 1, 1, 0);

    public override void Paint(ScreenBuffer buffer)
    {
        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            return;
        }

        if (DisplayMode == ShellSidebarDisplayMode.Context)
        {
            SideBarView.Paint(buffer, Rect, State, Slots);
            PaintContextCollapseHandle(buffer);
            return;
        }

        if (DisplayMode == ShellSidebarDisplayMode.ContextRail)
        {
            ContextSidebarRailView.Paint(buffer, Rect, State);
            return;
        }

        ShellSidebarView.Paint(buffer, Rect, DisplayMode, ShellState, HeaderState, Shell);
    }

    private void PaintContextCollapseHandle(ScreenBuffer buffer)
    {
        if (Rect.Width < 12 || Rect.Height <= 0 || Rect.Y >= buffer.Rows)
        {
            return;
        }

        int x = Rect.Right - 2;
        if (x >= Rect.X && x < buffer.Cols)
        {
            buffer.SetRune(x, Rect.Y, new Rune('›'), new CellStyle(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold));
        }
    }

    /// <summary>True when (col, row) lands on the context collapse handle.</summary>
    public static bool TryHitContextCollapseHandle(Rect rect, int col, int row) =>
        rect.Width >= 3
        && rect.Height > 0
        && row == rect.Y
        && col >= rect.Right - 2
        && col < rect.Right;

    /// <summary>True when (col, row) lands on the collapsed context rail expand handle.</summary>
    public static bool TryHitContextRailExpandHandle(Rect rect, int col, int row) =>
        ContextSidebarRailView.TryHitExpandHandle(rect, col, row);

    /// <summary>True when (col, row) lands on the sidebar header/title row.</summary>
    public bool TryHitHeader(int col, int row) => SideBarView.TryHitHeader(Rect, col, row);
}

/// <summary>Assembled chat screen: timeline above, composer below, status footer.</summary>
public sealed record ChatScreen(
    LayoutTree Tree,
    ChatTimelinePanel Timeline,
    ComposerPanel Composer,
    StatusPanel Status,
    SideBarPanel? Sidebar = null,
    MascotPanel? Mascot = null,
    SessionTabStripPanel? Tabs = null,
    SideBarPanel? Header = null,
    SideBarPanel? ShellSidebar = null)
{
    public const string TimelineId = "chat.timeline";
    public const string ComposerId = "chat.composer";
    public const string StatusId = "chat.status";
    public const string SidebarId = SideBarPanel.DefaultId;
    public const string ShellSidebarId = "chat.shell.sidebar";
    public const string HeaderId = "chat.shell.header";
    public const string MascotId = MascotPanel.DefaultId;
    public const string TabsId = SessionTabStripPanel.DefaultId;

    private ShellChromeConfig _shell = ShellChromeConfig.None;
    private int _shellCols;
    private int _shellRows;
    private int _shellSidebarWidth;
    private SidebarSide _shellAppliedSide = SidebarSide.Left;

    /// <summary>Active W16 shell config (<see cref="ShellChromeConfig.None"/> for the legacy layout).</summary>
    public ShellChromeConfig ShellConfig => _shell;

    /// <summary>True when this screen was built with (or switched to) the W16 shell chrome.</summary>
    public bool SupportsShell => _shell.UsesShellChrome;

    /// <summary>True while a panel page owns the main area.</summary>
    public bool ShellPageActive { get; private set; }

    /// <summary>True while the expanded sidebar is collapsed to the icon rail.</summary>
    public bool ShellCollapsed { get; private set; }

    /// <summary>Active top-level screen mode; see <see cref="SetMode"/>.</summary>
    public ChatScreenMode Mode { get; private set; } = ChatScreenMode.Workspace;

    /// <summary>Edge the sidebar is currently docked to.</summary>
    public SidebarSide SidebarSide { get; private set; } = SidebarSide.Right;

    /// <summary>
    ///     Transcript share of its band, mirroring the <c>timelineRatio</c> passed
    ///     to <see cref="Build" />. Read back by <see cref="SyncTabStrip" /> to
    ///     recompute the band from the viewport, so the tab strip needs no
    ///     knowledge of the solver's internals beyond the ratio itself.
    /// </summary>
    public double TimelineRatio { get; init; } = 0.89;

    /// <summary>
    ///     Rows the transcript refuses to give up. The tab strip may only claim
    ///     what is left over, so a tiny terminal degrades to "no strip" instead
    ///     of "no chat".
    /// </summary>
    public int TimelineMinRows { get; init; } = 4;

    /// <summary>Rows the composer and status row refuse to give up.</summary>
    public int ChromeMinRows { get; init; } = 4;

    /// <summary>
    ///     Engine-side composition of the panels this factory seated in
    ///     <see cref="Tree"/>. Build adapts each panel with
    ///     <see cref="PanelNodeAdapter"/> into a keyed <see cref="FlexSplitNode"/>,
    ///     so the measure/arrange/prepaint/paint pipeline can render the very
    ///     same panels the layout tree owns (#2688 idea 1, wired by #3371).
    ///     The canonical renderer keeps painting <see cref="Tree"/>: this root
    ///     is a second VIEW of those panels, not a second tree, and nothing in
    ///     the default frame path reads it — every existing golden is untouched.
    ///     Null only for a record created outside <see cref="Build"/>.
    /// </summary>
    internal FlexSplitNode? CompositionRoot { get; init; }

    /// <summary>Modal dialog state; seated by <see cref="SyncOverlays"/> (PRIM2c).</summary>
    public DialogOverlay Dialog => OverlaySeats.Dialog;

    /// <summary>Toast queue; seated by <see cref="SyncOverlays"/> (PRIM2c).</summary>
    public ToastOverlay Toasts => OverlaySeats.Toasts;

    /// <summary>
    /// Setup-guide checklist (KILLER_FEATURES §2.7 Feature 9, issue #383);
    /// seated by <see cref="SyncOverlays"/>.
    /// </summary>
    public SetupChecklistOverlay SetupChecklist => OverlaySeats.SetupChecklist;

    /// <summary>
    /// Fullscreen image zoom viewer (KILLER_FEATURES §2.7 Feature 12, issue
    /// #387); seated by <see cref="SyncOverlays"/>.
    /// </summary>
    public ImageViewerOverlay ImageViewer => OverlaySeats.ImageViewer;

    /// <summary>
    /// Screenshot-markup overlay (KILLER_FEATURES §2.7 Feature 14, issue
    /// #400 slice 1/2); seated by <see cref="SyncOverlays"/>. The session lives
    /// in the store (<c>Chat.Markup</c>); this object only paints the snapshot
    /// the host pushes through <see cref="SyncMarkup"/> each frame.
    /// </summary>
    public MarkupOverlay Markup => OverlaySeats.Markup;

    /// <summary>
    /// Floating terminal pane (issue #1491). The attach/detach controller owns
    /// the live session; <see cref="SyncOverlays"/> seats its layer on the z-stack.
    /// </summary>
    public FloatingTerminalController FloatingTerminal => OverlaySeats.FloatingTerminal;

    /// <summary>
    /// Edge sheet (issue #2376). The host owns its open/progress state;
    /// <see cref="SyncOverlays"/> seats its layer on the same z-stack as the
    /// other overlays, so no new overlay plane is introduced.
    /// </summary>
    public SheetOverlay Sheet => OverlaySeats.Sheet;

    private OverlaySeatCoordinator? _overlaySeats;

    private OverlaySeatCoordinator OverlaySeats => _overlaySeats ??= new(Tree);

    /// <summary>Ratio the tab-strip split was last driven to, so a frame that
    /// re-derives the SAME row count claims no damage it did not cause — the
    /// narrow-diff win of #465/#511 must survive the fix that keeps a real row
    /// change honest. Seeded with the ratio <see cref="Build"/> installs: the
    /// transcript keeps the whole band, the strip nothing.</summary>
    private float _tabStripRatio = 1f;

    /// <summary>
    /// PRIM2c seating: reconciles the overlay layers with
    /// <paramref name="viewport"/> (typically the full screen). Hidden layers
    /// are removed so the stack stays empty and frames paint byte-identically
    /// to the panels-only path; visible ones are pushed in the z-order declared
    /// by <see cref="OverlaySeatCoordinator"/>. Idempotent — safe to call every
    /// frame before <see cref="LayoutTree.PaintAll"/>.
    /// </summary>
    public void SyncOverlays(Rect viewport) => OverlaySeats.Sync(viewport);

    /// <summary>
    /// Assembles the chat screen. <paramref name="timeProvider"/> threads the
    /// mascot mood-latch clock (#1026) into the footer and panel directors;
    /// production leaves the default (<see cref="TimeProvider.System"/>).
    /// </summary>
    public static ChatScreen Build(
        Rendering.ComposerController composer,
        StatusViewModel status,
        float timelineRatio = 0.89f,
        int minComposerRows = 3,
        bool includeSidebar = true,
        MascotMode? mascotMode = null,
        bool includeTabStrip = true,
        TimeProvider? timeProvider = null,
        bool enableEntranceFx = true,
        long? fixedTick = null,
        ChatScreenMode mode = ChatScreenMode.Workspace,
        SidebarSide sidebarSide = SidebarSide.Right,
        int sidebarWidth = SideBarLayout.DefaultWidth,
        ShellChromeConfig? shell = null)
    {
        var tree = new LayoutTree();
        bool shellMode = shell is not null && shell.UsesShellChrome && includeSidebar;
        if (shellMode)
        {
            sidebarSide = shell!.Side;
            sidebarWidth = ShellChromeConfig.ClampWidth(shell.Width);
        }
        else
        {
            sidebarWidth = SideBarLayout.ClampWidth(sidebarWidth);
        }

        // Pin the auto-show policy (SideBarLayout.AutoShowMinWidth = 120):
        // with the legacy sidebar present the timeline keeps
        // (AutoShowMinWidth − sidebar width − gap) columns minimum, so the
        // solver collapses the sidebar (priority 5) below 120 total columns
        // in favor of the timeline (priority 10). The W16 shell owns its own
        // responsive visibility in ApplyShellLayout, so its timeline keeps the
        // generic floor instead of the legacy auto-show reservation.
        int timelineMinWidth = includeSidebar && !shellMode
            ? Math.Max(20, SideBarLayout.AutoShowMinWidth - sidebarWidth)
            : 20;
        var timeline = new ChatTimelinePanel(TimelineId, minWidth: timelineMinWidth, minHeight: 4, priority: int.MaxValue);
        var composerPanel = new ComposerPanel(ComposerId, composer, minWidth: 10, minHeight: minComposerRows, priority: 50)
        {
            ShowCard = true,
        };
        var statusRow = new StatusPanel(StatusId, status, minWidth: 10, minHeight: 1, priority: int.MaxValue, timeProvider: timeProvider);
        if (enableEntranceFx)
        {
            timeline.Timeline.EnableEntranceFx();
        }
        else
        {
            timeline.Timeline.DisableEntranceFx();
        }

        if (fixedTick is { } tick)
        {
            timeline.FixedTick = tick;
            statusRow.FixedTick = tick;
        }

        SideBarPanel? sidebar = includeSidebar
            ? new SideBarPanel(SidebarId, minWidth: shellMode ? ShellChromeConfig.ContextSidebarWidth : sidebarWidth, priority: 5)
            : null;
        SideBarPanel? shellSidebar = shellMode
            ? new SideBarPanel(ShellSidebarId, minWidth: ShellChromeConfig.RailWidth, priority: 5)
            : null;
        SideBarPanel? header = shellMode
            ? new SideBarPanel(HeaderId, minWidth: 1, priority: 5)
            : null;

        var tabStrip = includeTabStrip ? new SessionTabStripPanel() : null;

        if (shellMode)
        {
            // W16 shell topology: [header (1 row, hidden in L1/L3)]
            // over horizontal [left shell sidebar (hidden in L2/L4/narrow),
            // [main column (timeline + composer + status) | right context
            // sidebar]]. The context sidebar is a sibling of the whole main
            // column, so it spans the full height below the header and keeps
            // the legacy SideBarView state and mascot dock. Both shell chrome
            // leaves stay mounted so a live preset change only toggles
            // visibility / fixed sizes.
            shellSidebar!.Shell = shell!;
            shellSidebar.DisplayMode = ShellSidebarDisplayMode.Expanded;
            sidebar!.DisplayMode = ShellSidebarDisplayMode.Context;
            header!.Shell = shell!;
            header.DisplayMode = ShellSidebarDisplayMode.Header;
            tree.AddRoot(header);
            tree.Split(HeaderId, SplitDir.Vertical, 0.05f, shellSidebar, gap: 0);
            tree.Split(ShellSidebarId, SplitDir.Horizontal, 0.26f, timeline, gap: 0);
            tree.Split(TimelineId, SplitDir.Horizontal, 0.72f, sidebar, gap: 0);
            tree.SetFixedSize(HeaderId, 1, SplitDir.Vertical);
            tree.SetFixedSize(ShellSidebarId, sidebarWidth, SplitDir.Horizontal);
            tree.SetFixedSize(
                SidebarId,
                ShellChromeConfig.ClampWidth(shell!.ContextWidth),
                SplitDir.Horizontal);
            if (shell.Side == SidebarSide.Right)
            {
                tree.SwapChildren(ShellSidebarId);
            }
        }
        else if (sidebar is not null)
        {
            // The sidebar is a fixed-width root column on the configured
            // edge; the main column owns tabs, timeline, composer and status.
            if (sidebarSide == SidebarSide.Left)
            {
                tree.AddRoot(sidebar);
                tree.Split(SidebarId, SplitDir.Horizontal, 0.26f, timeline, gap: 0);
            }
            else
            {
                tree.AddRoot(timeline);
                tree.Split(TimelineId, SplitDir.Horizontal, 0.74f, sidebar, gap: 0);
            }

            tree.SetFixedSize(SidebarId, sidebarWidth, SplitDir.Horizontal);
        }
        else
        {
            tree.AddRoot(timeline);
        }

        tree.Split(TimelineId, SplitDir.Vertical, timelineRatio, composerPanel, gap: 0);
        tree.Split(ComposerId, SplitDir.Vertical, ratio: 1f - (1f / Math.Max(2, minComposerRows)), statusRow, gap: 0);
        // Flush single-row footer: the status row never grows into dead panel
        // rows below the status line; the extra rows stay in the transcript.
        tree.SetFixedSize(StatusId, 1, SplitDir.Vertical);

        // Issue #389 — the session strip, split off the timeline leaf AFTER the
        // composer and status splits, so it lands inside the band the transcript
        // shares with the composer: the rows it claims come out of the
        // transcript, never out of the input box (the seam the acceptance
        // criteria name explicitly). Splitting earlier would strand it in the
        // composer band, which on a 24-row terminal is exactly 4 rows — all of
        // them the composer's and the status row's minimum.
        //
        // Ratio 1 = the transcript keeps the whole band and the strip gets
        // nothing, so a screen nobody called SyncTabStrip on solves and paints
        // exactly as it did before #389. That is what keeps every existing
        // golden byte-identical; SyncTabStrip is the only thing that ever moves
        // the ratio. Doing it as a ratio rather than an add/remove split keeps
        // the tree's shape (and therefore its row minimum) stable at runtime.
        if (tabStrip is not null)
        {
            tree.Split(TimelineId, SplitDir.Vertical, 1f, tabStrip, gap: 0);
        }

        // Panel/3D-mode mascot (mascot-brand T2): with a sidebar it anchors
        // inside a fixed bottom dock of the sidebar column; without one it
        // keeps the legacy beside-composer slot. The status row sits inside the
        // main column below the composer.
        MascotPanel? mascotPanel = null;
        MascotMode resolved = mascotMode ?? MascotModeEnv.Current;
        if (resolved is MascotMode.Auto)
        {
            resolved = MascotModeEnv.ResolveAuto();
        }

        if ((resolved is MascotMode.Panel or MascotMode.Kitty) && MascotModeEnv.Current is not MascotMode.Off)
        {
            mascotPanel = new MascotPanel(MascotId, status, priority: 4, timeProvider: timeProvider);
            mascotPanel.SetModeProvider(() => StatusPanel.ResolveMode(statusRow.ProjectedState, status));
            mascotPanel.ShowQuipBubble = true;
            if (fixedTick is { } mascotTick)
            {
                mascotPanel.FixedTick = mascotTick;
            }

            statusRow.FooterMascotEnabled = false;
            if (shellMode)
            {
                // W16 shell: dock the mascot in the right context sidebar like
                // legacy; when the context sidebar is hidden, SyncMascotFooter
                // turns the footer/ambient mascot back on.
                mascotPanel.CollapseWithSidebar = true;
                tree.Split(SidebarId, SplitDir.Vertical, 1f, mascotPanel, gap: 0);
                tree.SetFixedSize(MascotId, SideBarLayout.MascotDockRows, SplitDir.Vertical);
            }
            else if (sidebar is not null)
            {
                mascotPanel.CollapseWithSidebar = true;
                tree.Split(SidebarId, SplitDir.Vertical, 1f, mascotPanel, gap: 0);
                tree.SetFixedSize(MascotId, SideBarLayout.MascotDockRows, SplitDir.Vertical);
            }
            else
            {
                tree.Split(ComposerId, SplitDir.Horizontal, 0.88f, mascotPanel, gap: 0);
            }
        }
        else if (resolved is MascotMode.Off)
        {
            statusRow.FooterMascotEnabled = false;
        }

        // #3371 — adapt the panels this factory just seated into the engine
        // node pipeline. Keyed by panel id (not by position) so the prepaint
        // records a node commits stay bound to the panel when siblings move.
        // Construction is inert: an adapter only touches its panel on Arrange
        // and Paint, so no existing frame path changes by having one here.
        var composition = new FlexSplitNode(SplitDir.Vertical);
        composition.Add(new PanelNodeAdapter(timeline), timeline.Id, FlexTrack.Fill());
        composition.Add(new PanelNodeAdapter(composerPanel), composerPanel.Id, FlexTrack.Fill());
        composition.Add(new PanelNodeAdapter(statusRow), statusRow.Id, FlexTrack.Fill());

        var screen = new ChatScreen(tree, timeline, composerPanel, statusRow, sidebar, mascotPanel, tabStrip, header, shellSidebar)
        {
            TimelineRatio = timelineRatio,
            TimelineMinRows = timeline.Min.Height,
            ChromeMinRows = composerPanel.Min.Height + statusRow.Min.Height,
            SidebarSide = sidebarSide,
            CompositionRoot = composition
        };
        if (shellMode)
        {
            screen._shell = shell!;
            screen._shellAppliedSide = shell!.Side;
            screen.ShellCollapsed = shell!.Mode == SidebarMode.Rail;
            screen.ApplyShellLayout(120, 30);
        }

        if (mode == ChatScreenMode.Welcome)
        {
            screen.SetMode(ChatScreenMode.Welcome);
        }

        return screen;
    }

    /// <summary>
    ///     Projects the tab-strip snapshot onto the panel and claims (or releases)
    ///     its rows for the given viewport — the one place that knows both what
    ///     the strip wants and how much room the screen has (#389).
    /// </summary>
    /// <remarks>
    ///     Rows are expressed as a ratio because that is all
    ///     <see cref="LayoutTree" /> can store; recomputing on every frame is
    ///     what keeps it an exact row count. A hidden strip asks for the
    ///     transcript's whole band back, so "≤1 tab" costs nothing and every
    ///     pre-#389 frame stays byte-identical. The transcript's own minimum is
    ///     subtracted first, so a viewport too short for the strip drops the
    ///     strip rather than the chat.
    /// </remarks>
    public void SyncTabStrip(TabStripState strip, int viewportHeight)
    {
        if (Tabs is not { } panel)
            return;

        panel.Strip = strip;

        // The band the strip shares with the transcript. Recomputed from the
        // viewport with the same clamp LayoutTree.SolveNode applies, so the
        // frame is decided from the current size rather than from last frame's
        // rects (which would lag a frame on resize and never recover on a
        // cold start, where no rect exists yet).
        int band = viewportHeight <= 0
            ? 0
            : Math.Clamp(
                (int)Math.Round(viewportHeight * TimelineRatio),
                TimelineMinRows,
                Math.Max(TimelineMinRows, viewportHeight - ChromeMinRows));

        // Rows the transcript insists on are never taken; anything left over is
        // capped at what the strip knows how to draw.
        int rows = strip.ShouldRender
            ? Math.Min(SessionTabStripPanel.PreferredRows, Math.Max(0, band - TimelineMinRows))
            : 0;

        // The split's ratio is the TRANSCRIPT's share of the band, so "the strip
        // gets N rows" is expressed as "the transcript keeps band - N". The
        // arithmetic is one subtraction; the alternative (a strip-side ratio)
        // cannot express "give me almost everything", because the solver clamps
        // the other side to its minimum first.
        float target = band > 0 ? (band - rows) / (float)band : 1f;

        // Same ratio as last frame ⇒ the strip keeps the rows it already has
        // and nothing re-homed, so this frame may stay on the narrow damage
        // path. Re-deriving the identical value must not cost a full scan.
        if (Math.Abs(_tabStripRatio - target) <= 0f)
        {
            return;
        }

        _tabStripRatio = target;
        Tree.SetRatio(TabsId, target);

        // The strip claiming — or releasing — rows re-homes EVERY panel under
        // it: the transcript's last rows, the composer, its INPUT title row and
        // the status row all change row in the same frame. The narrow damage
        // path rescans only the status row and the transcript's own dirty rect,
        // so without this the moved rows are never written and the terminal
        // keeps the previous frame's glyphs over raw background. No block grew
        // — the LAYOUT moved — so this is the honest description.
        Timeline.Timeline.MarkViewportWide();
    }

    /// <summary>
    ///     Pushes the store's markup snapshot into the overlay (issue #400):
    ///     the TEA mirror of <see cref="SyncTabStrip" />. The overlay paints
    ///     only this snapshot and never edits it — every key and click becomes
    ///     a store message the reducer folds.
    /// </summary>
    public void SyncMarkup(MarkupOverlayState snapshot) => Markup.Sync(snapshot);

    /// <summary>
    ///     Swaps the sidebar to the other edge at runtime without rebuilding
    ///     panels: the root horizontal split keeps its children and fixed
    ///     sidebar width, only their left/right order and ratio flip.
    /// </summary>
    public void SetSidebarSide(SidebarSide side)
    {
        if (SupportsShell)
        {
            if (SidebarSide == side && _shell.Side == side)
            {
                return;
            }

            _shell = _shell with { Side = side };
            if (ShellSidebar is not null)
            {
                ShellSidebar.Shell = _shell;
            }

            SyncShellSideOrder(side);
            SidebarSide = side;
            ApplyShellLayout(_shellCols, _shellRows);
            return;
        }

        if (Sidebar is null || SidebarSide == side)
        {
            return;
        }

        if (Tree.SwapRootChildren())
        {
            SidebarSide = side;
        }
    }

    private void SyncShellSideOrder(SidebarSide side)
    {
        if (_shellAppliedSide == side)
        {
            return;
        }

        if (ShellSidebar is not null && Tree.SwapChildren(ShellSidebarId))
        {
            _shellAppliedSide = side;
        }
    }

    /// <summary>
    ///     Hides the sidebar and its embedded mascot while the empty Welcome
    ///     Splash owns the screen, so the splash shows one centered mascot and
    ///     no dead sidebar chrome. Restores both panels after the first prompt.
    /// </summary>
    public void SetWelcomeSidebarHidden(bool hidden)
    {
        if (SupportsShell)
        {
            return;
        }

        if (Sidebar is not null)
        {
            Tree.SetVisible(SidebarId, !hidden);
        }

        if (Mascot is not null)
        {
            Tree.SetVisible(MascotId, !hidden);
        }
    }

    /// <summary>
    /// Keeps the status footer mascot as the fallback when the sidebar dock
    /// has no painted area (collapsed or hidden), and suppresses it while the
    /// Welcome stage owns the screen.
    /// </summary>
    public void SyncMascotFooter(bool welcomeActive)
    {
        if (Mascot is { } mascot)
        {
            Status.FooterMascotEnabled = !welcomeActive
                && (mascot.Rect.Width <= 0 || mascot.Rect.Height <= 0);
        }
    }

    /// <summary>
    /// Switches the top-level mode. Welcome hides every workspace panel so the
    /// full-viewport stage owns the screen; Workspace restores the chrome.
    /// The W16 shell keeps its sidebar/header/status around the welcome scene.
    /// </summary>
    public void SetMode(ChatScreenMode mode)
    {
        if (Mode == mode)
        {
            return;
        }

        Mode = mode;
        if (SupportsShell)
        {
            ApplyShellVisibility();
            return;
        }

        bool visible = mode == ChatScreenMode.Workspace;
        Tree.SetVisible(TimelineId, visible);
        Tree.SetVisible(ComposerId, visible);
        Tree.SetVisible(StatusId, visible);
        if (Tabs is not null)
        {
            Tree.SetVisible(TabsId, visible);
        }

        if (Sidebar is not null)
        {
            Tree.SetVisible(SidebarId, visible);
        }

        if (Mascot is not null)
        {
            Tree.SetVisible(MascotId, visible);
        }
    }

    /// <summary>Updates the live W16 shell config without rebuilding panels.</summary>
    public void SetShellConfig(ShellChromeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (_shell == config)
        {
            if (SupportsShell)
            {
                SyncShellSideOrder(config.Side);
                SidebarSide = config.Side;
            }

            return;
        }

        bool wasShell = SupportsShell;
        _shell = config;
        if (ShellSidebar is { } sidebar && SupportsShell)
        {
            sidebar.Shell = config;
        }

        if (Header is { } header && SupportsShell)
        {
            header.Shell = config;
        }

        if (SupportsShell)
        {
            SyncShellSideOrder(config.Side);
            SidebarSide = config.Side;
        }

        if (SupportsShell && !wasShell && ShellCollapsed == false && config.Mode == SidebarMode.Rail)
        {
            ShellCollapsed = true;
        }
    }

    /// <summary>Sets whether the expanded sidebar is collapsed to the icon rail.</summary>
    public void SetShellCollapsed(bool collapsed) => ShellCollapsed = collapsed;

    /// <summary>Marks whether a panel page currently replaces the main area.</summary>
    public void SetShellPageActive(bool active)
    {
        if (ShellPageActive == active)
        {
            return;
        }

        ShellPageActive = active;
        if (SupportsShell)
        {
            ApplyShellVisibility();
        }
    }

    /// <summary>
    /// Applies the responsive W16 shell layout for the current viewport:
    /// 80×24 collapses to the compact header, 108×34 shows the 28-col sidebar,
    /// 140×40 leaves room for sidebar + chat + right dock (or the right
    /// context sidebar when no right dock is open).
    /// </summary>
    public void ApplyShellLayout(int cols, int rows)
    {
        if (!SupportsShell)
        {
            return;
        }

        _shellCols = cols;
        _shellRows = rows;
        bool narrow = ShellChromeConfig.IsNarrow(cols);
        ShellChromeConfig config = _shell;
        bool topStrip = config.Mode == SidebarMode.Top && !narrow;
        bool offHeader = config.Mode == SidebarMode.Hidden && !narrow;
        bool showHeader = narrow || topStrip || offHeader;
        if (Header is { } header)
        {
            header.Shell = config;
            header.DisplayMode = ShellSidebarDisplayMode.Header;
            header.HeaderState = header.HeaderState with
            {
                Mode = config.Mode,
                IsCompact = narrow,
            };
            Tree.SetVisible(HeaderId, showHeader);
            if (showHeader)
            {
                Tree.SetFixedSize(HeaderId, 1, SplitDir.Vertical);
            }
        }

        bool sidebarMode = config.Mode is SidebarMode.Always or SidebarMode.Rail;
        bool showSidebar = sidebarMode && !narrow && ShellSidebar is not null;
        _shellSidebarWidth = 0;
        if (ShellSidebar is { } sidebar)
        {
            sidebar.Shell = config;
            if (showSidebar)
            {
                int width = config.ResolveSidebarColumns(cols, ShellCollapsed);
                if (!ShellCollapsed && TryFindShellDock(out _))
                {
                    int dockWidth = config.ResolvePanelDockColumns(cols, ShellCollapsed);
                    int maxSide = cols - dockWidth - ShellChromeConfig.MinChatColumns;
                    if (maxSide >= ShellChromeConfig.MinWidth)
                    {
                        width = Math.Min(width, maxSide);
                    }
                }

                _shellSidebarWidth = width;
                sidebar.DisplayMode = ShellCollapsed
                    ? ShellSidebarDisplayMode.Rail
                    : ShellSidebarDisplayMode.Expanded;
                sidebar.SetMinWidth(width);
                Tree.SetVisible(ShellSidebarId, true);
                Tree.SetFixedSize(ShellSidebarId, width, SplitDir.Horizontal);
            }
            else
            {
                Tree.SetVisible(ShellSidebarId, false);
            }
        }

        if (TryFindShellDock(out CellForgeDockPanel? dock) && dock is not null)
        {
            int dockWidth = config.ResolvePanelDockColumns(cols, ShellCollapsed);
            Tree.SetFixedSize(dock.Id, dockWidth, SplitDir.Horizontal);
        }

        ApplyShellVisibility();
    }

    /// <summary>Finds the visible shell dock leaf (left or right placement), if any.</summary>
    public bool TryFindShellDock(out CellForgeDockPanel? dock)
    {
        foreach (Panel panel in Tree.Panels)
        {
            if (panel is CellForgeDockPanel candidate
                && candidate.HostsAnyPlacement
                && candidate.IsVisible
                && candidate.Placement is TuiPanelPlacement.Left or TuiPanelPlacement.Right)
            {
                dock = candidate;
                return true;
            }
        }

        dock = null;
        return false;
    }

    /// <summary>Rectangle of the visible shell panel dock, or empty when closed.</summary>
    public Rect ShellPanelDockRect =>
        TryFindShellDock(out CellForgeDockPanel? dock) && dock is not null ? dock.Rect : default;

    /// <summary>Applies Workspace/Welcome/page visibility for the W16 shell panels.</summary>
    public void ApplyShellVisibility()
    {
        if (!SupportsShell)
        {
            return;
        }

        bool page = ShellPageActive;
        bool welcome = Mode == ChatScreenMode.Welcome;

        // Timeline visible on Welcome reserves the chat column; the stage is
        // painted over the chat rect (timeline + composer band) afterwards.
        // In page mode the dock replaces the timeline band and the composer
        // stays visible below so the status row keeps its exact 1-row geometry.
        Tree.SetVisible(TimelineId, !page);
        Tree.SetVisible(ComposerId, true);
        Tree.SetVisible(StatusId, true);
        if (Tabs is not null)
        {
            Tree.SetVisible(TabsId, false);
        }

        // The right context sidebar shares the main row with the chat (or
        // panel page) column. It hides on Welcome, while a side panel dock is
        // open, and whenever the viewport cannot keep the 60-column chat floor.
        bool sideDock = HasShellDock();
        ShellContextSidebarLayout context = welcome || sideDock
            ? ShellContextSidebarLayout.Hidden
            : _shell.ResolveContextSidebar(_shellCols, _shellRows, _shellSidebarWidth);
        bool contextVisible = context.Visible;
        bool contextCollapsed = context.Collapsed;
        int contextWidth = context.Width;
        if (Sidebar is not null)
        {
            Sidebar.DisplayMode = contextCollapsed
                ? ShellSidebarDisplayMode.ContextRail
                : ShellSidebarDisplayMode.Context;
            Sidebar.SetMinWidth(Math.Max(ShellChromeConfig.ContextRailWidth, contextWidth));
            Tree.SetFixedSize(SidebarId, contextVisible ? contextWidth : 0, SplitDir.Horizontal);
            Tree.SetVisible(SidebarId, contextVisible);
        }

        if (Mascot is not null)
        {
            // The shell mascot is docked at the bottom of the expanded context
            // sidebar; hiding it (rail or responsive hide) lets SyncMascotFooter
            // fall back to the status footer.
            Tree.SetVisible(MascotId, contextVisible && !contextCollapsed);
        }
    }

    private bool HasShellDock()
    {
        foreach (Panel panel in Tree.Panels)
        {
            if (panel is CellForgeDockPanel dock
                && dock.HostsAnyPlacement
                && dock.IsVisible
                && dock.Placement is TuiPanelPlacement.Left or TuiPanelPlacement.Right)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Chat-column rectangle used for the Welcome stage and mascot reservation.</summary>
    public Rect ShellChatRect
    {
        get
        {
            if (!SupportsShell || ShellPageActive || !Timeline.IsVisible)
            {
                return default;
            }

            Rect timeline = Timeline.Rect;
            if (timeline.Width <= 0 || timeline.Height <= 0)
            {
                return default;
            }

            int bottom = Status.Rect.Width > 0 && Status.Rect.Height > 0
                ? Status.Rect.Y
                : timeline.Bottom;
            int height = Math.Max(0, bottom - timeline.Y);
            return height > 0 ? new Rect(timeline.X, timeline.Y, timeline.Width, height) : timeline;
        }
    }

    /// <summary>Mascot rectangle reserved by the Welcome scene, or empty when parked.</summary>
    public Rect ShellWelcomeMascotRect
    {
        get
        {
            if (!SupportsShell || ShellPageActive)
            {
                return default;
            }

            Rect area = ShellChatRect;
            if (area.Width <= 0 || area.Height <= 0)
            {
                return default;
            }

            return Timeline.Stage.ComputeMascotRect(area, Timeline.Stage.SceneId);
        }
    }
}

/// <summary>
/// CF-E-002 wiring (TOP-1 #27): <see cref="LayoutTree"/> leaf hosting every
/// visible panel of one dock placement. The leaf owns no state of its own — each
/// frame it renders its providers through
/// <see cref="CellForgePanelAdapter.RenderToRows(IPanelProvider, UiState, int, int, PanelServices)"/>
/// into its resolved <see cref="Panel.Rect"/> and blits the rows as plain cells.
/// <see cref="StatusPanel"/> / <see cref="ComposerPanel"/> are untouched: dock
/// leaves are extra splits around the timeline band, never replacements.
/// </summary>
public sealed class CellForgeDockPanel : Panel
{
    /// <summary>Layout-tree id of the left-dock leaf.</summary>
    public const string LeftId = "chat.panels.left";

    /// <summary>Layout-tree id of the right-dock leaf.</summary>
    public const string RightId = "chat.panels.right";

    /// <summary>Layout-tree id of the bottom-dock leaf.</summary>
    public const string BottomId = "chat.panels.bottom";

    /// <summary>Collapse priority of the side docks (same as the sidebar: they collapse first).</summary>
    public const int SidePriority = 5;

    /// <summary>Collapse priority of the bottom dock (after side docks, before the timeline).</summary>
    public const int BottomPriority = 6;

    public CellForgeDockPanel(string id, TuiPanelPlacement placement, int priority)
        : base(id, new Size(1, 1), priority)
    {
        Placement = placement;
    }

    /// <summary>Which placement this leaf hosts (Left, Right or Bottom).</summary>
    public TuiPanelPlacement Placement { get; }

    /// <summary>Active provider payload for <see cref="Placement"/> (UX1: at most the <c>PanelArbiter</c> winner; refreshed by <see cref="ChatScreenPanelDock"/>).</summary>
    public IReadOnlyList<IPanelProvider> Providers { get; set; } = Array.Empty<IPanelProvider>();

    /// <summary>Registry view carrying per-panel size overrides (null = every provider uses <c>DefaultSize</c>).</summary>
    public PanelRegistryView? View { get; set; }

    /// <summary>Latest UI snapshot (refreshed by <see cref="ChatScreenPanelDock"/>).</summary>
    public UiState State { get; set; } = new UiState();

    /// <summary>W16 panel page: the provider fills the whole reserved main-area rect.</summary>
    public bool Fill { get; set; }

    /// <summary>W16 shell dock/page: hosts the active winner regardless of its default placement.</summary>
    public bool HostsAnyPlacement { get; set; }

    /// <summary>
    ///     Typed panel dependencies (help/logs/subagents/jump) — #470 replaced the
    ///     <c>IServiceProvider? Services</c> + <c>UiStore? Store</c> pair this leaf used
    ///     to hold. Null degrades gracefully; never a live container in the paint path.
    /// </summary>
    public PanelServices? Services { get; set; }

    /// <summary>
    /// No decor today — the leaf is pure host surface, so the content is the
    /// whole rect. Slice math below still routes through this (never
    /// <see cref="Panel.Rect"/>) so a future frame cannot silently shift the
    /// hosted providers.
    /// </summary>
    public override Rect ContentRect => Rect;

    public override void Paint(ScreenBuffer buffer)
    {
        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            return;
        }

        // Erase first: the back buffer persists across frames, so a shrinking
        // panel (toggle-off, resize, shorter rows) must not leave ghosts. The
        // panel surface matches the mascot sidebar's Panel slot, not the feed.
        buffer.Fill(Rect, Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        if (Providers.Count == 0)
        {
            return;
        }

        Rect body = ContentRect;
        if (HostsAnyPlacement && body.Height >= 1)
        {
            PaintHeader(buffer, body);
            body = PanelChrome.Inset(body, 0, 1, 0, 0);
        }

        if (body.Width <= 0 || body.Height <= 0)
        {
            return;
        }

        if (Placement is TuiPanelPlacement.Left or TuiPanelPlacement.Right)
        {
            PaintSide(buffer, body);
        }
        else
        {
            PaintStacked(buffer, body);
        }
    }

    private void PaintHeader(ScreenBuffer buffer, Rect content)
    {
        var providers = Providers;
        string title = providers.Count > 0 ? providers[0].Title : string.Empty;
        string close = content.Width >= ChatScreenPanelDock.CloseLabel.Length
            ? ChatScreenPanelDock.CloseLabel
            : "[x]";
        int ruleWidth = Math.Max(1, content.Width - close.Length);
        PanelChrome.PaintTitleRow(buffer, content.X, content.Y, ruleWidth, title);
        for (int cx = content.X + ruleWidth; cx < content.Right - close.Length; cx++)
        {
            buffer.SetRune(cx, content.Y, new Rune(PanelChrome.RuleGlyph), PanelChrome.BorderStyle);
        }

        if (content.Width >= close.Length)
        {
            buffer.SetText(content.Right - close.Length, content.Y, close, PanelChrome.FocusRingStyle);
        }
    }

    /// <summary>
    /// Side docks: every provider spans the full leaf width (the region width
    /// already is the max provider size — see <see cref="ChatScreenPanelDock"/>)
    /// and providers share the leaf height in equal slices (last takes the
    /// remainder). UX1 attaches at most one provider per leaf; the shares keep
    /// the paint path robust if a host ever overfills it.
    /// </summary>
    private void PaintSide(ScreenBuffer buffer, Rect content)
    {
        // #1203: hosted providers derive geometry from the inner content rect,
        // never from the outer rect — a future dock frame must not shift slices.
        int y = content.Y;
        int remaining = content.Height;
        // ENG12 #284 (TGui snapshot pattern): Providers is replaced wholesale
        // on visibility changes — pin the reference for this draw pass.
        var providers = Providers;
        for (int i = 0; i < providers.Count && remaining > 0; i++)
        {
            int left = providers.Count - i;
            int h = Math.Max(1, remaining / left);
            h = Math.Min(h, remaining);
            var rows = CellForgePanelAdapter.RenderToStyledRows(providers[i], State, content.Width, h, Services);
            BlitStyled(buffer, content.X, y, content.Width, rows, h);
            y += h;
            remaining -= h;
        }
    }

    /// <summary>
    /// Bottom dock (and any other vertical placement): providers stack top-down,
    /// each reserving its own size (<see cref="PanelRegistryView.GetSize"/> or
    /// <c>DefaultSize</c>) so a panel's rows never shift when a neighbour below
    /// toggles.
    /// </summary>
    private void PaintStacked(ScreenBuffer buffer, Rect content)
    {
        // #1203: see PaintSide — provider slices come from the inner content rect.
        int y = content.Y;
        int remaining = content.Height;
        // ENG12 #284 (TGui snapshot pattern): see PaintSide.
        var providers = Providers;
        for (int i = 0; i < providers.Count && remaining > 0; i++)
        {
            int h = Fill
                ? remaining
                : Math.Min(ChatScreenPanelDock.SizeOf(View, providers[i]), remaining);
            var rows = CellForgePanelAdapter.RenderToStyledRows(providers[i], State, content.Width, h, Services);
            BlitStyled(buffer, content.X, y, content.Width, rows, h);
            y += h;
            remaining -= h;
        }
    }

    /// <summary>
    /// Blits at most <paramref name="h"/> styled rows at (<paramref name="x"/>,
    /// <paramref name="y"/>). Rows are hard-sliced to <paramref name="w"/> columns
    /// as belt-and-braces: builtins pre-clip to the passed geometry themselves, but
    /// a third-party provider that ignores it must not overwrite the neighbouring rect.
    /// </summary>
    private static void BlitStyled(
        ScreenBuffer buffer, int x, int y, int w, IReadOnlyList<PanelLine> rows, int h)
    {
        int n = Math.Min(rows.Count, h);
        for (int i = 0; i < n; i++)
        {
            PaintStyledRow(buffer, x, y + i, w, rows[i]);
        }
    }

    internal static void PaintStyledRow(ScreenBuffer buffer, int x, int y, int w, PanelLine row)
    {
        if (w <= 0)
        {
            return;
        }

        if (row.Spans is { Count: > 0 } spans)
        {
            bool selected = row.Kind == PanelLineKind.Selected;
            PackedColor background = selected ? ChatPalette.Surface2 : ChatPalette.Panel;
            if (selected)
            {
                buffer.Fill(new Rect(x, y, w, 1), Cell.From(new Rune(' '), new CellStyle(bg: background)));
            }

            int col = x;
            int limit = x + w;
            for (int i = 0; i < spans.Count && col < limit; i++)
            {
                PanelSpan span = spans[i];
                string part = span.Text ?? string.Empty;
                int take = Math.Min(part.Length, limit - col);
                if (take <= 0)
                {
                    break;
                }

                CellStyle style = DockStyle(span.Kind);
                if (selected)
                {
                    style = new CellStyle(style.Fg, background, style.Attrs);
                }

                buffer.SetText(col, y, part.AsSpan(0, take), style);
                col += take;
            }

            return;
        }

        CellStyle plain = DockStyle(row.Kind);
        string text = row.Text ?? string.Empty;
        buffer.SetText(x, y, text.AsSpan(0, Math.Min(text.Length, w)), plain);
    }

    internal static CellStyle DockStyle(PanelLineKind kind) => kind switch
    {
        PanelLineKind.Section or PanelLineKind.Accent or PanelLineKind.Selected =>
            new CellStyle(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold),
        PanelLineKind.Label or PanelLineKind.Hint =>
            new CellStyle(ChatPalette.Muted, ChatPalette.Panel),
        PanelLineKind.Value => new CellStyle(ChatPalette.Text, ChatPalette.Panel),
        PanelLineKind.Error => new CellStyle(ChatPalette.Error, ChatPalette.Panel),
        PanelLineKind.Success => new CellStyle(ChatPalette.Success, ChatPalette.Panel),
        PanelLineKind.Warning => new CellStyle(ChatPalette.Warning, ChatPalette.Panel),
        PanelLineKind.Muted => new CellStyle(ChatPalette.Muted, ChatPalette.Panel),
        PanelLineKind.Debug => new CellStyle(ChatPalette.Tool, ChatPalette.Panel),
        PanelLineKind.Separator => new CellStyle(ChatPalette.Border, ChatPalette.Panel),
        _ => new CellStyle(ChatPalette.Text, ChatPalette.Panel),
    };
}

/// <summary>
/// UX1 (#261, part of epic #260): fixed slot layout
/// (feed / composer / ONE active panel / statusline).
/// <see cref="PanelArbiter"/> picks the single active panel (focused, else
/// pinned, else first visible in registration order); at most ONE
/// <see cref="CellForgeDockPanel"/> leaf is attached at a time — side winners
/// dock beside the timeline, every other winner docks between the timeline and
/// the composer. <see cref="TuiPanelPlacement.Center"/> providers are the
/// exception (#381): they live on the modal overlay plane, painted by their own
/// <c>IOverlayLayer</c>, and never take a dock slot. Secondary visible panels
/// stay mounted in <see cref="UiState"/> and are never painted here.
/// <see cref="StatusPanel"/> / <see cref="ComposerPanel"/> keep their ids,
/// rects and paint path — the active leaf only splits the timeline band.
/// Prefer <see cref="AttachPanels"/> (it reserves solver space so the panel
/// never paints over the composer/status rows); the <see cref="PaintBottomStack"/>
/// minimum fallback covers hosts that never attached docks (e.g. lightweight
/// tests, narrow viewports where the solver collapsed the leaf) and paints the
/// arbiter winner only.
/// </summary>
public static class ChatScreenPanelDock
{
    /// <summary>
    /// Effective size of a provider: the <see cref="PanelRegistryView.GetSize"/>
    /// override (rows for Top/Bottom, columns for Left/Right) or the provider's
    /// <c>DefaultSize</c> when no override is stored. At least 1.
    /// </summary>
    internal static int SizeOf(PanelRegistryView? view, IPanelProvider provider)
    {
        int size = view?.GetSize(provider.Id) ?? 0;
        return Math.Max(1, size > 0 ? size : provider.DefaultSize);
    }

    /// <summary>Visible close affordance on a shell dock/page header.</summary>
    public const string CloseLabel = "[x] close";

    /// <summary>True when the close affordance on a shell dock/page header was hit.</summary>
    public static bool TryHitDockClose(CellForgeDockPanel dock, int col, int row)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(dock);
        Rect rect = dock.Rect;
        int labelWidth = rect.Width >= CloseLabel.Length ? CloseLabel.Length : 3;
        return dock.HostsAnyPlacement
            && rect.Width >= labelWidth
            && rect.Height > 0
            && row == rect.Y
            && col >= rect.Right - labelWidth
            && col < rect.Right;
    }

    /// <summary>True when at least one dock leaf is currently attached to the tree.</summary>
    public static bool HasDocks(ChatScreen screen)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(screen);
        foreach (var panel in screen.Tree.Panels)
        {
            if (panel is CellForgeDockPanel)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Attaches the single active panel leaf from <see cref="PanelArbiter"/>
    /// (focused, else pinned, else first visible in registration order).
    /// Idempotent: previous dock leaves are removed first, so re-attaching on a
    /// visibility/size change never duplicates leaves. The tree is left solved
    /// for (<paramref name="viewportWidth"/>, <paramref name="viewportHeight"/>);
    /// <see cref="StatusPanel"/> / <see cref="ComposerPanel"/> keep their ids,
    /// rects and paint path — the leaf only splits the timeline band.
    /// Geometry: a Bottom (or Top / Center / FloatingTab) winner splits the
    /// timeline vertically (lands between timeline and composer, like Spectre's
    /// Bottom-above-Input); a Left / Right winner splits the timeline
    /// horizontally with a 1-column gap (like the sidebar).
    /// <see cref="LayoutTree.Split"/> always appends the new leaf as B
    /// (right/below). With no visible panel nothing is attached.
    /// </summary>
    public static void AttachPanels(
        ChatScreen screen,
        PanelRegistry registry,
        UiState state,
        PanelServices? services,
        int viewportWidth,
        int viewportHeight)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(screen);
        Harbor.Abstractions.Extensions.Ensure.NotNull(registry);
        Harbor.Abstractions.Extensions.Ensure.NotNull(state);

        foreach (string id in new[] { CellForgeDockPanel.LeftId, CellForgeDockPanel.RightId, CellForgeDockPanel.BottomId })
        {
            foreach (var panel in screen.Tree.Panels)
            {
                if (panel.Id == id)
                {
                    screen.Tree.Remove(id);
                    break;
                }
            }
        }

        if (screen.SupportsShell)
        {
            screen.SetShellPageActive(false);
            RefreshShellLayout(screen, viewportWidth, viewportHeight);
        }

        var view = registry.View(state);

        bool timelinePresent = false;
        foreach (var panel in screen.Tree.Panels)
        {
            if (panel.Id == ChatScreen.TimelineId)
            {
                timelinePresent = true;
                break;
            }
        }

        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.Tree.Solve(viewportWidth, viewportHeight);
        }

        if (!timelinePresent)
        {
            return;
        }

        // UX1: exactly one panel owns the slot — everything secondary goes
        // modal (stays mounted in UiState, never painted by the dock).
        var active = PanelArbiter.ResolveActive(view.Providers, state);
        if (active is null || active.DefaultPlacement == TuiPanelPlacement.Center)
        {
            // Center = modal overlay plane (#381): the provider is painted by its
            // own IOverlayLayer, never by a dock leaf — the dock slot it used to
            // occupy stays released.
            if (screen.SupportsShell)
            {
                screen.SetShellPageActive(false);
                RefreshShellLayout(screen, viewportWidth, viewportHeight);
            }

            return;
        }

        if (screen.SupportsShell)
        {
            ShellPanelsPlacement placement = screen.ShellConfig.ResolvePanelsPlacement(viewportWidth);
            if (placement == ShellPanelsPlacement.Page)
            {
                AttachShellPage(screen, view, active, state, services, viewportWidth, viewportHeight);
            }
            else
            {
                AttachShellDock(screen, view, active, state, services, viewportWidth, viewportHeight);
            }

            return;
        }

        if (active.DefaultPlacement == TuiPanelPlacement.Left)
        {
            AttachSide(screen, view, active, TuiPanelPlacement.Left, CellForgeDockPanel.LeftId, state, services, viewportWidth, viewportHeight);
        }
        else if (active.DefaultPlacement == TuiPanelPlacement.Right)
        {
            AttachSide(screen, view, active, TuiPanelPlacement.Right, CellForgeDockPanel.RightId, state, services, viewportWidth, viewportHeight);
        }
        else
        {
            AttachBottom(screen, view, active, state, services, viewportWidth, viewportHeight);
        }

        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.Tree.Solve(viewportWidth, viewportHeight);
        }
    }

    private static void AttachShellPage(
        ChatScreen screen,
        PanelRegistryView view,
        IPanelProvider active,
        UiState state,
        PanelServices? services,
        int viewportWidth,
        int viewportHeight)
    {
        var leaf = new CellForgeDockPanel(CellForgeDockPanel.BottomId, TuiPanelPlacement.Bottom, CellForgeDockPanel.BottomPriority)
        {
            Providers = new[] { active },
            View = view,
            State = state,
            Services = services,
            Fill = true,
            HostsAnyPlacement = true,
        };
        int height = Math.Max(1, viewportHeight);
        ScreenBuilder.AttachLeaf(screen.Tree, ChatScreen.TimelineId, SplitDir.Vertical, leaf, height, gap: 0);
        screen.SetShellPageActive(true);
        RefreshShellLayout(screen, viewportWidth, viewportHeight);
        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.Tree.Solve(viewportWidth, viewportHeight);
        }
    }

    private static void AttachShellDock(
        ChatScreen screen,
        PanelRegistryView view,
        IPanelProvider active,
        UiState state,
        PanelServices? services,
        int viewportWidth,
        int viewportHeight)
    {
        screen.SetShellPageActive(false);
        screen.ApplyShellVisibility();
        bool left = screen.ShellConfig.PanelsSide == SidebarSide.Left;
        var leaf = new CellForgeDockPanel(
            left ? CellForgeDockPanel.LeftId : CellForgeDockPanel.RightId,
            left ? TuiPanelPlacement.Left : TuiPanelPlacement.Right,
            CellForgeDockPanel.SidePriority)
        {
            Providers = new[] { active },
            View = view,
            State = state,
            Services = services,
            HostsAnyPlacement = true,
        };
        int width = screen.ShellConfig.ResolvePanelDockColumns(Math.Max(1, viewportWidth), screen.ShellCollapsed);
        ScreenBuilder.AttachLeaf(screen.Tree, ChatScreen.TimelineId, SplitDir.Horizontal, leaf, width, gap: 0);
        if (left)
        {
            _ = screen.Tree.SwapChildren(leaf.Id);
        }

        // Pin the dock width: RefreshShellLayout hides the context sidebar
        // right after this, widening the main column, so a ratio derived from
        // the narrower pre-hide timeline would leave the dock too wide.
        screen.Tree.SetFixedSize(leaf.Id, width, SplitDir.Horizontal);
        RefreshShellLayout(screen, viewportWidth, viewportHeight);
        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.Tree.Solve(viewportWidth, viewportHeight);
        }
    }

    private static void RefreshShellLayout(ChatScreen screen, int viewportWidth, int viewportHeight)
    {
        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.ApplyShellLayout(viewportWidth, viewportHeight);
        }
        else
        {
            screen.ApplyShellVisibility();
        }
    }

    private static void AttachBottom(
        ChatScreen screen,
        PanelRegistryView view,
        IPanelProvider active,
        UiState state,
        PanelServices? services,
        int viewportWidth,
        int viewportHeight)
    {
        int h = SizeOf(view, active);
        var leaf = new CellForgeDockPanel(CellForgeDockPanel.BottomId, TuiPanelPlacement.Bottom, CellForgeDockPanel.BottomPriority)
        {
            Providers = new[] { active },
            View = view,
            State = state,
            Services = services,
        };
        // Ratio math lives in ScreenBuilder.AttachLeaf (#1201): the single
        // home for the bottom/side reservation so both stay identical.
        ScreenBuilder.AttachLeaf(screen.Tree, ChatScreen.TimelineId, SplitDir.Vertical, leaf, h, gap: 0);
        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.Tree.Solve(viewportWidth, viewportHeight);
        }
    }

    private static void AttachSide(
        ChatScreen screen,
        PanelRegistryView view,
        IPanelProvider active,
        TuiPanelPlacement placement,
        string leafId,
        UiState state,
        PanelServices? services,
        int viewportWidth,
        int viewportHeight)
    {
        var leaf = new CellForgeDockPanel(leafId, placement, CellForgeDockPanel.SidePriority)
        {
            Providers = new[] { active },
            View = view,
            State = state,
            Services = services,
        };
        // Same single home as AttachBottom (#1201): columns with a 1-column gap.
        int w = Math.Max(1, SizeOf(view, active));
        ScreenBuilder.AttachLeaf(screen.Tree, ChatScreen.TimelineId, SplitDir.Horizontal, leaf, w, gap: 1);
        if (viewportWidth > 0 && viewportHeight > 0)
        {
            screen.Tree.Solve(viewportWidth, viewportHeight);
        }
    }

    /// <summary>
    /// Refreshes the payload (providers / view / state / services) of already
    /// attached dock leaves without tree surgery. Only the
    /// <see cref="PanelArbiter"/> winner keeps its rows: a leaf hosting the
    /// winner shows just it, every other attached leaf is emptied (it paints
    /// nothing until the host reclaims the space via <see cref="AttachPanels"/>).
    /// Call once per frame (or on every <see cref="UiState"/> change) so rows
    /// track the latest snapshot; call <see cref="AttachPanels"/> when the
    /// visible set or sizes change.
    /// </summary>
    public static void UpdatePanels(ChatScreen screen, PanelRegistry registry, UiState state, PanelServices? services = null)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(screen);
        Harbor.Abstractions.Extensions.Ensure.NotNull(registry);
        Harbor.Abstractions.Extensions.Ensure.NotNull(state);

        var view = registry.View(state);
        var active = PanelArbiter.ResolveActive(view.Providers, state);
        foreach (var panel in screen.Tree.Panels)
        {
            if (panel is CellForgeDockPanel dock)
            {
                dock.Providers = active is not null
                    && (dock.HostsAnyPlacement || HostsWinner(dock.Placement, active.DefaultPlacement))
                    ? new[] { active }
                    : Array.Empty<IPanelProvider>();
                dock.View = view;
                dock.State = state;
                dock.Services = services;
            }
        }
    }

    /// <summary>
    /// True when the leaf of <paramref name="leafPlacement"/> is the slot for a
    /// winner of <paramref name="winnerPlacement"/>: side leaves host their own
    /// side, the bottom leaf hosts everything else (Bottom / Top / FloatingTab —
    /// one slot under the timeline, never a paint-over). <c>Center</c> (#381) is
    /// the modal overlay plane and never docks.
    /// </summary>
    private static bool HostsWinner(TuiPanelPlacement leafPlacement, TuiPanelPlacement winnerPlacement) =>
        leafPlacement == winnerPlacement
        || (leafPlacement == TuiPanelPlacement.Bottom
            && winnerPlacement != TuiPanelPlacement.Left
            && winnerPlacement != TuiPanelPlacement.Right
            && winnerPlacement != TuiPanelPlacement.Center);

    /// <summary>
    /// Routes a key to the focused panel's <c>OnKey</c> via
    /// <see cref="CellForgePanelAdapter.RouteKey"/>. Returns false (falls through
    /// to the host's default key map) when nothing is focused, the focused id is
    /// unknown to the registry, or the panel is not in
    /// <see cref="TuiPanelState.Focused"/> — <c>Build</c> runs for every visible
    /// state, but <c>OnKey</c> is a focus-only contract. Center-placed providers
    /// (#381) are excluded because they are not docked, so the dock is not where
    /// they live.
    /// </summary>
    /// <remarks>
    ///     (#858) The exclusion used to be justified by the modal overlay plane — the
    ///     comment claimed Center-placed providers take keys via their
    ///     <c>IOverlayLayer.OnKey</c> rather than the dock. That was the load-bearing
    ///     reason and it was false: <see cref="OverlayStack.RouteKey" /> has no product
    ///     call site, and no product code constructs a Center-placed provider layer.
    ///     The host keys the /jump frame itself, in
    ///     <c>ReplInputLoop.HandleKeyAsync</c> (#857). The stated reason is now the true
    ///     one, which keeps the branch honest without pretending the overlay plane is live.
    /// </remarks>
    public static bool RoutePanelKey(
        PanelRegistry registry,
        UiState state,
        UiKey key,
        PanelServices? services,
        int width = 80,
        int height = 24,
        ShellChromeConfig? shell = null)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(registry);
        Harbor.Abstractions.Extensions.Ensure.NotNull(state);

        string? id = state.Ui.FocusedPanelId;
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        var provider = registry.Get(id);
        if (provider is null)
        {
            return false;
        }

        // #381: Center-placed providers are not docked, so they never take a key
        // through the dock. (#858: this comment used to justify that with the modal
        // overlay plane — no product host calls OverlayStack.RouteKey, so it was a
        // reason for a branch that does not exist.)
        if (provider.DefaultPlacement == TuiPanelPlacement.Center)
        {
            return false;
        }

        var view = registry.View(state);
        if (view.GetState(id) != TuiPanelState.Focused)
        {
            return false;
        }

        // Geometry mirrors the actual dock layout. In the W16 shell the right
        // dock width and full-page area come from the shell policy, not from
        // the provider's DefaultPlacement/DefaultSize.
        int w;
        int h;
        if (shell is not null && shell.UsesShellChrome)
        {
            ShellPanelsPlacement effective = shell.ResolvePanelsPlacement(Math.Max(1, width));
            if (effective == ShellPanelsPlacement.Dock)
            {
                w = ShellChromeConfig.ResolveDockWidth(Math.Max(1, width));
                h = Math.Max(1, height);
            }
            else
            {
                w = Math.Max(1, width);
                h = Math.Max(1, height);
            }
        }
        else
        {
            // Legacy renderers: side panels are width-bound, stacked panels
            // height-bound; the other axis gets the caller's fallback.
            w = provider.DefaultPlacement is TuiPanelPlacement.Left or TuiPanelPlacement.Right
                ? SizeOf(view, provider)
                : Math.Max(1, width);
            h = provider.DefaultPlacement is TuiPanelPlacement.Left or TuiPanelPlacement.Right
                ? Math.Max(1, height)
                : SizeOf(view, provider);
        }

        return CellForgePanelAdapter.RouteKey(provider, key, new PanelContext(state, w, h, services));
    }

    /// <summary>
    /// Minimum fallback when no dock regions exist (docks never attached, or the
    /// solver collapsed the leaf on a narrow viewport): paints the
    /// <see cref="PanelArbiter"/> winner — any placement — as a single slot under
    /// <paramref name="timelineRect"/>, reserving its own size. Returns the rows
    /// painted. Unlike <see cref="AttachPanels"/> this reserves no
    /// <see cref="LayoutTree"/> space: the slot is blanked before blitting, so it
    /// paints over whatever the tree put below the timeline (usually the
    /// composer/status rows). Hosts that can afford tree surgery must prefer
    /// <see cref="AttachPanels"/>.
    /// </summary>
    public static int PaintBottomStack(
        ScreenBuffer buffer,
        Rect timelineRect,
        PanelRegistry registry,
        UiState state,
        PanelServices? services)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(buffer);
        Harbor.Abstractions.Extensions.Ensure.NotNull(registry);
        Harbor.Abstractions.Extensions.Ensure.NotNull(state);

        var view = registry.View(state);
        var active = PanelArbiter.ResolveActive(view.Providers, state);
        if (active is null || active.DefaultPlacement == TuiPanelPlacement.Center || timelineRect.Width <= 0)
        {
            // Center (#381) is the modal overlay plane, not the bottom stack.
            return 0;
        }

        int y = timelineRect.Bottom;
        int h = Math.Min(SizeOf(view, active), buffer.Rows - y);
        if (h <= 0)
        {
            return 0;
        }

        buffer.Fill(new Rect(timelineRect.X, y, timelineRect.Width, h),
            Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        var rows = CellForgePanelAdapter.RenderToStyledRows(active, state, timelineRect.Width, h, services);
        int n = Math.Min(rows.Count, h);
        for (int r = 0; r < n; r++)
        {
            CellForgeDockPanel.PaintStyledRow(buffer, timelineRect.X, y + r, timelineRect.Width, rows[r]);
        }

        return h;
    }
}
