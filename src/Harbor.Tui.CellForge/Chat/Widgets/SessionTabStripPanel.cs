using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge;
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
    private readonly SessionTabStripComponent _component = new();
    private CellLayout<TabStripAction>? _hitLayout;
    private TabStripPlan _lastPaintPlan = TabStripPlan.Hidden;
    private int _planSerial;
    private int _settleVersion;
    private double[]? _settleLevels;
    private int _settleLevelsVersion = -1;
    private int _settleLevelsPlanSerial = -1;

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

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
        {
            _hitLayout = null;
            return;
        }

        TrackSettle();

        if (_lastPaintPlan != plan)
        {
            _lastPaintPlan = plan;
            _planSerial++;
        }

        if (_settleLevels is null
            || _settleLevels.Length != plan.Cells.Length
            || _settleLevelsVersion != _settleVersion
            || _settleLevelsPlanSerial != _planSerial)
        {
            var levels = new double[plan.Cells.Length];
            for (int i = 0; i < plan.Cells.Length; i++)
            {
                levels[i] = SettleLevel(plan.Cells[i].Index);
            }

            _settleLevels = levels;
            _settleLevelsVersion = _settleVersion;
            _settleLevelsPlanSerial = _planSerial;
        }

        var props = new SessionTabStripProps(
            plan,
            _planSerial,
            rect.Height,
            _hoverTab,
            _hoverClose,
            _hoverNewSession,
            MotionPreference.ReducedMotion,
            _settleLevels);
        CellLayout<TabStripAction> layout = _component.Layout(in props, rect.Width);
        layout.Paint(buffer, rect);
        _hitLayout = layout;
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
        if (!plan.IsVisible || _hitLayout is null || !_hitLayout.TryHit(x, 0, out TabStripAction action))
            return false;

        if (action.Kind == TabStripActionKind.NewSession)
        {
            _hoverNewSession = true;
            return true;
        }

        if (action.Kind != TabStripActionKind.Tab)
            return false;

        _hoverTab = action.Index;
        var cells = plan.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (cell.Index == action.Index)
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
        if (!LastPlan.IsVisible || _hitLayout is null || !_hitLayout.TryHit(x, 0, out TabStripAction action))
            return -1;
        return action.Kind == TabStripActionKind.Tab ? action.Index : -1;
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
        bool changed = false;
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
            changed |= _settle.Remove(id);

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
                changed = true;
            }
        }

        foreach (var id in _lastUnread)
        {
            if (!unread.Contains(id) && !_settle.ContainsKey(id))
            {
                _settle[id] = MarkerFadeTicks;
                changed = true;
            }
        }

        if (changed)
            _settleVersion++;

        // This frame's unread set becomes the next frame's "last unread" set,
        // and the old one becomes the scratch — a swap, so neither frame ever
        // allocates a set.
        (_lastUnread, _unreadScratch) = (_unreadScratch, _lastUnread);
    }

}
