using System.Text;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     State-driven session tab strip (#389, slice 2/3) — the render half of the
///     tab model that #388 put in <see cref="TabStripState" />.
/// </summary>
/// <remarks>
/// <para>
///     Unlike the host-agnostic <c>Widgets.Tabs</c> block, this panel owns
///     <b>no selection state</b>: the focused tab is
///     <see cref="TabStripState.ActiveTabId" />, read fresh every frame, and
///     every interaction is a <see cref="HarborAppMsg" /> handed to the injected
///     <see cref="Dispatch" /> sink (the reducer decides, the store commits). The
///     panel raises no events and never mutates the state it was handed — a
///     mouse click and a keypress converge on the same transition.
/// </para>
/// <para>
///     <b>Geometry.</b> <see cref="TabStripLayout" /> owns the pure plan: a
///     minimum-fit window that always contains the focused tab, with leftover
///     columns handed back as title width. Titles are sanitised (control
///     characters dropped) and truncated to the cells the plan granted them, so
///     a pathological title can never produce a negative span or run under the
///     composer. Trailing tabs are summarised as <c>+N</c>; leading ones as
///     <c>&lt;</c>.
/// </para>
/// <para>
///     <b>Rows.</b> Two rows are requested (titles + an underline under the
///     focused tab). The layout solver may hand over fewer — and does hand over
///     none while the strip is hidden — so <see cref="Paint" /> clamps to its rect
///     and degrades to a single reverse-styled titles row rather than writing
///     outside it.
/// </para>
/// <para>
///     <b>Unread.</b> A tab with an unread signal (#1173) draws a static
///     marker after its title: amber for activity, error-red for a failed run
///     (opencode's <c>"activity" | "error"</c> split). When the signal clears,
///     the marker does not blink out — it settles through
///     <see cref="GlowEffect.TabMarkerFade" /> over a few painted frames. The
///     sweep animation itself is intentionally not ported (no Renderable clock
///     on a cell-diff surface); the static marker plus the settle drain is the
///     whole motion vocabulary here.
/// </para>
/// </remarks>
public sealed class SessionTabStripPanel : Panel
{
    /// <summary>Layout-tree id of the tab-strip leaf.</summary>
    public const string DefaultId = "chat.tabs";

    /// <summary>Rows the strip asks the layout for: titles + focused-tab underline.</summary>
    public const int PreferredRows = 2;

    /// <summary>
    ///     Longest run of cells the underline may cover when it is written from
    ///     a stack buffer. A tab is at most a few dozen cells wide, so this is
    ///     a formality: past it the string form is used instead, so the
    ///     painted run is identical either way.
    /// </summary>
    private const int MaxStackRun = 512;

    /// <summary>
    ///     Status dot — width 1 in <c>UnicodeWidth</c>, so cells never drift.
    ///     A string, not a char: the strip paints every frame, and a
    ///     <c>char.ToString()</c> per glyph is an allocation the runtime only
    ///     happens to cache.
    /// </summary>
    private const string StatusGlyph = "●";

    /// <summary>Pinned marker.</summary>
    private const string PinGlyph = "▪";

    /// <summary>Dirty marker (uncommitted work in the session).</summary>
    private const string DirtyGlyph = "•";

    /// <summary>"tabs hidden on the left" hint.</summary>
    private const string MoreLeftGlyph = "<";

    /// <summary>Per-tab close glyph (hit-tested inside the tab's own span).</summary>
    private const string CloseGlyph = "×";

    /// <summary>Trailing new-session button.</summary>
    private const string NewSessionGlyph = "+";

    /// <summary>Focused-tab underline.</summary>
    private const char UnderlineGlyph = '▁';

    private static readonly CellStyle ActiveStyle = new(attrs: StyleAttr.Reverse);
    private static readonly CellStyle InactiveTitleStyle = ChatPalette.Dim;
    // Tab title priority (ordinary inactive → active) lives in StylePriority.
    private static readonly StyleCatalog TitleCatalog = new(InactiveTitleStyle, Active: ActiveStyle);
    private static readonly CellStyle PinnedStyle = new(ChatPalette.Accent);
    private static readonly CellStyle DirtyStyle = new(ChatPalette.Warning);
    private static readonly CellStyle ErrorMarkerStyle = new(ChatPalette.Error);
    private static readonly CellStyle OverflowStyle = ChatPalette.Dim;
    private static readonly CellStyle CloseStyle = new(ChatPalette.Muted);
    private static readonly CellStyle HoverTitleStyle = new(ChatPalette.Text);
    private static readonly CellStyle HoverCloseStyle = new(ChatPalette.Error, attrs: StyleAttr.Bold);
    private static readonly CellStyle HoverNewSessionStyle = new(ChatPalette.Accent, attrs: StyleAttr.Bold);

    /// <summary>
    ///     Painted frames a just-cleared unread marker lingers for (#1173).
    ///     The fade is frame-counted, not clocked: each <see cref="Paint" />
    ///     drains one tick through <see cref="GlowEffect.TabMarkerFade" />.
    /// </summary>
    internal const int MarkerFadeTicks = 4;

    /// <summary>Ticks left per settling tab, by session-id string. Cosmetic only — never state.</summary>
    private readonly Dictionary<string, int> _settle = new(StringComparer.Ordinal);

    /// <summary>Session ids that carried an unread signal on the last painted frame.</summary>
    private HashSet<string> _lastUnread = new(StringComparer.Ordinal);

    /// <summary>
    ///     The unread ids of the frame being painted. A scratch set, reused
    ///     across frames: the strip paints every frame, and a fresh
    ///     <see cref="HashSet{T}" /> per frame was an allocation per frame for
    ///     a set that never outlives the paint. It swaps with
    ///     <see cref="_lastUnread" /> at the end of every frame, so neither
    ///     frame ever allocates a set.
    /// </summary>
    private HashSet<string> _unreadScratch = new(StringComparer.Ordinal);

    /// <summary>
    ///     The ids whose settle tick is drained this frame. The drain mutates
    ///     the settle map while it walks it, so the ids have to be copied out
    ///     first — into a scratch list that is reused across frames, because a
    ///     new list per frame was an allocation per frame for a copy that
    ///     never outlives the paint.
    /// </summary>
    private readonly List<string> _settleDrain = [];

    /// <summary>Pure geometry owner holding the memoised plan (#1140).</summary>
    private readonly TabStripLayout _layout = new();

    /// <summary>Latest tab-strip snapshot, projected by the renderer (never mutated here).</summary>
    public TabStripState Strip { get; set; } = TabStripState.Empty;

    /// <summary>
    ///     Where mutations go — normally <c>store.Dispatch</c>. Null (tests, hosts
    ///     that never open tabs) makes the panel read-only, which is the safe
    ///     default: a display widget must never be the only way to reach state.
    /// </summary>
    public Action<HarborAppMsg>? Dispatch { get; set; }

    /// <summary>Plan produced by the last <see cref="Paint" /> call (test seam).</summary>
    public TabStripPlan LastPlan { get; private set; } = TabStripPlan.Hidden;

    private int _hoverTab = -1;
    private bool _hoverClose;
    private bool _hoverNewSession;

    /// <summary>Index of the tab under the pointer, or -1 when none (static hover state).</summary>
    public int HoveredTabIndex => _hoverTab;

    /// <summary>Whether the pointer is over the hovered tab's close glyph.</summary>
    public bool IsCloseHovered => _hoverClose;

    /// <summary>Whether the pointer is over the trailing new-session button.</summary>
    public bool IsNewSessionHovered => _hoverNewSession;

    public SessionTabStripPanel(string id = DefaultId, int priority = 20)
        // Min 0x0: the strip is chrome, so it must be the first thing the solver
        // sacrifices. With PreferredRows unclaimed the rect collapses to nothing
        // and Paint is a no-op, which is what keeps every pre-#389 golden
        // byte-identical.
        : base(id, new Size(0, 0), priority)
    {
    }

    /// <summary>
    ///     Paints the plan into <paramref name="buffer" />: titles on the first
    ///     row, the focused tab's underline on the second when the rect has one.
    ///     Bounds-safe by construction — every write is clamped to
    ///     <see cref="Panel.Rect" />, so a squeezed rect degrades instead of
    ///     bleeding into the composer.
    /// </summary>
    public override void Paint(ScreenBuffer buffer)
    {
        var rect = Rect;
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        var plan = _layout.Plan(Strip, rect.Width);
        LastPlan = plan;
        if (!plan.IsVisible)
            return;

        // The back buffer persists across frames, so a strip that shrinks must
        // erase the row it no longer uses before anything is drawn.
        buffer.Fill(rect, Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));

        TrackSettle();

        for (int i = 0; i < plan.Cells.Length; i++)
        {
            var cell = plan.Cells[i];
            double settle = cell.HasDirtyMarker ? 1.0 : SettleLevel(cell.Index);
            PaintCell(buffer, rect, cell, settle);
        }

        if (plan.MoreLeft)
            buffer.SetText(rect.X, rect.Y, MoreLeftGlyph, OverflowStyle);

        if (plan.OverflowX >= 0)
        {
            // The "+N" summary, written into a stack buffer: the string form
            // was two allocations (the number and the concatenation) on every
            // painted frame that hides tabs.
            Span<char> label = stackalloc char[TabStripLayout.OverflowLabelMaxChars];
            int labelLen = TabStripLayout.FormatOverflowLabel(plan.HiddenRight, label);
            buffer.SetText(
                rect.X + plan.OverflowX,
                rect.Y,
                label[..labelLen],
                OverflowStyle);
        }

        if (plan.NewSessionX >= 0)
        {
            bool hovered = _hoverNewSession && !MotionPreference.ReducedMotion;
            buffer.SetText(
                rect.X + plan.NewSessionX,
                rect.Y,
                NewSessionGlyph,
                hovered ? HoverNewSessionStyle : OverflowStyle);
        }

        if (rect.Height >= PreferredRows)
            PaintUnderline(buffer, rect, plan);
    }

    // ── hover seam: static state, no timers or transitions ──────────────────

    /// <summary>
    ///     Points the hover state at strip-relative <paramref name="x" />.
    ///     Returns true when an interactive target (tab, close glyph or
    ///     new-session button) is under the pointer. The paint is a static
    ///     style swap suppressed under <c>HARBOR_REDUCED_MOTION=1</c>.
    /// </summary>
    public bool HoverAt(int x)
    {
        ClearHover();
        TabStripPlan plan = LastPlan;
        if (!plan.IsVisible)
            return false;

        if (plan.NewSessionX >= 0 && x == plan.NewSessionX)
        {
            _hoverNewSession = true;
            return true;
        }

        int index = HitTest(x);
        if (index < 0)
            return false;

        _hoverTab = index;
        var cells = plan.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (cell.Index == index)
            {
                _hoverClose = cell.HasCloseGlyph && x == cell.CloseX;
                break;
            }
        }

        return true;
    }

    /// <summary>Clears the hover target (pointer left the strip).</summary>
    public void ClearHover()
    {
        _hoverTab = -1;
        _hoverClose = false;
        _hoverNewSession = false;
    }

    // ── interactions: dispatch only, never mutate ───────────────────────────

    /// <summary>
    ///     Tab index at absolute column <paramref name="x" />, or -1. Reads the
    ///     last plan, so it agrees with what is on screen.
    /// </summary>
    public int HitTest(int x)
    {
        var cells = LastPlan.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (x >= cell.X && x < cell.X + cell.Width)
                return cell.Index;
        }

        return -1;
    }

    /// <summary>Dispatch <c>ActivateTab</c> for the tab under <paramref name="x" />. False when nothing was hit.</summary>
    public bool ActivateAt(int x) => Send(ActiveTabOf(x));

    /// <summary>Dispatch <c>CloseTab</c> for the tab under <paramref name="x" />. False when nothing was hit.</summary>
    public bool CloseAt(int x) => Send(CloseTabOf(x));

    /// <summary>Dispatch <c>CycleNextTab</c>.</summary>
    public bool Next() => Send(new HarborAppMsg.CycleNextTab());

    /// <summary>Dispatch <c>CyclePreviousTab</c>.</summary>
    public bool Previous() => Send(new HarborAppMsg.CyclePreviousTab());

    /// <summary>Dispatch <c>ReopenTab</c> — restore the most recently closed tab (#1173).</summary>
    public bool Reopen() => Send(new HarborAppMsg.ReopenTab());

    /// <summary>Dispatch <c>CycleNextUnreadTab</c>.</summary>
    public bool NextUnread() => Send(new HarborAppMsg.CycleNextUnreadTab());

    /// <summary>Dispatch <c>CyclePreviousUnreadTab</c>.</summary>
    public bool PreviousUnread() => Send(new HarborAppMsg.CyclePreviousUnreadTab());

    /// <summary>
    ///     Dispatch <c>ActivateTabSlot</c> for one-based <paramref name="slot" />
    ///     (#1173 — <c>Ctrl+1</c>..<c>Ctrl+9</c>). False without dispatching
    ///     when the slot is outside the strip on screen.
    /// </summary>
    public bool ActivateSlot(int slot) =>
        slot >= 1 && slot <= 9 && slot <= Strip.Tabs.Length && Send(new HarborAppMsg.ActivateTabSlot(slot));

    /// <summary>
    ///     Hands <paramref name="msg" /> to the sink, if one is wired. Named
    ///     <c>Send</c> rather than <c>Dispatch</c> so it cannot be confused with
    ///     the <see cref="Dispatch" /> property it reads.
    /// </summary>
    private bool Send(HarborAppMsg? msg)
    {
        if (msg is null || Dispatch is not { } sink)
            return false;
        sink(msg);
        return true;
    }

    private HarborAppMsg? ActiveTabOf(int x) =>
        HitTest(x) is var index && index >= 0 && index < Strip.Tabs.Length
            ? new HarborAppMsg.ActivateTab(Strip.Tabs[index].SessionId)
            : null;

    private HarborAppMsg? CloseTabOf(int x) =>
        HitTest(x) is var index && index >= 0 && index < Strip.Tabs.Length
            ? new HarborAppMsg.CloseTab(Strip.Tabs[index].SessionId)
            : null;

    // ── painting helpers ────────────────────────────────────────────────────

    /// <summary>
    ///     Settle level for the tab at <paramref name="tabIndex" />: full (1)
    ///     while unread, a draining <see cref="GlowEffect.TabMarkerFade" />
    ///     level for a few frames after the signal clears, 0 otherwise. Reads
    ///     the cosmetic <see cref="_settle" /> map only — never state.
    /// </summary>
    private double SettleLevel(int tabIndex)
    {
        var tabs = Strip.Tabs;
        if ((uint)tabIndex >= (uint)tabs.Length)
            return 0.0;
        return _settle.TryGetValue(tabs[tabIndex].SessionId.Value, out int left)
            ? GlowEffect.TabMarkerFade(left, MarkerFadeTicks)
            : 0.0;
    }

    /// <summary>
    ///     Advances the marker settle (#1173): tabs that lost their unread
    ///     signal since the last painted frame start draining, re-marked tabs
    ///     cancel their drain, finished entries leave the map. One tick per
    ///     painted frame — the frame-counted stand-in for opencode's clocked
    ///     fade. Purely cosmetic: nothing here touches the store.
    /// </summary>
    private void TrackSettle()
    {
        var tabs = Strip.Tabs;
        // The unread set of THIS frame, in the scratch set that is reused
        // across frames: the strip paints every frame, and a fresh HashSet
        // per frame was an allocation per frame for a set that never
        // outlives the paint.
        HashSet<string> unread = _unreadScratch;
        unread.Clear();
        for (int i = 0; i < tabs.Length; i++)
        {
            if (tabs[i].HasUnread)
                unread.Add(tabs[i].SessionId.Value);
        }

        // A re-marked tab shows the full marker again — its drain is over.
        foreach (var id in unread)
            _settle.Remove(id);

        if (_settle.Count > 0)
        {
            // The drain mutates the settle map while it walks it, so the ids
            // are copied out first — into the scratch list, reused across
            // frames rather than allocated per frame. The map is walked
            // directly (not through Keys): AddRange over the key collection
            // would box the collection's enumerator, which is an allocation
            // per frame on the very path this removes allocations from.
            _settleDrain.Clear();
            foreach (var pair in _settle)
            {
                _settleDrain.Add(pair.Key);
            }
            for (int i = 0; i < _settleDrain.Count; i++)
            {
                int left = _settle[_settleDrain[i]] - 1;
                if (left <= 0)
                    _settle.Remove(_settleDrain[i]);
                else
                    _settle[_settleDrain[i]] = left;
            }
        }

        foreach (var id in _lastUnread)
        {
            if (!unread.Contains(id) && !_settle.ContainsKey(id))
                _settle[id] = MarkerFadeTicks;
        }

        // This frame's unread set becomes the next frame's "last unread" set,
        // and the old one becomes the scratch — a swap, so neither frame ever
        // allocates a set.
        (_lastUnread, _unreadScratch) = (_unreadScratch, _lastUnread);
    }

    private void PaintCell(ScreenBuffer buffer, in Rect rect, in TabCell cell, double settleLevel)
    {
        int y = rect.Y;

        if (cell.HasPinMarker)
            buffer.SetText(rect.X + cell.X, y, PinGlyph, PinnedStyle);

        buffer.SetText(
            rect.X + cell.X + (cell.HasPinMarker ? TabStripLayout.PinWidth : 0),
            y,
            StatusGlyph,
            StatusStyle(cell.Status));

        bool hoverEnabled = !MotionPreference.ReducedMotion;
        bool hoverTab = hoverEnabled && _hoverTab == cell.Index;
        bool hoverClose = hoverTab && _hoverClose;

        CellStyle titleStyle = cell.IsActive
            ? StylePriority.Resolve(TitleCatalog, VisualState.Active, disabled: false)
            : hoverTab && !hoverClose
                ? HoverTitleStyle
                : StylePriority.Resolve(TitleCatalog, VisualState.None, disabled: false);
        buffer.SetText(
            rect.X + cell.TitleX,
            y,
            cell.Title.AsSpan(),
            titleStyle);

        // The marker: full colour while unread (error-red wins over amber),
        // a dimming linger for a few frames after the signal clears. A
        // settling tab reserved no marker cell, so it draws over its own
        // right-pad cell — one cell, always inside the tab's span.
        bool showMarker = cell.HasDirtyMarker || settleLevel > 0;
        if (showMarker)
        {
            var style = cell.HasDirtyMarker
                ? (cell.HasErrorMarker ? ErrorMarkerStyle : DirtyStyle)
                : (settleLevel >= 0.5 ? DirtyStyle : InactiveTitleStyle);
            buffer.SetText(
                rect.X + cell.TitleX + cell.TitleCells,
                y,
                DirtyGlyph,
                style);
        }

        int markerCell = rect.X + cell.TitleX + cell.TitleCells;
        if (cell.HasCloseGlyph
            && (!showMarker || rect.X + cell.CloseX != markerCell))
        {
            buffer.SetText(
                rect.X + cell.CloseX,
                y,
                CloseGlyph,
                hoverClose ? HoverCloseStyle : CloseStyle);
        }
    }

    private void PaintUnderline(ScreenBuffer buffer, in Rect rect, in TabStripPlan plan)
    {
        int y = rect.Y + 1;
        var cells = plan.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            if (!cells[i].IsActive)
                continue;

            var cell = cells[i];
            // Leading cell plus the rest of the tab: one continuous run reads as
            // an underline, a bare glyph would look like a stray cursor.
            // The run is written from a stack buffer: a fresh string per frame
            // for a run of cells the strip paints every frame. The buffer is
            // sized by the tab's own width, which the solver bounds by the
            // viewport; the string form stays as the fallback for an absurd
            // width, so the painted run is identical either way.
            int run = cell.Width;
            if (run <= 0)
            {
                return;
            }

            if (run <= MaxStackRun)
            {
                Span<char> underline = stackalloc char[run];
                underline.Fill(UnderlineGlyph);
                buffer.SetText(rect.X + cell.X, y, underline, PinnedStyle);
            }
            else
            {
                buffer.SetText(rect.X + cell.X, y, new string(UnderlineGlyph, run), PinnedStyle);
            }

            return;
        }
    }

    /// <summary>
    ///     Status dot colour: running → accent, error → error slot, anything
    ///     else → the muted tone. Unknown statuses degrade to muted rather than
    ///     picking an arbitrary palette entry, so a new
    ///     <see cref="SessionTab.ShortStatus" /> value can never repaint the
    ///     strip in a colour that means something else elsewhere.
    /// </summary>
    private static CellStyle StatusStyle(string? status)
    {
        if (string.Equals(status, "run", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "running", StringComparison.Ordinal))
            return new CellStyle(ChatPalette.Accent);

        if (string.Equals(status, "err", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "error", StringComparison.Ordinal))
            return new CellStyle(ChatPalette.Error);

        return new CellStyle(ChatPalette.Muted);
    }
}
