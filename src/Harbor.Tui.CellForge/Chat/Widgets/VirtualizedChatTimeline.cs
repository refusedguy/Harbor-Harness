using System.Text;
using Harbor.Tui.CellForge;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
// #436: GlowRegion is engine-typed; its accent/rect convert exactly below.
using EngineCells = Harbor.Tui.CellForge.Rendering;
// #436: the wheel payload comes from the engine input vocabulary rather
// than its grid vocabulary. The shared alias below pins the other twin,
// so this file names the engine side through a dedicated alias.
using EngineInput = Harbor.Tui.CellForge.Input;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.State;
using Harbor.Abstractions.Models;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// The virtualized chat feed (widgets §3.3): renders only the blocks that
/// intersect the viewport (lazygit viewport-only), follows the tail while the
/// user is pinned to it and unpins on any upward scroll. Storage, heights and
/// virtual geometry live in <see cref="TimelineLayoutCache"/>.
/// </summary>
public sealed partial class VirtualizedChatTimeline
{
    /// <summary>Upper bound on narrow (per-widget) damage rects reported per frame.</summary>
    public const int MaxFxDamage = 8;

    /// <summary>Readable measure cap: feed content wraps at most this many columns.</summary>
    public const int MaxReadingWidth = 120;

    /// <summary>Left breathing room for chromed feeds (columns reserved before block content).</summary>
    public const int FeedLeftPadding = 2;

    /// <summary>Right breathing room for chromed feeds (keeps the overlay scrollbar off text).</summary>
    public const int FeedRightPadding = 1;

    /// <summary>Thin half-cell overlay scrollbar thumb used by the feed.</summary>
    public const char ScrollbarThumbGlyph = '▐';

    internal bool ChromeLayout => ShowSeparators || ShowScrollbar;

    /// <summary>Content column width for a feed rect: chromed padding plus the reading cap.</summary>
    internal static int ContentWidth(int rectWidth, bool chrome)
    {
        if (rectWidth <= 0)
        {
            return 0;
        }

        int width = chrome ? rectWidth - FeedLeftPadding - FeedRightPadding : rectWidth;
        if (width < 1)
        {
            width = rectWidth;
        }

        return Math.Min(width, MaxReadingWidth);
    }

    internal static int ContentX(int rectX, int rectWidth, bool chrome)
    {
        if (!chrome)
        {
            return rectX;
        }

        return rectWidth - FeedLeftPadding - FeedRightPadding >= 1 ? rectX + FeedLeftPadding : rectX;
    }

    private readonly TimelineLayoutCache _cache = new();

    internal TimelineLayoutCache DebugLayoutCache => _cache;

    /// <summary>
    /// Windowed-render viewport (ENG8 #279, btea viewport pattern): owns the
    /// visible row slice (clamped offset + clipped rows) over the settled
    /// timeline height. Published from <see cref="ScrollY"/> on every layout /
    /// paint pass — <see cref="Paint"/> renders only this window, never the
    /// whole buffer. Same shape as <see cref="CommandPaletteModel.Viewport"/>.
    /// </summary>
    private readonly ScrollableViewport _viewport = new();
    private readonly Dictionary<IChatBlock, long> _entranceStarts = new();
    /// <summary>Entrance-tracked block count, for leak assertions in tests.</summary>
    internal int EntranceTrackedCountForTests => _entranceStarts.Count;
    private readonly Rect[] _fxDamage = new Rect[MaxFxDamage];
    private readonly GlowRegion[] _glowRegions = new GlowRegion[MaxFxDamage];

    /// <summary>
    /// Reusable draw-pass snapshot buffer (ENG12 #284): holds the visible
    /// window's block refs so an event-thread Append/Evict mid-draw cannot
    /// shift indices under the paint loop. Grown geometrically on demand —
    /// steady-state frames allocate nothing (moat-pinned).
    /// </summary>
    private IChatBlock[] _paintSnapshot = [];
    private int _fxDamageCount;
    private int _glowCount;
    private bool _broadDamage;

    /// <summary>
    /// Index of the block whose cached height went stale this frame, or -1 when
    /// nothing was marked. Dirty-rect invalidation (#465): the next paint turns
    /// this into ONE narrow rect — the block's top row down to the bottom of the
    /// timeline, since everything below a height change reflows — instead of
    /// forcing the host's viewport-wide full scan on every streaming frame.
    /// </summary>
    private int _pendingDirtyFrom = -1;

    /// <summary>Virtual top row of the last resolved dirty block. Folded into the
    /// next resolve with <c>min</c> so a block that moved up never leaves a band
    /// of stale rows behind; <see cref="long.MaxValue"/> until the first mark.</summary>
    private long _lastDirtyTop = long.MaxValue;

    /// <summary>Screen rect produced by <see cref="ResolveDirtyRect"/> for the
    /// frame. Reported at index 0 of the <see cref="ConsumeFrameDamage"/> output
    /// so hosts keep exactly one damage call site.</summary>
    private Rect _dirtyRect;

    private bool _dirtyRectValid;
    private long _lastScrollY = -1;
    private int _lastWidth = -1;
    private int _lastViewportH = -1;
    private bool _dirtyGeometry = true;
    private bool _entranceFx;
    private bool _smoothScroll;
    private bool _scrollAnimating;
    private double _visualScrollY;
    private double _scrollFrom;
    private long _scrollStartMs;
    private long _scrollTarget;
    private bool _pulseActive;
    private bool _hasRunningTool;
    private bool _lastScrollbarVisible;
    private int _lastScrollbarStart = -1;
    private int _lastScrollbarLength;
    private int _lastScrollbarX = -1;
    private int _lastScrollbarY = -1;
    private int _lastScrollbarTrackH;

    /// <summary>Byte budget for resident history; oldest blocks evict first.</summary>
    public long BudgetBytes { get; set; } = TimelineRing.DefaultBudgetBytes;

    /// <summary>Scrollback cap as a first-order setting (#1190, textual
    /// max_lines sliding window): max resident blocks retained; oldest evict
    /// first once crossed, the newest block is always admitted. <see cref="int.MaxValue"/>
    /// (default) is unbounded — byte-budget eviction alone applies, so existing
    /// hosts and goldens stay byte-identical. Set before/without concurrent
    /// paints, like the other render flags.</summary>
    public int MaxLines { get; set; } = int.MaxValue;

    /// <summary>Running sum of resident block budgets — O(1) append bookkeeping
    /// instead of a per-append O(n) rescan; kept exact on append/replace/evict.</summary>
    private long _budgetUsed;

    /// <summary>
    /// Enables HDS v1 entrance motion for blocks appended while the feed is
    /// already visible: slide-up (<see cref="PanelFx.SlideMs" />) plus fade
    /// (<see cref="PanelFx.FadeMs" />). Blocks present at the first frame
    /// render settled, so initial screens stay pixel-stable. Off by default;
    /// hosts opt in via <see cref="EnableEntranceFx" />.
    /// </summary>
    public void EnableEntranceFx() => _entranceFx = true;

    /// <summary>
    /// Turns entrance motion back off — newly appended blocks render settled.
    /// Symmetric opt-out for hosts/tests that need phase-stable frames.
    /// </summary>
    public void DisableEntranceFx()
    {
        _entranceFx = false;
        _entranceStarts.Clear();
    }

    /// <summary>
    /// Enables smooth scrolling (HDS v1): user-initiated scroll deltas ease
    /// toward their target over the micro fade (ease-out, 150 ms) instead of
    /// jumping. Follow-tail motion and <see cref="ScrollToEnd" /> stay exact
    /// snaps — only viewport-relative movement animates. Off by default;
    /// hosts opt in via this method.
    /// </summary>
    public void EnableSmoothScroll() => _smoothScroll = true;

    /// <summary>
    /// Post-render glow feed (renderer-moat T3): when enabled, pending
    /// approval gates publish <see cref="GlowRegion"/>s every frame —
    /// INCLUDING pulse troughs (intensity 0) — so the host's effect pipeline
    /// can repaint the gate at zero strength and the glow never sticks to the
    /// terminal. Off by default; hosts that arm a <see cref="PostFxPipeline"/>
    /// opt in (byte-identical frames when off — golden contract).
    /// </summary>
    public bool EnablePostFx { get; set; }

    /// <summary>
    /// True when the last paint resolved a narrow dirty-rect
    /// (<see cref="MarkDirty"/>) that the host is about to receive at index 0
    /// of <see cref="ConsumeFrameDamage"/>. False on quiet frames, on frames
    /// that returned viewport-wide damage, and when the dirty block sits below
    /// the viewport. Read-only mirror of the ledger for hosts and tests that
    /// want to tell the two cases apart without inspecting rect geometry.
    ///
    /// <para>Read it BEFORE <see cref="ConsumeFrameDamage"/>: consuming hands
    /// the ledger to the host and clears it, so a later read reports false for
    /// every frame — including the ones that did produce a rect. Hosts that
    /// learn what to do from the count alone do not need it.</para>
    /// </summary>
    public bool HasDirtyRect => _dirtyRectValid;

    public int Count => _cache.Count;

    public long TotalHeight => _cache.TotalHeight;

    /// <summary>Virtual size contract (#1190, textual virtual_size): the widget
    /// reports its full virtual extent — <c>(last measured width, settled total
    /// height)</c> — and the engine/compositor clips the visible region out of
    /// it. <see cref="Paint"/> still clips defensively to its <c>rect</c>
    /// (same rows the engine would hand it), so exposing this is behaviour-neutral;
    /// moving clipping fully into the engine is the M-sized follow-up, not this slice.
    /// Width reads 0 before the first <see cref="PrepareFrame"/>.</summary>
    public (int Width, long Height) VirtualSize => (Math.Max(0, _lastWidth), TotalHeight);

    /// <summary>Top row of the viewport in virtual space.</summary>
    public long ScrollY { get; private set; }

    /// <summary>True while stuck to the bottom (default).</summary>
    public bool FollowTail { get; private set; } = true;

    /// <summary>
    /// The visible row window (ENG8 #279): synced from <see cref="ScrollY"/>
    /// on every <see cref="PrepareFrame"/> / <see cref="Paint"/> pass.
    /// <c>Offset</c> is the top row in timeline space; <c>VisibleSlice</c> is
    /// the clipped <c>[Offset .. min(Total, Offset + ViewportH))</c> rows the
    /// next paint renders. Same shape as
    /// <see cref="CommandPaletteModel.Viewport"/>.
    /// </summary>
    public ScrollableViewport Viewport => _viewport;

    /// <summary>
    /// Panel chrome — inter-message separators in the feed: when true, message
    /// blocks with a trailing gap row (user / assistant bubbles) paint a thin
    /// dim separator line in it instead of a blank row. False by default, so
    /// existing timeline goldens stay byte-identical; the interactive host
    /// (CellForge REPL) enables it. Threading: set before/without concurrent
    /// paints, like the other render flags.
    /// </summary>
    public bool ShowSeparators { get; set; }

    /// <summary>
    /// Inline-image sink handed to block painters (KILLER_FEATURES §2.7
    /// Feature 12, issue #387). Null by default — every pre-existing timeline
    /// test and golden keeps painting the text card. The interactive host
    /// points it at the session's <c>ScreenSession.Images</c> so a block with
    /// real image bytes draws them through the terminal's graphics protocol.
    /// </summary>
    public IInlineImageSink? InlineImages { get; set; }

    /// <summary>Frame tick handed to block painters.</summary>
    public long CurrentTick { get; set; }

    /// <summary>
    /// Monotonic wall-clock timestamp for this frame (milliseconds), or -1 for
    /// deterministic tick-driven hosts/tests. Animation blends use it via
    /// <see cref="PanelFx.ResolveNowMs" /> so HDS durations run in real time.
    /// </summary>
    public long NowMs { get; set; } = -1;

    /// <summary>
    /// Overlay scrollbar on the feed's right edge (painted only while content
    /// overflows). Off by default so existing goldens stay byte-identical.
    /// </summary>
    public bool ShowScrollbar { get; set; }

    /// <summary>Resolved animation timestamp: host milliseconds, else the 60 fps tick scale.</summary>
    private long NowMsForFx => PanelFx.ResolveNowMs(NowMs, CurrentTick);

    /// <summary>
    /// Heartbeat debt: entrance fades/slides, an active smooth scroll, or a
    /// visible pending approval pulse still owe frames. Allocation-free.
    /// </summary>
    public bool HasActiveAnimation
    {
        get
        {
            if (MotionPreference.ReducedMotion)
            {
                return false;
            }

            if (_scrollAnimating || _pulseActive || _hasRunningTool)
            {
                return true;
            }

            if (_entranceStarts.Count == 0)
            {
                return false;
            }

            long now = NowMsForFx;
            foreach (long start in _entranceStarts.Values)
            {
                if (now - start < PanelFx.SlideMs)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private bool _hasPaintedFrame;

    public IChatBlock BlockAt(int index) => _cache.BlockAt(index);

    public void Append(IChatBlock block, bool? scrollEnd = null)
    {
        Ensure.NotNull(block);

        // Per-write scroll_end override (#1190, textual write(scroll_end=…)):
        // null honours the global FollowTail; true yanks an unpinned view to
        // the tail (explicit write still yanks); false leaves a pinned view
        // behind so a background append never steals the user's reading position.
        if (scrollEnd.HasValue)
        {
            FollowTail = scrollEnd.Value;
        }

        _cache.Append(block);
        MarkEntrance(block);
        _budgetUsed += Math.Max(0, block.BudgetBytes);
        _dirtyGeometry = true;
        _broadDamage = true;

        EvictOverBudget();
        EvictOverMaxLines();
        MarkLastDirty();
    }

    /// <summary>Viewport-wide damage with no block to name: the frame's
    /// <b>layout</b> moved (a split changed its row count), so every visible
    /// row can differ from the previous frame — the transcript's tail, the
    /// composer and the status row all re-home in the same frame.
    ///
    /// The narrow dirty-rect path can only cover one block's suffix, so a
    /// caller that reshapes the layout must route through here. Without it the
    /// host rescans only the status row and the transcript's own rect, the
    /// moved rows are never written, and the terminal keeps the previous
    /// frame's glyphs over its raw background — bands of unpainted cells in
    /// the middle of a correct screen.</summary>
    public void MarkViewportWide() => _broadDamage = true;

    /// <summary>Dirty-rect invalidation for one resident block (#465): its
    /// cached height is stale, so the next frame damages the single rect from
    /// the block's top row down to the bottom of the timeline — everything
    /// below a height change reflows, and nothing above it can move.
    ///
    /// A no-op for a block that is no longer resident (evicted from the ring
    /// means nothing of it is painted any more). Callers must still mark
    /// viewport-wide damage for anything they cannot name a block for, and the
    /// frame still degrades to a full scan on its own whenever the viewport
    /// genuinely moved — scroll shift, width change, append, rewrap.</summary>
    public void MarkDirty(IChatBlock block)
    {
        Ensure.NotNull(block);

        int index = IndexOf(block);
        if (index < 0)
        {
            return;
        }

        _cache.MarkHeightsDirty(index);
        _pendingDirtyFrom = _pendingDirtyFrom < 0 ? index : Math.Min(_pendingDirtyFrom, index);
    }

    /// <summary>Index of a resident block, or -1 when it is not in the ring.
    /// Scans from the tail: the streaming block is the last entry, so the hot
    /// path costs one reference compare (a forward scan would be O(blocks) on
    /// every stream frame — the exact class of waste #465 removes).</summary>
    private int IndexOf(IChatBlock block)
    {
        for (int i = _cache.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_cache.BlockAt(i), block))
            {
                return i;
            }
        }

        return -1;
    }

    public void Clear()
    {
        _cache.Clear();
        _entranceStarts.Clear();
        _budgetUsed = 0;
        _viewport.SetTotal(0); // offset re-clamps to 0; height re-syncs on the next frame
        _dirtyGeometry = true;
        _broadDamage = true;
        _pendingDirtyFrom = -1;
        _lastDirtyTop = long.MaxValue;
        _dirtyRectValid = false;
        ScrollY = 0;
        FollowTail = true;
        _visualScrollY = 0;
        _scrollAnimating = false;
        _pulseActive = false;
        _lastScrollY = -1;
        _lastViewportH = -1;
    }

    public void ScrollUp(int lines) => ScrollBy(-lines);

    public void ScrollDown(int lines) => ScrollBy(lines);

    public void ScrollBy(int lines)
    {
        long maxScroll = TotalHeightAfter(_lastViewportH);
        long target = Math.Clamp(ScrollY + lines, 0, maxScroll);

        // Unpin on an actual upward move. A measured no-op tick while the
        // content fits (or already at row 0) must not drop follow-tail, but a
        // pre-layout scroll request (no viewport measured yet) keeps the legacy
        // unpin contract so cold callers can position the viewport explicitly.
        if (lines < 0 && (target < ScrollY || _lastViewportH < 0))
        {
            FollowTail = false;
        }

        long fromVisual = _scrollAnimating ? (long)Math.Round(_visualScrollY) : ScrollY;
        SetScrollY(target);
        BeginScrollAnimation(fromVisual);

        if (lines > 0 && target >= maxScroll)
        {
            FollowTail = true;
        }
    }

    public void PageUp(int viewportHeight) => ScrollBy(-Math.Max(1, viewportHeight - 1));

    public void PageDown(int viewportHeight) => ScrollBy(Math.Max(1, viewportHeight - 1));

    public void ScrollToTop()
    {
        FollowTail = false;
        SnapScroll(0);
    }

    /// <summary>Snaps to the bottom and re-engages follow mode.</summary>
    public void ScrollToEnd(int viewportHeight)
    {
        FollowTail = true;
        SnapScroll(TotalHeightAfter(viewportHeight));
    }

    /// <summary>Largest legal scroll offset for the settled total, routed
    /// through the owned <see cref="Viewport"/> so every scroll path shares
    /// the single <c>max(0, total - viewportH)</c> bounds formula.</summary>
    private long TotalHeightAfter(int viewportH)
    {
        _viewport.Configure(TotalHeight, viewportH);
        return _viewport.MaxOffset;
    }

    private void SetScrollY(long y)
    {
        _viewport.Configure(TotalHeight, Math.Max(0, _lastViewportH));
        ScrollY = _viewport.SetOffset(y);
        if (!_scrollAnimating)
        {
            _visualScrollY = ScrollY;
        }
    }

    /// <summary>Instant reposition — cancels any in-flight scroll animation.</summary>
    private void SnapScroll(long y)
    {
        _scrollAnimating = false;
        _visualScrollY = Math.Max(0, y);
        ScrollY = Math.Max(0, y);
    }

    /// <summary>
    /// Starts (or retargets) the eased scroll toward the current
    /// <see cref="ScrollY" /> from <paramref name="fromVisual" /> — the
    /// on-screen offset captured before the target moved — so consecutive
    /// wheel events glide instead of restarting or jumping.
    /// </summary>
    private void BeginScrollAnimation(long fromVisual)
    {
        if (!_smoothScroll || MotionPreference.ReducedMotion || FollowTail || ScrollY == fromVisual)
        {
            return;
        }

        _scrollFrom = fromVisual;
        _visualScrollY = fromVisual;
        _scrollTarget = ScrollY;
        _scrollStartMs = NowMsForFx;
        _scrollAnimating = true;
    }

    /// <summary>Scroll offset the next paint should use (animated value while easing).</summary>
    public long EffectiveScrollY => _scrollAnimating ? (long)Math.Round(_visualScrollY) : ScrollY;

    /// <summary>Runs layout for this frame; resolves follow-tail and anchors.
    /// Any scroll shift, rewrap or full rebuild flags viewport-wide damage —
    /// partial-scan hints must never miss content that moved.</summary>
    public LayoutOutcome PrepareFrame(int width, int viewportH)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(viewportH);

        _lastViewportH = viewportH;
        int layoutWidth = ContentWidth(width, ChromeLayout);

        if (_lastWidth != layoutWidth && _cache.Count > 0)
        {
            _broadDamage = true;
            _cache.PinAnchor(ScrollY);
        }

        if (FollowTail)
        {
            ScrollY = TotalHeightAfter(viewportH);
        }
        else
        {
            long maxScroll = TotalHeightAfter(viewportH);
            if (ScrollY > maxScroll)
            {
                ScrollY = maxScroll;
                _visualScrollY = maxScroll;
                _scrollAnimating = false;
            }
        }

        var outcome = _cache.PrepareLayout(layoutWidth, viewportH, ScrollY);
        _lastWidth = layoutWidth;
        _dirtyGeometry = false;

        if (outcome == LayoutOutcome.FullRebuild && _cache.Count > 0)
        {
            _broadDamage = true;
            ScrollY = Math.Max(0, _cache.RestoreAnchor());
        }

        if (FollowTail)
        {
            ScrollY = TotalHeightAfter(viewportH);
            if (_scrollAnimating)
            {
                _scrollAnimating = false;
                _visualScrollY = ScrollY;
            }
        }

        // Settle blocks exposed by the post-layout tail/scroll shift in the
        // same frame. Measuring one estimated block shorter can pull further
        // blocks into view; leaving them estimated makes the next frame reflow
        // rows outside the previous dirty rect (or cancel the tail growth so
        // the scroll appears unchanged).
        for (int pass = 0; pass < 16; pass++)
        {
            if (_cache.PrepareLayout(layoutWidth, viewportH, ScrollY) == LayoutOutcome.Unchanged)
            {
                break;
            }

            if (FollowTail)
            {
                ScrollY = TotalHeightAfter(viewportH);
                if (_scrollAnimating)
                {
                    _scrollAnimating = false;
                    _visualScrollY = ScrollY;
                }
            }
        }

        if (_scrollAnimating)
        {
            long nowMs = NowMsForFx;
            double t = Math.Clamp((nowMs - _scrollStartMs) / (double)PanelFx.FadeMs, 0.0, 1.0);
            _visualScrollY = _scrollFrom + ((_scrollTarget - _scrollFrom) * PanelFx.EaseOut(t));
            if (t >= 1.0)
            {
                _scrollAnimating = false;
                _visualScrollY = _scrollTarget;
            }
        }

        // Any visible scroll movement re-homes every row — viewport-wide.
        if (EffectiveScrollY != _lastScrollY)
        {
            _broadDamage = true;
            _lastScrollY = EffectiveScrollY;
        }

        // ENG8 #279: publish the settled window (offset + clipped rows) so
        // hosts/tests can read the exact slice the next paint renders.
        // Publish-only: ScrollY stays the logical authority (anchor restores
        // may legitimately sit past the settled max for a frame).
        _viewport.Configure(TotalHeight, viewportH);
        _viewport.SetOffset(ScrollY);

        return outcome;
    }

    /// <summary>
    /// Paints only the visible range of blocks into <paramref name="rect"/>.
    /// Cells outside the rect are never touched. With entrance FX enabled,
    /// freshly appended blocks slide up (<see cref="PanelFx.SlideMaxRows" />)
    /// and fade in over the HDS motion durations.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        // Any executed paint pass counts as a "visible" frame — appends made
        // afterwards become eligible for entrance motion.
        _hasPaintedFrame = true;
        _pulseActive = false;
        _hasRunningTool = false;

        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        // An append/clear between the host's PrepareFrame and Paint must not
        // leave the whole timeline unpainted (stale panel rectangles/ghosts):
        // lay out from the paint rect before blanking and drawing.
        if (_dirtyGeometry)
        {
            _ = PrepareFrame(rect.Width, rect.Height);
        }

        // Erase the previous frame's timeline content first: scroll glides
        // and appends shift blocks row-by-row, and without a rect-level blank
        // every vacated row keeps its stale cells as ghost trails (same class
        // of bug as the composer's SetText("") no-op erase).
        buffer.Fill(rect, Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));

        // ENG8 #279 (btea viewport pattern): the paint window comes from the
        // viewport — offset clamped to the settled total, rows clipped to the
        // rect. Long timelines render only this slice, never the whole
        // buffer. In-range frames are a no-op clamp (top == EffectiveScrollY),
        // so settled output is byte-identical; a stale offset (evict /
        // anchor-restore past the settled max) paints the last window instead
        // of an empty/shifted one.
        _viewport.Configure(TotalHeight, rect.Height);
        long top = _viewport.SetOffset(EffectiveScrollY);
        ResolveDirtyRect(rect, top);
        var (first, last) = _cache.VisibleRange(top, rect.Height);
        // ENG12 #284 (TGui snapshot pattern): event-thread Append/Evict
        // shifts cache indices mid-draw — snapshot the visible window's refs
        // so BlockAt can never throw past the end. The buffer is reused
        // across frames (grown geometrically): steady-state paints allocate
        // nothing. Geometry below is still read per index with a guard; a
        // torn frame self-corrects next pass.
        int lo = Math.Max(first, 0);
        int hi = Math.Min(last, _cache.Count - 1);
        int window = Math.Max(0, hi - lo + 1);
        if (_paintSnapshot.Length < window)
        {
            _paintSnapshot = new IChatBlock[window];
        }
        var snapshot = _paintSnapshot;
        for (int k = 0; k < window; k++)
        {
            snapshot[k] = _cache.BlockAt(lo + k);
        }
        for (int i = first; i <= last && i <= hi; i++)
        {
            if (i < lo)
            {
                continue;
            }
            if (i >= _cache.Count)
            {
                break;
            }
            long blockTop = _cache.BlockTop(i);
            long relTop = blockTop - top;
            int screenY = rect.Y + (int)Math.Max(0, relTop);
            int skipRows = relTop < 0 ? -(int)relTop : 0;
            int h = _cache.EffectiveHeight(i);
            int visibleRows = h - skipRows;
            int clipped = Math.Min(visibleRows, rect.Bottom - screenY);
            if (clipped <= 0)
            {
                continue;
            }

            double alpha = 1.0;
            var block = snapshot[i - lo];
            bool entrance = _entranceStarts.TryGetValue(block, out long startTick);
            bool reduced = MotionPreference.ReducedMotion;
            bool animating = entrance && !reduced;
            long nowMs = NowMsForFx;
            if (animating)
            {
                alpha = PanelFx.ProgressMs(startTick, nowMs, PanelFx.FadeMs);
                if (alpha >= 1.0)
                {
                    _ = _entranceStarts.Remove(block);
                    animating = false;
                }
            }

            int paintY = screenY;
            int paintH = clipped;
            if (animating && alpha < 1.0)
            {
                double slideP = PanelFx.ProgressMs(startTick, nowMs, PanelFx.SlideMs);
                int offset = (int)Math.Round((1.0 - slideP) * PanelFx.SlideMaxRows); // slides up into place
                if (offset > 0)
                {
                    paintY += Math.Min(offset, rect.Bottom - paintY - 1);
                    if (paintY > rect.Y + rect.Height)
                    {
                        continue; // fully below the clip this frame
                    }

                    paintH = clipped - (paintY - screenY);
                }
            }

            int contentX = ContentX(rect.X, rect.Width, ChromeLayout);
            int contentWidth = Math.Max(1, ContentWidth(rect.Width, ChromeLayout));
            var paintedRect = new Rect(contentX, paintY, contentWidth, Math.Max(1, paintH));
            var ctx = new BlockPaintContext(
                buffer,
                paintedRect,
                CurrentTick,
                skipRows,
                showSeparators: false,
                inlineImages: InlineImages,
                nowMs: nowMs,
                separatorX: rect.X,
                separatorWidth: rect.Width);
            block.Paint(ctx);
            if (ShowSeparators && (block.Kind is "user" or "assistant"))
            {
                long gapRel = blockTop + h - 1 - top;
                if (gapRel >= 0 && gapRel < rect.Height)
                {
                    PanelChrome.PaintMessageSeparator(
                        buffer, contentX, rect.Y + (int)gapRel, contentWidth);
                }
            }

            bool fading = animating && alpha < 1.0;
            bool fx = fading || (entrance && !animating && !reduced);
            if (!fx && !reduced && block is ToolCallBlock { State.Status: Harbor.Ui.Framework.ToolCallState.Running })
            {
                _hasRunningTool = true;
                fx = true;
            }
            if (!fx && !reduced && block is ApprovalGateView { IsPending: true } gate && gate.PulseBirthMs >= 0)
            {
                double pulse = PanelFx.WarnPulseMs(gate.PulseBirthMs, nowMs);
                _pulseActive = true;
                fx = pulse > 0 || EnablePostFx; // post-fx: troughs must repaint too (glow convergence)
                if (EnablePostFx && _glowCount < MaxFxDamage)
                {
                    // Accent = the exact header tone painted this frame —
                    // captured from the shared WarnTone source, never guessed.
                    // #436: GlowRegion is engine-typed; both convert exactly
                    // (rect field-for-field, color through the packed uint).
                    _glowRegions[_glowCount++] = new GlowRegion(
                        new EngineCells.Rect(paintedRect.X, paintedRect.Y, paintedRect.Width, paintedRect.Height),
                        EngineCells.PackedColor.FromRaw(PanelFx.WarnToneMs(gate.PulseBirthMs, nowMs).Fg.Value),
                        pulse);
                }
            }

            if (fx && _fxDamageCount < MaxFxDamage)
            {
                // Slide corridor (partial-scan contract): during entrance a
                // block paints up to SlideMaxRows BELOW its final slot, so
                // rows vacated since the previous frame sit under the painted
                // rect — extend the damage down or ghosts survive the scan.
                _fxDamage[_fxDamageCount++] = fading
                    ? new Rect(paintedRect.X, paintedRect.Y, paintedRect.Width, paintedRect.Height + PanelFx.SlideMaxRows)
                    : paintedRect;
            }
            else if (fx)
            {
                _broadDamage = true; // ledger overflow — don't drop damage silently
            }

            if (fading)
            {
                PanelFx.BlendRegion(buffer, paintedRect, alpha);
            }
        }

        PaintScrollbar(buffer, rect);
    }

    /// <summary>
    /// Paints the overlay thumb and records the scrollbar column in the
    /// damage ledger whenever its geometry changes. The thumb spans the whole
    /// timeline track, so a stream/scroll that moves it outside a narrow
    /// dirty-block suffix would otherwise leave stale block glyphs behind.
    /// </summary>
    private void PaintScrollbar(ScreenBuffer buffer, Rect rect)
    {
        bool visible = (ShowScrollbar || ShowSeparators)
            && Scrollbar.IsVisible(TotalHeight, rect.Height);
        int thumbStart = 0;
        int thumbLength = 0;
        if (visible)
        {
            (thumbStart, thumbLength, _) = Scrollbar.ThumbGeometry(
                TotalHeight, EffectiveScrollY, rect.Height, rect.Height);
            if (thumbLength <= 0)
            {
                visible = false;
            }
        }

        int x = rect.Right - 1;
        bool moved = visible != _lastScrollbarVisible
            || thumbStart != _lastScrollbarStart
            || thumbLength != _lastScrollbarLength
            || x != _lastScrollbarX
            || rect.Y != _lastScrollbarY
            || rect.Height != _lastScrollbarTrackH;
        if (moved)
        {
            if (_lastScrollbarVisible)
            {
                AddFxDamage(new Rect(_lastScrollbarX, _lastScrollbarY, 1, _lastScrollbarTrackH));
            }

            if (visible)
            {
                AddFxDamage(new Rect(x, rect.Y, 1, rect.Height));
            }

            _lastScrollbarVisible = visible;
            _lastScrollbarStart = visible ? thumbStart : -1;
            _lastScrollbarLength = visible ? thumbLength : 0;
            _lastScrollbarX = x;
            _lastScrollbarY = rect.Y;
            _lastScrollbarTrackH = rect.Height;
        }

        if (!visible)
        {
            return;
        }

        var style = new CellStyle(ChatPalette.Muted);
        var glyph = new Rune(ScrollbarThumbGlyph);
        for (int i = 0; i < thumbLength; i++)
        {
            buffer.SetRune(x, rect.Y + thumbStart + i, glyph, in style);
        }
    }

    private void AddFxDamage(Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        if (_fxDamageCount < MaxFxDamage)
        {
            _fxDamage[_fxDamageCount++] = rect;
        }
        else
        {
            _broadDamage = true;
        }
    }

    /// <summary>
    /// Turns the frame's narrow dirty mark into the one rect that can differ:
    /// the dirty block's top row through the bottom of the timeline rect (every
    /// row below a height change reflows, none above it can move). The
    /// previous frame's top row is folded in with <c>min</c> so a block that
    /// shifted never leaves a band of stale rows behind.
    ///
    /// An empty result means the dirty block sits entirely below the viewport —
    /// the frame changed nothing visible, and the host may take the hinted path
    /// with no timeline damage at all. Frames that genuinely moved keep the
    /// viewport-wide flag and return before this rect is ever consulted.</summary>
    private void ResolveDirtyRect(Rect rect, long top)
    {
        _dirtyRectValid = false;

        int index = _pendingDirtyFrom;
        _pendingDirtyFrom = -1;
        if (index < 0 || _cache.Count == 0 || rect.Height <= 0)
        {
            return;
        }

        // Eviction/append can move the index between mark and paint; clamp
        // instead of trusting it, and re-scan for the block when it fell out.
        int count = _cache.Count;
        if (index >= count)
        {
            index = count - 1;
        }

        long blockTop = _cache.BlockTop(index);
        long from = Math.Min(blockTop, _lastDirtyTop);
        _lastDirtyTop = blockTop;

        int y = rect.Y + (int)Math.Clamp(from - top, 0, rect.Height);
        int height = rect.Bottom - y;
        if (height <= 0)
        {
            return; // dirty block is below the viewport — nothing visible moved
        }

        _dirtyRect = new Rect(rect.X, y, rect.Width, height);
        _dirtyRectValid = true;
    }

    /// <summary>
    /// Hands the frame's damage to the host and resets the ledger. Returns
    /// true when damage is viewport-wide (appends, scroll, rewrap, unknown-card
    /// mutation) — the host must then run a plain full scan. When false, the
    /// <paramref name="fxOut"/> span receives the narrow rects that may have
    /// changed: index 0 is the dirty-rect from <see cref="MarkDirty"/> when
    /// <see cref="HasDirtyRect"/> holds, then the per-widget animation rects
    /// (empty = the feed was quiet this frame); everything outside those rects
    /// is known-identical. A span too small to carry the whole ledger degrades
    /// to the full scan rather than dropping damage silently.
    /// </summary>
    public bool ConsumeFrameDamage(Span<Rect> fxOut, out int fxCount)
    {
        bool broad = _broadDamage;
        int dirty = _dirtyRectValid ? 1 : 0;
        int fx = _fxDamageCount;

        // The dirty rect rides at index 0 and is never truncated; if the caller's
        // span cannot carry it AND every animation rect, fall back to a full scan.
        if (!broad && dirty + fx > fxOut.Length)
        {
            broad = true;
        }

        if (broad)
        {
            fxCount = 0;
        }
        else
        {
            fxCount = dirty + fx;
            int at = 0;
            if (dirty == 1)
            {
                fxOut[0] = _dirtyRect;
                at = 1;
            }

            for (int i = 0; i < fx; i++)
            {
                fxOut[at + i] = _fxDamage[i];
            }
        }

        _broadDamage = false;
        _fxDamageCount = 0;
        _dirtyRectValid = false;
        return broad;
    }

    /// <summary>
    /// Hands the frame's glow sources to the host and resets the ledger
    /// (renderer-moat T3): regions for pending approval gates this frame —
    /// empty when the feed is quiet, the post-fx feed is disabled, or the
    /// ledger overflowed (overflow only drops narrow rects, never damage).
    /// </summary>
    public int ConsumeGlowRegions(Span<GlowRegion> regions)
    {
        int count = Math.Min(_glowCount, regions.Length);
        for (int i = 0; i < count; i++)
        {
            regions[i] = _glowRegions[i];
        }

        _glowCount = 0;
        return count;
    }

    public (int First, int Last) VisibleRange(int viewportH) => _cache.VisibleRange(ScrollY, viewportH);
}
