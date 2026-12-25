using System.Text;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Effects;
using Harbor.Tui.CellForge.Rendering;
// #436: the diff side of this session speaks the ENGINE grid (DiffEngine,
// BufferSwapChain and the swap offers are engine APIs), qualified explicitly
// through EngineCells. Painters speak the Rendering vocabulary (assembly-wide
// aliases), so BACK-for-painters is a separate Rendering buffer below.
using EngineCells = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
/// Owns the alt-screen frame pipeline (celldiff §0/§4): BACK buffer for
/// painters, FRONT mirrored through the <see cref="DiffEngine"/>, one atomic
/// flush per frame wrapped in synchronized output.
///
/// Resize policy (ratatui): horizontal shrink ⇒ Erase-in-display before the
/// frame to kill soft-wrap artifacts; every geometry change invalidates both
/// grids so the next frame is a clean full repaint from state.
/// </summary>
public sealed class ScreenSession
{
    private EngineCells.ScreenBuffer _back;
    private readonly DiffEngine _engine;
    private readonly AnsiWriter _writer;
    private readonly BufferSwapChain _swapChain = new();
    private readonly Func<(int Cols, int Rows)>? _sizeSource;
    private bool _eraseBeforeNextFrame;
    private Func<long>? _deltaClock;
    private long _lastEffectClockMs = -1;
    private bool _effectSettlePending;

    // R6 frame contract (ratatui draw order): cursor requested for the
    // in-flight frame — placed after the diff, before the backend write.
    // Per-frame state: emitted once by the next flush, dropped on abort.
    private (int X, int Y)? _pendingCursor;

    // DECTCEM visibility the host asked for, and the last value emitted to the
    // terminal. Null means unknown/unchanged: the alt-screen enter sequence hid
    // the cursor already, so a steady frame writes no visibility bytes.
    private bool? _hardwareCursorVisible;
    private bool? _pendingHardwareCursorVisible;

    /// <summary>
    ///     Pending terminal-title bytes (#3102). Built once by
    ///     <see cref="TerminalTitleWriter" /> when the run's activity changes
    ///     and shipped with the next frame, so the OSC sequence never becomes
    ///     a side channel outside the frame's single backend write.
    /// </summary>
    private byte[]? _pendingTerminalTitle;

    /// <summary>
    /// Painter-side BACK buffer (#436: the engine is a standalone leaf, so the
    /// painters and the differ no longer share a grid type). Panels, overlays
    /// and the layout tree paint HERE in the Rendering vocabulary; the flush
    /// copies it into the engine <see cref="Back" /> staging buffer (exact
    /// cell-for-cell copy, zero allocations on the steady path) and diffs
    /// from there. Persists across frames like the old shared BACK, so partial
    /// painters keep working; resized/invalidated alongside it.
    /// </summary>
    private ScreenBuffer _paint;

    /// <summary>Painter-side BACK grid: the buffer panels and overlays paint into.</summary>
    public ScreenBuffer PaintBuffer => _paint;

    /// <summary>A frame is open between <see cref="BeginFrame"/> and its
    /// flush — gates <see cref="AbortFrame"/> so the scope stays idempotent
    /// after a shipped frame.</summary>
    private bool _frameInFlight;

    public ScreenSession(AnsiWriter writer, int cols, int rows, Func<(int Cols, int Rows)>? sizeSource = null)
        : this(writer, cols, rows, sizeSource, ScreenCapabilities.Detect())
    {
    }

    /// <summary>Deterministic constructor seam: callers pass the exact probe verdicts.</summary>
    internal ScreenSession(
        AnsiWriter writer,
        int cols,
        int rows,
        Func<(int Cols, int Rows)>? sizeSource,
        ScreenCapabilities capabilities)
    {
        _writer = writer;
        _back = new EngineCells.ScreenBuffer(cols, rows);
        _paint = new ScreenBuffer(cols, rows);
        _engine = new DiffEngine(cols, rows);
        _sizeSource = sizeSource;
        CurrentCols = cols;
        CurrentRows = rows;
        Hyperlinks = new HyperlinkTable(cols, rows) { Enabled = capabilities.Hyperlinks };

        // Issue #2219: every cheap protocol gets its own capability-gated
        // emitter. All default to inert, so an unprobed/CI terminal gets the
        // exact classic frame. Probes are environmental (no safe wire query).
        UnderlineColors = new UnderlineColorTable(cols, rows)
        {
            Enabled = capabilities.UnderlineColors,
        };
        ProgramStatus = new ProgramStatusEmitter { Enabled = capabilities.ProgramStatus };
        Progress = new ProgressEmitter { Enabled = capabilities.Progress };
        WorkingDirectory = new WorkingDirectoryEmitter { Enabled = capabilities.WorkingDirectory };
        CursorShape = new CursorShapeEmitter { Enabled = capabilities.CursorShape };
    }

    /// <summary>Environment-probe verdicts captured once per session.</summary>
    internal readonly record struct ScreenCapabilities(
        bool Hyperlinks,
        bool UnderlineColors,
        bool ProgramStatus,
        bool Progress,
        bool WorkingDirectory,
        bool CursorShape)
    {
        /// <summary>All optional protocol emitters off — the classic frame.</summary>
        public static ScreenCapabilities None => default;

        /// <summary>Reads the process environment once, matching production.</summary>
        public static ScreenCapabilities Detect() => new(
            Osc8HyperlinkProbe.Detect(),
            TerminalProtocolProbe.DetectUnderlineStyles(),
            TerminalProtocolProbe.DetectOsc7501(),
            TerminalProtocolProbe.DetectOsc94Progress(),
            TerminalProtocolProbe.DetectOsc7Cwd(),
            TerminalProtocolProbe.DetectDecscusr());
    }

    /// <summary>
    /// OSC 8 hyperlink side-table (issue #2217). Painters attach a URL to a
    /// cell here; the flush wraps that cell's visible rune in zero-width
    /// escape bytes, so the link occupies no column and Cell stays 16 bytes.
    /// When the capability probe said no OSC 8, <see cref="HyperlinkTable.Enabled"/>
    /// is false and only visible text reaches the terminal.
    /// </summary>
    public HyperlinkTable Hyperlinks { get; }

    /// <summary>
    /// Per-cell underline color side-table (issue #2219). Painters set a color
    /// here; the flush folds SGR 58/59 into the cell's style delta. Disabled
    /// unless the underline-style probe confirmed support.
    /// </summary>
    public UnderlineColorTable UnderlineColors { get; }

    /// <summary>OSC 7501 program status state (#2219).</summary>
    public ProgramStatusEmitter ProgramStatus { get; }

    /// <summary>OSC 9;4 progress state (#2219).</summary>
    public ProgressEmitter Progress { get; }

    /// <summary>OSC 7 working-directory report (#2219).</summary>
    public WorkingDirectoryEmitter WorkingDirectory { get; }

    /// <summary>DECSCUSR cursor shape (#2219).</summary>
    public CursorShapeEmitter CursorShape { get; }

    public EngineCells.ScreenBuffer Back => _back;

    public EngineCells.ScreenBuffer Front => _engine.Front;

    public DiffEngine Engine => _engine;

    /// <summary>
    /// True when the writer's backend can ship a frame synchronously, i.e.
    /// when <see cref="FlushFrame"/> is usable. False means this session is
    /// async-only and must be flushed with <see cref="FlushFrameAsync"/> —
    /// an <see cref="ITerminalBackend"/> that is not an
    /// <see cref="ISyncTerminalBackend"/> cannot back the sync twin (issue
    /// #468).
    /// </summary>
    public bool SupportsSyncFlush => _writer.SupportsSyncWrites;

    /// <summary>Lock-free buffer handoff used by <see cref="OfferSwap"/> /
    /// <see cref="AdoptPendingSwap"/> (renderer-moat hot-swap runtime).</summary>
    public BufferSwapChain SwapChain => _swapChain;

    /// <summary>
    /// Post-render effect pipeline (renderer-moat T3). Fill its slots before
    /// the flush; <see cref="FlushFrame"/>/<see cref="FlushFrameAsync"/> arm it
    /// on the engine when non-empty — the diff then re-styles selected cells
    /// after selection and before SGR encoding, and FRONT keeps mirroring the
    /// terminal through the transform.
    /// </summary>
    public PostFxPipeline Effects { get; } = new();

    /// <summary>Pre-diff effect batch applied to BACK after paint copy and before the diff.</summary>
    public EffectBatch PreDiffEffects { get; } = new();

    /// <summary>Result of the last pre-diff effect stage.</summary>
    public EffectFrameState LastEffectState { get; private set; } = new(false, 0f);

    public int CurrentCols { get; private set; }
    public int CurrentRows { get; private set; }

    /// <summary>
    /// R6 frame contract (ratatui root rule): the frame's root area is ALWAYS
    /// the full screen — painters must derive every rect from here and never
    /// assume a (0,0) origin of their own.
    /// </summary>
    public Rect FrameArea => new(0, 0, CurrentCols, CurrentRows);

    /// <summary>Supplies the monotonic millisecond clock used to advance pre-diff effects.</summary>
    public void SetDeltaClock(Func<long>? clock)
    {
        _deltaClock = clock;
        _lastEffectClockMs = -1;
    }

    /// <summary>Cursor requested for the in-flight frame, if any.</summary>
    public (int X, int Y)? CursorPosition => _pendingCursor;

    /// <summary>
    /// R6 frame contract: ratatui places the cursor after the diff and before
    /// the backend write. The position is clamped into
    /// <see cref="FrameArea"/>, emitted once by the next flush (after the
    /// cells, before EndFrame) and then cleared; an aborted frame drops it.
    /// </summary>
    public void SetCursor(int x, int y) =>
        _pendingCursor = (
            Math.Clamp(x, 0, Math.Max(0, CurrentCols - 1)),
            Math.Clamp(y, 0, Math.Max(0, CurrentRows - 1)));

    /// <summary>
    /// Requests DECTCEM reset for the next frame. Whole-screen CellForge hosts
    /// paint their own caret, so the hardware cursor must stay hidden even
    /// after DECSCUSR/terminal quirks; repeated hides after the first emission
    /// are elided.
    /// </summary>
    public void HideHardwareCursor() => _pendingHardwareCursorVisible = false;

    /// <summary>Requests DECTCEM reset and forces it onto the next frame even
    /// when the last emitted state was already hidden (e.g. after a DECSCUSR
    /// shape change that some terminals answer by re-showing the cursor).</summary>
    public void ForceHideHardwareCursor()
    {
        _pendingHardwareCursorVisible = false;
        _hardwareCursorVisible = null;
    }

    /// <summary>Hides the hardware cursor and parks it at a harmless cell so a
    /// terminal that ignores DECTCEM cannot draw the cursor across content.</summary>
    public void HideAndParkHardwareCursor(int x = 0, int y = 0)
    {
        ForceHideHardwareCursor();
        SetCursor(x, y);
    }

    /// <summary>Requests DECTCEM set for the next frame (inline/foreign modes).</summary>
    public void ShowHardwareCursor() => _pendingHardwareCursorVisible = true;

    /// <summary>True when hidden was the last visibility emitted, null before the first request.</summary>
    public bool? HardwareCursorHidden =>
        _hardwareCursorVisible is { } visible ? !visible : null;

    /// <summary>R6 frame-contract hook (ratatui <c>CompletedFrame</c>): what a
    /// shipped frame covered and where it left the cursor.</summary>
    public readonly record struct CompletedFrame(Rect Area, (int X, int Y)? Cursor, bool Shipped);

    /// <summary>
    /// R6 frame-contract hook: describes the last shipped frame. Updated only
    /// by shipped flushes; aborted frames leave it untouched.
    /// </summary>
    public CompletedFrame LastFrame { get; private set; } = new(new Rect(0, 0, 0, 0), null, false);

    /// <summary>
    /// Inline-image placements for the current frame (KILLER_FEATURES §2.7
    /// Feature 12, issue #387). <see cref="BeginFrame" /> drops last frame's
    /// placements and <see cref="FlushFrameAsync" /> emits this frame's after
    /// the cell diff, so the escape payloads ride the same backend write as
    /// the cells and never enter dirty-rect accounting.
    /// </summary>
    public InlineImageLayer Images { get; } = new();

    /// <summary>Per-frame autoresize check (ratatui policy: the render tick is
    /// the single point of truth about terminal size).</summary>
    public void CheckAutoSize()
    {
        if (_sizeSource is null)
        {
            return;
        }

        var (cols, rows) = _sizeSource();
        ApplyResize(cols, rows);
    }

    /// <summary>Applies new geometry. Deduplicates; records Erase-in-display
    /// requirement for horizontal shrink.</summary>
    public void Resize(int cols, int rows)
    {
        ApplyResize(cols, rows);
    }

    /// <summary>
    /// Marks a screen region damaged for the next flush — the diff then
    /// rescans only hinted regions (partial-scan mode) instead of the whole
    /// grid. Damage is CONSERVATIVE by contract: every region a frame might
    /// have touched must be hinted, or callers fall back to
    /// <see cref="DamageAll"/> / no hints (plain full scan).
    /// </summary>
    public void Damage(in Rect rect) =>
        _engine.FrameHint(new EngineCells.Rect(rect.X, rect.Y, rect.Width, rect.Height));

    /// <summary>
    /// Forces the next flush to a full scan (the no-hints path) — used when
    /// damage is broad or untrackable: resize, theme swap, layout animation,
    /// appends that shift whole viewports.
    /// </summary>
    public void DamageAll() => _engine.ClearHints();

    // ── Hot-swap runtime (renderer-moat T2) ────────────────────────────────

    /// <summary>
    /// Publishes a replacement BACK/FRONT pair from ANY thread — the lock-free
    /// handoff behind ConsoleEx ↔ Avalonia ↔ Blazor buffer swaps. The render
    /// loop keeps running untouched: the offer is adopted atomically at the
    /// next <see cref="BeginFrame"/> (single reference swap, both grids
    /// invalidated → one clean full repaint, never a torn frame). Last
    /// writer wins; a displaced offer's buffers are recycled to the pool by Publish.
    /// </summary>
    public void OfferSwap(EngineCells.ScreenBuffer back, EngineCells.ScreenBuffer front)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(front.Cols, back.Cols);
        ArgumentOutOfRangeException.ThrowIfNotEqual(front.Rows, back.Rows);
        _swapChain.Publish(new BufferPair(back, front));
    }

    /// <summary>
    /// Adopts a pending swap offer, if any. Returns true when the active
    /// buffer pair was replaced: geometry follows the offered pair, both
    /// grids start invalidated (full repaint), a horizontal shrink arms the
    /// erase-in-display policy, and the retired buffers return to the
    /// <see cref="SwapChain"/> pool. Called automatically by
    /// <see cref="BeginFrame"/> — the frame boundary is the adoption point.
    /// </summary>
    public bool AdoptPendingSwap()
    {
        var offer = _swapChain.TryTake();
        if (offer is null)
        {
            return false;
        }

        bool geometryChanged = offer.Back.Cols != CurrentCols || offer.Back.Rows != CurrentRows;
        var retiredBack = _back;
        var retiredFront = _engine.Front;

        _back = offer.Back;
        _engine.SwapFront(offer.Front);
        CurrentCols = _back.Cols;
        CurrentRows = _back.Rows;
        Hyperlinks.Resize(CurrentCols, CurrentRows);
        UnderlineColors.Resize(CurrentCols, CurrentRows);

        _back.InvalidateAll();
        _paint.Resize(CurrentCols, CurrentRows);
        _paint.InvalidateAll();
        _engine.Front.InvalidateAll();
        _engine.ClearHints();
        _effectSettlePending = false;
        // A different grid means the terminal may no longer hold our bitmaps.
        Images.InvalidateEmitted();

        if (geometryChanged)
        {
            _eraseBeforeNextFrame = true;
        }

        _swapChain.Return(retiredBack);
        _swapChain.Return(retiredFront);
        return true;
    }

    private void ApplyResize(int cols, int rows)
    {
        if (cols == CurrentCols && rows == CurrentRows)
        {
            return;
        }

        CurrentCols = cols;
        CurrentRows = rows;
        _back.Resize(cols, rows);
        _paint.Resize(cols, rows);
        Hyperlinks.Resize(cols, rows);
        UnderlineColors.Resize(cols, rows);
        _engine.Front.Resize(cols, rows);
        _back.InvalidateAll();
        _paint.InvalidateAll();
        _engine.Front.InvalidateAll();
        _engine.ClearHints();
        _effectSettlePending = false;
        // A resize reflows the terminal's own cell grid, so the bitmaps we
        // placed are no longer guaranteed to sit where we left them. Any
        // geometry change can preserve or reflow old terminal cells (growth
        // included), while the reset FRONT is blank; without an explicit erase
        // the diff would treat those old cells as already clean and leave
        // ghosts behind (stale text, chrome bands, panel rectangles).
        Images.InvalidateEmitted();
        _eraseBeforeNextFrame = true;
    }

    /// <summary>Starts a frame: swap adoption at the frame boundary, palette
    /// snapshot pin (theme swaps cannot tear a frame mid-paint), sync-on,
    /// optional erase-in-display first.</summary>
    public void BeginFrame() => BeginFrameCore();

    /// <summary>
    /// Exception-safe <see cref="BeginFrame"/>. The pin (and the writer frame
    /// it belongs to) is released when the returned scope leaves scope, on
    /// EVERY exit path — a throw between begin and flush used to leave the
    /// render thread pinned for the rest of the session (#458: the stale
    /// snapshot froze the theme until restart, and the half-written frame
    /// corrupted the next diff).
    /// </summary>
    public FrameScope BeginFrameScope()
    {
        BeginFrameCore();
        return new FrameScope(this);
    }

    /// <summary>
    /// Ends a frame that will never ship: unpins the palette and reopens the
    /// diff cleanly, so the next frame is a full repaint instead of a diff
    /// against a half-written buffer. Idempotent — a no-op once
    /// <see cref="FlushFrame"/> has closed the frame.
    /// </summary>
    public void AbortFrame()
    {
        if (_frameInFlight)
        {
            CloseFrame(shipped: false);
        }
    }

    private void BeginFrameCore()
    {
        // R6 frame contract (ratatui draw order): autoresize is the first step
        // of every frame — the render tick is the single point of truth about
        // terminal size, ahead of swap adoption and painting.
        CheckAutoSize();
        AdoptPendingSwap();
        ChatPalette.PinFrame();
        Images.BeginFrame();
        Images.FrameBounds = new Rect(0, 0, CurrentCols, CurrentRows);
        _writer.BeginFrame();
        _frameInFlight = true;
        if (_eraseBeforeNextFrame)
        {
            _writer.EmitEraseInDisplay(2);
            _eraseBeforeNextFrame = false;
        }
    }

    /// <summary>
    /// Frame teardown — reached on EVERY exit path (#458: the unpin used to
    /// live at the tail of <c>FlushFrame*</c>, so a throw in between left the
    /// palette pinned on the render thread until process exit). A frame that
    /// never shipped invalidates both grids: the diff mirrors FRONT cell by
    /// cell as it drains, so a half-written frame would otherwise corrupt the
    /// next one.
    /// </summary>
    private void CloseFrame(bool shipped)
    {
        _frameInFlight = false;
        if (!shipped)
        {
            _back.InvalidateAll();
            _engine.Front.InvalidateAll();
            _engine.ClearHints();
            // #2217: links set during a frame that never shipped must not leak
            // into the next frame's diff against unchanged cells.
            Hyperlinks.ClearAll();
            UnderlineColors.ClearAll();

            // R6 frame contract: a frame that never shipped leaves no cursor
            // behind — the next frame positions it from its own paint.
            _pendingCursor = null;
            _pendingHardwareCursorVisible = null;

            // #387: an unshipped frame's inline-image escape sequences never
            // reached the terminal, so the next frame must re-send every
            // placement — the emit cache must not dedupe against bytes the
            // terminal never received.
            Images.InvalidateEmitted();
        }

        ChatPalette.UnpinFrame();
    }

    /// <summary>Frame-scope handle from <see cref="BeginFrameScope"/>: ships the
    /// frame through <see cref="FlushAsync"/> (or <see cref="Flush"/>), and on
    /// <see cref="Dispose"/> aborts it when no flush ran — the exception path.
    /// Allocation-free struct: frames are the hot path.</summary>
    public readonly struct FrameScope : IDisposable
    {
        private readonly ScreenSession? _session;

        internal FrameScope(ScreenSession session) => _session = session;

        /// <summary>Ships the frame; the scope's later dispose is then a no-op.</summary>
        public void Flush() => _session?.FlushFrame();

        /// <summary>Ships the frame; the scope's later dispose is then a no-op.</summary>
        public ValueTask FlushAsync(CancellationToken cancellationToken = default) =>
            _session is null ? ValueTask.CompletedTask : _session.FlushFrameAsync(cancellationToken);

        public void Dispose() => _session?.AbortFrame();
    }

    /// <summary>Diffs BACK against FRONT and ships the frame in one write.</summary>
    public async ValueTask FlushFrameAsync(CancellationToken cancellationToken = default)
    {
        bool shipped = false;
        try
        {
            ArmEffects();
            NormalizeCanvasBackground();
            CopyPaintToBack();
            ApplyPreDiffEffects();
            // Issue #2222 z-order: cells under a bitmap are Skip so the diff
            // cannot overdraw it. Skip mirrors silently, FRONT still == BACK.
            Images.ArmStaleRepaints(_back);
            Images.ApplySkipForFrame(_back);
            _engine.Flush(_back, _writer, Hyperlinks, UnderlineColors);
            // Inline images (issue #387) ride this same write: the escape
            // payloads are appended to the frame buffer AFTER the cell diff, so
            // they leave through the same single backend call and never enter
            // dirty-rect accounting.
            Images.Emit(_writer);
            // Issue #2219: zero-width protocol reports ride the same frame as
            // the cells; each emitter is a no-op unless its probe said yes and
            // its state changed. Kept after the diff so a trailing style is
            // flushed before the OSC bytes are appended.
            EmitProtocolFrames();
            // R6 frame contract (ratatui order): cursor after the diff, before
            // the backend write — same single write as the cells above.
            var cursor = EmitPendingCursor();
            EmitHardwareCursorVisibility();
            await _writer.EndFrameAsync(cancellationToken).ConfigureAwait(false);
            LastFrame = new CompletedFrame(FrameArea, cursor, true);
            shipped = true;
        }
        finally
        {
            CloseFrame(shipped);
        }
    }

    /// <summary>
    /// Synchronous twin of <see cref="FlushFrameAsync"/> for sync render
    /// contexts and perf probes: same diff + empty-frame + sync-update
    /// semantics, no async machinery on the steady-state path.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The writer's backend is async-only (see <see cref="SupportsSyncFlush"/>).
    /// Thrown BEFORE the diff runs: mutating FRONT for a frame that then fails
    /// to ship would leave the engine diffing against a terminal state that
    /// never existed (issue #468).
    /// </exception>
    public void FlushFrame()
    {
        bool shipped = false;
        try
        {
            // Inside the try on purpose: the guard throws, so `finally` must
            // still run CloseFrame(false) to unpin the palette and invalidate
            // the grids. Checking before ArmEffects/_engine.Flush keeps FRONT
            // from advancing for a frame that can never ship (#468).
            if (!SupportsSyncFlush)
            {
                throw new InvalidOperationException(
                    $"{_writer.Backend.GetType().Name} is an async-only terminal backend; " +
                    "ScreenSession.FlushFrame needs an ISyncTerminalBackend. Use FlushFrameAsync instead.");
            }

            ArmEffects();
            NormalizeCanvasBackground();
            CopyPaintToBack();
            ApplyPreDiffEffects();
            // Issue #2222 z-order: cells under a bitmap are Skip so the diff
            // cannot overdraw it. Skip mirrors silently, FRONT still == BACK.
            Images.ArmStaleRepaints(_back);
            Images.ApplySkipForFrame(_back);
            _engine.Flush(_back, _writer, Hyperlinks, UnderlineColors);
            Images.Emit(_writer);
            EmitProtocolFrames();
            // R6 frame contract (ratatui order): cursor after the diff, before
            // the backend write — same single write as the cells above.
            var cursor = EmitPendingCursor();
            EmitHardwareCursorVisibility();
            _writer.EndFrame();
            LastFrame = new CompletedFrame(FrameArea, cursor, true);
            shipped = true;
        }
        finally
        {
            CloseFrame(shipped);
        }
    }

    /// <summary>Arms the effect pipeline only when it holds active effects —
    /// the empty pipeline keeps the engine on its exact classic path
    /// (zero perf regression on non-effect frames).</summary>
    private void ArmEffects() =>
        _engine.Effects = Effects.Count > 0 ? Effects : null;

    private void ApplyPreDiffEffects()
    {
        if (!PreDiffEffects.IsRunning)
        {
            if (_effectSettlePending)
            {
                // The first frame after the effect finished repaints fully so
                // no cell left behind by the last transformed frame survives.
                _effectSettlePending = false;
                _back.InvalidateAll();
                _engine.ClearHints();
                LastEffectState = new EffectFrameState(false, 0f, Settled: true);
                return;
            }

            LastEffectState = new EffectFrameState(false, 0f);
            return;
        }

        float deltaMs = NextEffectDeltaMs();
        PreDiffEffects.Process(deltaMs, _back, new EngineCells.Rect(0, 0, _back.Cols, _back.Rows));
        _back.InvalidateAll();
        _engine.ClearHints();
        bool settled = !PreDiffEffects.IsRunning;
        _effectSettlePending = settled;
        LastEffectState = new EffectFrameState(true, deltaMs, Settled: settled);
    }

    private float NextEffectDeltaMs()
    {
        long now = _deltaClock?.Invoke() ?? -1;
        if (now < 0)
        {
            return 16f;
        }

        if (_lastEffectClockMs < 0)
        {
            _lastEffectClockMs = now;
            return 16f;
        }

        long elapsed = now - _lastEffectClockMs;
        _lastEffectClockMs = now;
        return elapsed > 0 ? elapsed : 16f;
    }

    /// <summary>
    ///     Stages a window title built by <see cref="TerminalTitleWriter" />
    ///     (#3102). The OSC sequence reaches the terminal once, with the next
    ///     frame; several changes before one flush keep only the latest state.
    /// </summary>
    public void SetTerminalTitle(string? subject, string? glyph, TerminalActivityState state)
        => _pendingTerminalTitle = Encoding.UTF8.GetBytes(TerminalTitleWriter.Build(subject, glyph, state));

    /// <summary>Appends pending #2219 protocol reports to the in-flight frame.
    /// Every emitter is inert unless its capability probe passed and its state
    /// changed, so the classic frame is byte-identical on unsupported terminals.
    /// </summary>
    private void EmitProtocolFrames()
    {
        ProgramStatus.Emit(_writer);
        Progress.Emit(_writer);
        WorkingDirectory.Emit(_writer);
        CursorShape.Emit(_writer);

        if (_pendingTerminalTitle is { } title)
        {
            _writer.RawBytes(title);
            _pendingTerminalTitle = null;
        }
    }

    /// <summary>
    /// R6 frame contract: cursor placement between the diff and the backend
    /// write (ratatui order). Appends the pending MoveTo to the frame buffer
    /// and clears the request. Returns the emitted position, if any.
    /// </summary>
    private (int X, int Y)? EmitPendingCursor()
    {
        var cursor = _pendingCursor;
        _pendingCursor = null;
        if (cursor is { } c)
        {
            _writer.MoveTo(c.X, c.Y);
        }

        return cursor;
    }

    /// <summary>
    /// Emits the pending DECTCEM state after the frame's protocol bytes (so a
    /// DECSCUSR change cannot leave the cursor visible on a terminal that
    /// re-shows it) and before the single backend write. Deduplicated against
    /// the last emitted state.
    /// </summary>
    private void EmitHardwareCursorVisibility()
    {
        if (_pendingHardwareCursorVisible is not { } visible)
        {
            return;
        }

        _pendingHardwareCursorVisible = null;
        if (_hardwareCursorVisible == visible)
        {
            return;
        }

        if (visible)
        {
            _writer.ShowCursor();
        }
        else
        {
            _writer.HideCursor();
        }

        _hardwareCursorVisible = visible;
    }

    /// <summary>
    /// Replaces any cell that still carries the terminal-default background
    /// with the active theme canvas background. This is the last line of
    /// defense behind per-panel fills: a widget that writes a foreground-only
    /// style, a gap column, or an erased cell can never punch a transparent
    /// hole through the frame.
    /// </summary>
    private void NormalizeCanvasBackground()
    {
        var canvas = ChatPalette.Bg;
        for (int y = 0; y < _paint.Rows; y++)
        {
            for (int x = 0; x < _paint.Cols; x++)
            {
                Cell cell = _paint.Get(x, y);
                if (!cell.Style.Bg.IsDefault)
                {
                    continue;
                }

                _paint.At(x, y) = Cell.FromRaw(cell.Rune, cell.Fg, canvas.Value, cell.Flags, cell.Width);
            }
        }
    }

    /// <summary>
    /// Copies the painter-side grid into the engine staging buffer (#436:
    /// exact cell-for-cell copy — both cell structs are the same 16-byte
    /// layout, so every field round-trips and goldens stay byte-identical).
    /// Zero allocations on the steady path (writes land in the reused staging
    /// grid); rows are invalidated so the diff rehashes what the copy touched.
    /// </summary>
    private void CopyPaintToBack()
    {
        var src = _paint;
        var dst = _back;
        int cols = Math.Min(src.Cols, dst.Cols);
        int rows = Math.Min(src.Rows, dst.Rows);
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                var c = src.Get(x, y);
                dst.At(x, y) = EngineCells.Cell.FromRaw(c.Rune, c.Fg, c.Bg, c.Flags, c.Width);
            }
        }

        dst.InvalidateAll();
    }
}

/// <summary>Frame-level state of the pre-diff effect stage.</summary>
public readonly record struct EffectFrameState(bool Active, float DeltaMs, bool Settled = false);
