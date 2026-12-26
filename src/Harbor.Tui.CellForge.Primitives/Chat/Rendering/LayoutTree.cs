using Harbor.Ui.Framework.Rendering;

// #436: this file declares the host-owned panel vocabulary in the engine's
// namespace (Harbor.Tui.CellForge.Rendering), so the engine's verbatim ports
// (Cell, Rect, ScreenBuffer, CellStyle, PackedColor, StyleAttr) capture every
// bare name — namespace members beat using-aliases, global or not. The panel
// contract paints the Rendering grid consumed by every widget in this
// assembly, so the colliding names below are pinned to the Rendering
// vocabulary through UIR. Size/SplitDir/SpringFx stay engine-typed: the
// layout solver binds the engine's single home for them (#436, LayoutTree
// commit) and they never cross into Rendering-typed APIs.
using UIR = Harbor.Ui.Framework.Rendering;

namespace Harbor.Tui.CellForge.Rendering;

/// <summary>
/// Leaf panel of the layout tree (celldiff §5): owns a resolved
/// <see cref="Rect"/>, minimum sizes, collapse priority and focus flag.
/// Lower <see cref="Priority"/> collapses first; status bars use int.MaxValue.
/// </summary>
public abstract class Panel
{
    protected Panel(string id, Size min, int priority)
    {
        Id = id;
        Min = min;
        Priority = priority;
    }

    public string Id { get; }
    public Size Min { get; private set; }
    public int Priority { get; }

    /// <summary>Updates the minimum width for resizable chrome panels.</summary>
    public void SetMinWidth(int width)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        Min = new Size(width, Min.Height);
    }

    /// <summary>
    /// Spectre <c>Layout.IsVisible</c> analogue (SC2 #1210): hidden panels are
    /// excluded from the split — the visible sibling takes the full extent and
    /// this panel reads a default <see cref="Rect"/>. Toggling must go through
    /// <see cref="LayoutTree.SetVisible(string, bool)"/> so the geometry cache
    /// is invalidated; setting this directly mid-frame takes effect on the next
    /// <see cref="LayoutTree.Solve(int, int)"/> after any tree mutation bumps
    /// the version (direct sets do not bump it themselves).
    /// </summary>
    public bool IsVisible { get; set; } = true;

    /// <summary>
    /// Compact-layout height gate: when positive, the solver hides this leaf
    /// for viewports shorter than this many rows (0 = always visible).
    /// </summary>
    public virtual int CollapseBelowHeight => 0;

    /// <summary>
    /// Spectre <c>Layout.Size</c> analogue (SC2 #1210): fixed cells along the
    /// parent split axis. When set, Size wins over the owning split's ratio;
    /// the sibling takes the remainder. Still clamped to the
    /// <see cref="Min"/> floor (MinimumSize) and to what fits. Null (default)
    /// means ratio-driven. Set via <see cref="LayoutTree.SetFixedSize(string, int?)"/>.
    /// </summary>
    public int? FixedSize { get; set; }

    /// <summary>Split axis <see cref="FixedSize"/> applies to (null when unset).</summary>
    internal SplitDir? FixedAxis { get; set; }

    /// <summary>
    /// Cell Measure/Render contract (#1209, epic #1195): content width range
    /// at <paramref name="width"/> (Spectre <c>Measurement</c> analogue).
    /// Default is fixed at <see cref="Min"/>: existing panels behave exactly
    /// as the collapse-priority solver treats them today. Chrome-owning
    /// panels override <see cref="Padding"/> and report content here
    /// (outer minus padding). Pure: no buffer writes, no state mutations.
    /// </summary>
    public virtual Measurement Measure(int width)
    {
        int fit = Math.Min(Math.Max(0, Min.Width), Math.Max(0, width));
        return Measurement.Exact(fit);
    }

    /// <summary>
    /// Spectre <c>IExpandable</c> analogue: when true the panel absorbs the
    /// parent's remainder (seated via <see cref="WidgetMeasure.ToTrack"/>).
    /// Default false — fixed panels keep their measured fit.
    /// </summary>
    public virtual bool Expand => false;

    /// <summary>
    /// Spectre <c>IPaddable</c> analogue: chrome insets around the content.
    /// Default <see cref="Padding.Zero"/> — border/shadow panels report
    /// their frame here so <see cref="Measure"/> stays content-only.
    /// </summary>
    public virtual Padding Padding => Padding.Zero;

    /// <summary>Set by the layout solver each frame; read by painters/routing.</summary>
    public UIR.Rect Rect { get; internal set; }

    public bool Focused { get; internal set; }

    /// <summary>
    /// Content area inside this panel's chrome (ratatui <c>Block::inner</c>
    /// canon: <c>block.render(area)</c>, then the child renders into
    /// <c>block.inner(area)</c>). The default is the whole <see cref="Rect"/>
    /// (no decor); decorated containers override it to subtract their
    /// borders/title/chrome rows. Children paint from this rect and never
    /// recompute a parent's decor by hand.
    /// </summary>
    public virtual UIR.Rect ContentRect => Rect;

    /// <summary>
    /// Shared subtraction primitive behind <see cref="ContentRect"/>: shrinks
    /// <paramref name="outer"/> by the given chrome cells per side. Pure and
    /// allocation-free; over-insetting yields an empty rect, never a negative
    /// one. (Widget-layer twin: <c>PanelChrome.Inset</c> — the dual Rect
    /// vocabulary of #436 keeps one helper per layer.)
    /// </summary>
    protected static UIR.Rect InsetContent(UIR.Rect outer, int left, int top, int right, int bottom) =>
        new(outer.X + left,
            outer.Y + top,
            Math.Max(0, outer.Width - left - right),
            Math.Max(0, outer.Height - top - bottom));

    public abstract void Paint(UIR.ScreenBuffer buffer);

    /// <summary>Minimum extent along a split direction.</summary>
    internal int MinAlong(SplitDir dir) => dir == SplitDir.Horizontal ? Min.Width : Min.Height;
}

internal sealed class SplitNode
{
    public SplitNode(Panel leaf)
    {
        Leaf = leaf;
    }

    public Panel? Leaf { get; set; }

    public SplitDir Dir { get; set; } = SplitDir.Horizontal;

    /// <summary>Share of the usable extent given to child A.</summary>
    public float Ratio { get; set; } = 0.5f;

    public byte GapSize { get; set; } = 1;

    public SplitNode? A { get; set; }
    public SplitNode? B { get; set; }

    /// <summary>
    /// N-ary Row/Column children (#1211): when non-null this node is a stack
    /// container solved by seating <see cref="FlexLayout.Arrange"/> inside
    /// <c>SolveNode</c> (the solver exists; ownership was missing). Null means
    /// binary/leaf. Parallel to <see cref="Tracks"/> (one track per child).
    /// </summary>
    public List<SplitNode>? Children { get; set; }

    /// <summary>One <see cref="FlexTrack"/> per entry in <see cref="Children"/>.</summary>
    public List<FlexTrack>? Tracks { get; set; }

    /// <summary>True while this node is an n-ary Row/Column container.</summary>
    public bool IsStack => Children is not null;

    /// <summary>
    /// Minimum extent along a split axis. Along the node's own axis children
    /// stack (sum + gap); along the cross axis they share the extent (max) —
    /// this is what lets a horizontal mascot split nest inside the vertical
    /// composer⇄status split without inflating the tree's row minimum.
    /// Stacks sum/max over all children with a gap between each pair.
    /// </summary>
    public int MinAlong(SplitDir dir)
    {
        if (Leaf is not null)
            return Leaf.MinAlong(dir);
        if (Children is not null)
        {
            if (Children.Count == 0)
                return 0;
            if (dir == Dir)
            {
                int sum = 0;
                foreach (var c in Children)
                    sum += c.MinAlong(dir);
                return sum + GapSize * (Children.Count - 1);
            }

            int max = 0;
            foreach (var c in Children)
                max = Math.Max(max, c.MinAlong(dir));
            return max;
        }

        return dir == Dir
            ? A!.MinAlong(dir) + B!.MinAlong(dir) + GapSize
            : Math.Max(A!.MinAlong(dir), B!.MinAlong(dir));
    }

    public IEnumerable<Panel> Panels()
    {
        if (Leaf is not null)
        {
            yield return Leaf;
            yield break;
        }

        if (Children is not null)
        {
            foreach (var c in Children)
                foreach (var p in c.Panels())
                    yield return p;
            yield break;
        }

        foreach (var p in A!.Panels())
        {
            yield return p;
        }

        foreach (var p in B!.Panels())
        {
            yield return p;
        }
    }
}

/// <summary>
/// Binary analogue of Spectre <c>Internal/Ratio.cs</c> Resolve (SC2 #1210):
/// turns a ratio share into integer cells honoring fixed sizes (Size wins over
/// ratio) and minimum floors (MinimumSize). The rounding remainder smears onto
/// B (DivMod-style) so <c>a + b == usable</c> exactly — no unit dust. The
/// caller guarantees <c>usable &gt;= minA + minB</c> (the collapse path owns
/// the over-constrained case); negative inputs are floored at 0 and a
/// non-finite ratio falls back to an even split.
/// </summary>
internal static class SplitRatio
{
    internal static void Resolve(
        int usable,
        float ratio,
        int? fixedA,
        int? fixedB,
        int minA,
        int minB,
        out int a,
        out int b)
    {
        float r = float.IsFinite(ratio) ? ratio : 0.5f;
        int floorA = Math.Max(0, minA);
        int floorB = Math.Max(0, minB);
        int ceilA = Math.Max(floorA, usable - floorB);

        int sizeA;
        if (fixedA.HasValue && fixedB.HasValue)
        {
            // Both fixed and over-constrained: A wins, B takes the rest.
            sizeA = Math.Clamp(fixedA.Value, floorA, ceilA);
        }
        else if (fixedA.HasValue)
        {
            sizeA = Math.Clamp(fixedA.Value, floorA, ceilA);
        }
        else if (fixedB.HasValue)
        {
            int ceilB = Math.Max(floorB, usable - floorA);
            sizeA = usable - Math.Clamp(fixedB.Value, floorB, ceilB);
        }
        else
        {
            sizeA = Math.Clamp((int)MathF.Round(usable * r), floorA, ceilA);
        }

        a = sizeA;
        b = usable - sizeA;
    }
}

/// <summary>
/// Split tree with water-filling solver honoring per-panel minimums
/// and priority-based collapse (celldiff §5.1). Binary splits divide two
/// children by ratio (SC2 #1210 <see cref="SplitRatio"/>); n-ary Row/Column stacks (#1211) seat
/// <see cref="FlexLayout.Arrange"/> for 3+ children. Solved results are cached by
/// (width, height, capsVer) in an LRU capped at <see cref="MaxCachedLayouts"/>
/// entries (ENG3 #274, Ratatui lesson) — repeated frames at the same geometry
/// replay in O(panels); any tree mutation bumps capsVer.
/// Named access (<c>tree[id]</c>, <see cref="LayoutTree.GetPanel(string)"/>),
/// in-place leaf replace (<see cref="LayoutTree.Update(string, Panel)"/>),
/// fixed sizes (<see cref="LayoutTree.SetFixedSize(string, int?)"/>) and
/// visibility (<see cref="LayoutTree.SetVisible(string, bool)"/>) follow the
/// Spectre <c>Layout</c> composition seam (SC2 #1210).</summary>
public sealed class LayoutTree
{
    /// <summary>Maximum cached (layout, area) results (ENG3 #274).</summary>
    public const int MaxCachedLayouts = 500;

    // Named-panel identity (lookup, registration, removal) lives in PanelIndex;
    // this class owns geometry and tree shape. The public members below keep
    // their signatures and delegate here, so the tree is a thin facade over it.
    private readonly PanelIndex _panels = new();
    private readonly Dictionary<string, SpringFx> _ratioSprings = [];
    private readonly Dictionary<string, SpringFx> _minWidthSprings = [];
    private bool _movedOnLastSolve;
    private SplitNode? _root;
    private uint _capsVer = 1;

    private readonly Dictionary<(int W, int H, uint Ver), LinkedListNode<LayoutCacheEntry>> _layoutCache = [];
    private readonly LinkedList<LayoutCacheEntry> _layoutLru = [];

    /// <summary>Full solver runs since construction (cache misses).</summary>
    public int FullSolveCount { get; private set; }

    /// <summary>Cache replays since construction (cache hits).</summary>
    public int CacheHitCount { get; private set; }

    /// <summary>Currently cached (layout, area) results.</summary>
    public int CacheCount => _layoutCache.Count;

    public IReadOnlyCollection<Panel> Panels => _panels.Panels;

    /// <summary>
    /// Z-ordered overlay plane painted after the panels (PRIM2a, btea Compositor
    /// pattern). Empty by default — steady-state frames and goldens stay
    /// byte-identical until PRIM2c seats DialogOverlay/ToastOverlay on the stack.
    /// </summary>
    public OverlayStack Overlays { get; } = new();

    /// <summary>
    /// Paints every registered panel in registration order through the
    /// dictionary's struct enumerator — the steady-state frame path must not
    /// box an enumerator (the <see cref="Panels" /> interface foreach does).
    /// Overlays paint last (no-op when the stack is empty).
    /// </summary>
    public void PaintAll(UIR.ScreenBuffer buffer)
    {
        PaintPanels(buffer);
        Overlays.PaintOver(buffer);
    }

    /// <summary>
    /// Paints registered visible panels only (no overlay plane). Hosts that
    /// interleave a stage/background layer before transient overlays call
    /// this and then <see cref="Overlays"/>.<c>PaintOver</c> themselves.
    /// </summary>
    public void PaintPanels(UIR.ScreenBuffer buffer)
    {
        foreach (var panel in _panels.Values)
        {
            if (!panel.IsVisible)
            {
                continue;
            }

            panel.Paint(buffer);
        }
    }

    /// <summary>
    /// Spectre <c>layout[name]</c> indexer analogue (SC2 #1210): named access
    /// to any registered panel. Dict-backed (O(1)) rather than Spectre's DFS —
    /// the tree shape never carries panels the registry does not know.
    /// </summary>
    /// <exception cref="KeyNotFoundException"><paramref name="id"/> is unknown.</exception>
    public Panel this[string id] => GetPanel(id);

    /// <summary>
    /// Spectre <c>GetLayout(name)</c> analogue (SC2 #1210). See <see cref="this[string]"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException"><paramref name="id"/> is unknown.</exception>
    public Panel GetPanel(string id) => _panels.Get(id);

    /// <summary>Tries named access without throwing (SC2 #1210).</summary>
    public bool TryGetPanel(string id, out Panel? panel) => _panels.TryGet(id, out panel);

    /// <summary>
    /// Spectre <c>Layout.Update(renderable)</c> analogue (SC2 #1210): swaps the
    /// leaf panel object in place, keeping the tree shape, split ratios, gaps
    /// and sibling links. The replacement must carry the same id. Frame
    /// continuity (<see cref="Panel.Rect"/>, focus) carries over; sizing state
    /// (<see cref="Panel.FixedSize"/>, <see cref="Panel.IsVisible"/>) comes
    /// from the replacement. Unlocks recompose-by-name instead of one-shot
    /// <c>Build()</c>.
    /// </summary>
    /// <exception cref="KeyNotFoundException"><paramref name="panelId"/> is unknown.</exception>
    /// <exception cref="ArgumentException">Replacement id differs.</exception>
    public void Update(string panelId, Panel replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (!string.Equals(replacement.Id, panelId, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Replacement id '{replacement.Id}' differs from '{panelId}'.", nameof(replacement));
        }

        var node = FindAndWrap(_root, panelId) ?? throw new KeyNotFoundException($"panel '{panelId}' not found");
        var old = node.Leaf!;
        replacement.Rect = old.Rect;
        replacement.Focused = old.Focused;
        node.Leaf = replacement;
        _panels.Replace(panelId, replacement);
        _capsVer++;
    }

    /// <summary>
    /// Toggles <see cref="Panel.IsVisible"/> (SC2 #1210) and invalidates the
    /// geometry cache — hidden panels are excluded from the next solve.
    /// </summary>
    /// <exception cref="KeyNotFoundException"><paramref name="panelId"/> is unknown.</exception>
    public void SetVisible(string panelId, bool visible)
    {
        var panel = GetPanel(panelId);
        if (panel.IsVisible == visible)
        {
            return;
        }

        panel.IsVisible = visible;
        _capsVer++;
    }

    /// <summary>
    /// Sets <see cref="Panel.FixedSize"/> (SC2 #1210, Spectre Size wins) and
    /// invalidates the geometry cache. Null clears back to ratio-driven.
    /// </summary>
    /// <exception cref="KeyNotFoundException"><paramref name="panelId"/> is unknown.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is negative.</exception>
    public void SetFixedSize(string panelId, int? size)
    {
        SplitDir axis = FindOwningSplit(_root, panelId)?.Dir ?? SplitDir.Horizontal;
        SetFixedSize(panelId, size, axis);
    }

    /// <summary>Sets the fixed size for a leaf along an explicit split axis.</summary>
    public void SetFixedSize(string panelId, int? size, SplitDir axis)
    {
        if (size.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(size.Value);
        }

        var panel = GetPanel(panelId);
        SplitDir? nextAxis = size.HasValue ? axis : null;
        if (panel.FixedSize == size && panel.FixedAxis == nextAxis)
        {
            return;
        }

        panel.FixedSize = size;
        panel.FixedAxis = nextAxis;
        _capsVer++;
    }

    /// <summary>
    /// Idempotent fixpoint normalization of the tree's split ratios. Stored
    /// ratios are brought into the solver's canonical [0.05, 0.95] range
    /// (non-finite values become 0.5), so a tree assembled from untrusted
    /// specs has one representation before the first solve. The shape is
    /// already canonical by construction — <see cref="Split"/>,
    /// <see cref="AddStack"/> and <see cref="Remove"/> promote survivors — so
    /// no structural rewrite is needed here. Bumps the layout cache version
    /// only when a ratio actually changed.
    /// </summary>
    public void Normalize()
    {
        if (NormalizeNode(_root))
        {
            _capsVer++;
        }
    }

    private static bool NormalizeNode(SplitNode? node)
    {
        if (node is null || node.Leaf is not null)
        {
            return false;
        }

        bool changed = false;
        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                changed |= NormalizeNode(child);
            }

            return changed;
        }

        float canonical = CanonicalRatio(node.Ratio);
        if (node.Ratio != canonical)
        {
            node.Ratio = canonical;
            changed = true;
        }

        changed |= NormalizeNode(node.A);
        changed |= NormalizeNode(node.B);
        return changed;
    }

    /// <summary>Canonical ratio shared by tree normalize and spec normalize.</summary>
    internal static float CanonicalRatio(float ratio) =>
        float.IsFinite(ratio) ? Math.Clamp(ratio, 0.05f, 0.95f) : 0.5f;

    public void AddRoot(Panel panel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panel.Id);
        _root = new SplitNode(panel);
        Register(panel);
    }

    /// <summary>Splits the side containing <paramref name="panelId"/>: the old
    /// panel keeps ratio·(usable−gap−newMin), the new one takes the rest.</summary>
    public void Split(string panelId, SplitDir dir, float ratio, Panel newPanel, byte gap = 1)
    {
        var target = FindAndWrap(_root, panelId) ?? throw new KeyNotFoundException($"panel '{panelId}' not found");
        target.Dir = dir;
        target.Ratio = ratio;
        target.GapSize = gap;
        target.A = target.Leaf is not null ? new SplitNode(target.Leaf) : target.A;
        target.B = new SplitNode(newPanel);
        target.Leaf = null;
        Register(newPanel);
        _capsVer++;
    }

    /// <summary>
    /// Swaps the two children of a binary root split and mirrors its ratio.
    /// Used to move the docked sidebar between the left and right edges
    /// without rebuilding panels; returns false when the root is not binary.
    /// </summary>
    public bool SwapRootChildren()
    {
        if (_root is not { Leaf: null, Children: null, A: not null, B: not null })
        {
            return false;
        }

        (_root.A, _root.B) = (_root.B, _root.A);
        _root.Ratio = 1f - _root.Ratio;
        _capsVer++;
        return true;
    }

    /// <summary>
    /// Swaps the two children of the binary split that directly owns
    /// <paramref name="panelId"/> and mirrors its ratio. Moves a nested shell
    /// sidebar between edges without rebuilding panels; returns false when the
    /// panel is not a direct child of a binary split.
    /// </summary>
    public bool SwapChildren(string panelId)
    {
        SplitNode? node = FindOwningSplit(_root, panelId);
        if (node is not { Leaf: null, Children: null, A: not null, B: not null })
        {
            return false;
        }

        (node.A, node.B) = (node.B, node.A);
        node.Ratio = 1f - node.Ratio;
        _capsVer++;
        return true;
    }

    /// <summary>
    /// N-ary Row (#1211): wraps the leaf <paramref name="panelId"/> into a
    /// horizontal stack with the anchor kept as the first child and
    /// <paramref name="panels"/> appended. Each child defaults to an equal
    /// flexible share floored at its minimum. Unblocks 3+ column screens
    /// (dialog button rows) past the binary tree.
    /// </summary>
    public void AddRow(string panelId, IReadOnlyList<Panel> panels, byte gap = 1) =>
        AddStack(panelId, SplitDir.Horizontal, panels, tracks: null, gap);

    /// <summary>
    /// N-ary Column (#1211): vertical analogue of <see cref="AddRow"/> for 3+
    /// stacked rows (dialog frames: header + body + footer).
    /// </summary>
    public void AddColumn(string panelId, IReadOnlyList<Panel> panels, byte gap = 1) =>
        AddStack(panelId, SplitDir.Vertical, panels, tracks: null, gap);

    /// <summary>
    /// N-ary Row/Column with explicit per-child constraints (#1211): seats
    /// <see cref="FlexLayout.Arrange"/> inside <c>SolveNode</c> — the solver
    /// exists, ownership was missing. <paramref name="tracks"/> holds one
    /// entry per panel in <paramref name="panels"/> (the anchor keeps an
    /// equal flexible share floored at its minimum).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="panels"/> is empty,
    /// a panel id is duplicated or already in the tree, or the track count
    /// does not match the panel count.</exception>
    /// <exception cref="KeyNotFoundException">No leaf holds
    /// <paramref name="panelId"/>.</exception>
    public void AddStack(
        string panelId,
        SplitDir dir,
        IReadOnlyList<Panel> panels,
        IReadOnlyList<FlexTrack>? tracks = null,
        byte gap = 1)
    {
        ArgumentNullException.ThrowIfNull(panels);
        if (panels.Count == 0)
            throw new ArgumentException("At least one panel is required.", nameof(panels));
        if (tracks is not null && tracks.Count != panels.Count)
            throw new ArgumentException("Track count must match panel count.", nameof(tracks));
        var target = FindAndWrap(_root, panelId) ?? throw new KeyNotFoundException($"panel '{panelId}' not found");
        if (target.Leaf is null)
            throw new InvalidOperationException($"panel '{panelId}' is already a container; stacks only wrap leaves.");
        foreach (var p in panels)
        {
            ArgumentNullException.ThrowIfNull(p);
            if (p.Id == panelId || _panels.Contains(p.Id))
                throw new ArgumentException($"panel '{p.Id}' is already in the tree.", nameof(panels));
        }

        var children = new List<SplitNode>(panels.Count + 1) { new SplitNode(target.Leaf) };
        var built = new List<FlexTrack>(panels.Count + 1) { FlexTrack.Min(target.Leaf.MinAlong(dir)) };
        for (int i = 0; i < panels.Count; i++)
        {
            children.Add(new SplitNode(panels[i]));
            built.Add(tracks is not null ? tracks[i] : FlexTrack.Min(panels[i].MinAlong(dir)));
            Register(panels[i]);
        }

        target.Leaf = null;
        target.A = null;
        target.B = null;
        target.Dir = dir;
        target.GapSize = gap;
        target.Children = children;
        target.Tracks = built;
        _capsVer++;
    }

    /// <summary>
    ///     Retargets the ratio of the split created by <see cref="Split" /> for
    ///     <paramref name="panelId" /> — instantly, with no spring. The animated
    ///     counterpart is <see cref="AnimateRatio" />; this one exists for
    ///     size-in-rows chrome (the tab strip, #389) whose height must be an exact
    ///     number of rows rather than a fraction of the viewport.
    /// </summary>
    /// <remarks>
    ///     A ratio is still viewport-relative, so a caller that wants a fixed
    ///     pixel count recomputes it on resize: <c>rows / (float)viewportHeight</c>.
    ///     The solver clamps the result to the panel's minimum, so a viewport too
    ///     short to host both leaves collapses the strip to zero rows instead of
    ///     overlapping its neighbour.
    /// </remarks>
    public void SetRatio(string panelId, float ratio)
    {
        var node = FindOwningSplit(_root, panelId)
                   ?? throw new KeyNotFoundException($"panel '{panelId}' is not split against a sibling");
        if (Math.Abs(node.Ratio - ratio) <= 0f)
            return;
        node.Ratio = ratio;
        // A retarget supersedes any in-flight spring: the caller asked for an
        // exact size, and leaving the spring running would keep nudging it.
        _ratioSprings.Remove(panelId);
        _capsVer++;
    }

    public void Remove(string panelId)
    {
        _ratioSprings.Remove(panelId);
        _minWidthSprings.Remove(panelId);
        if (_root?.Leaf?.Id == panelId)
        {
            _panels.Remove(panelId);
            _root = null;
            _capsVer++;
            return;
        }

        RemoveFrom(_root, panelId);
        _capsVer++;
    }

    /// <summary>
    /// Springs the split ratio of the split created by
    /// <see cref="Split" /> for <paramref name="panelId" /> toward
    /// <paramref name="target" /> using <see cref="SpringFx" /> physics
    /// (HDS v1 panel-resize motion). Each <see cref="Solve" /> advances the
    /// spring one frame while it is unsettled — the cache is bypassed for
    /// that window so rects track the animation.
    /// </summary>
    public void AnimateRatio(string panelId, float target)
    {
        // The ratio belongs to the split whose A-side leaf is panelId — the
        // same node Split() configured when the panel was wrapped.
        var node = FindSplitWithAChild(_root, panelId) ?? throw new KeyNotFoundException($"panel '{panelId}' has no owning split");
        if (!_ratioSprings.TryGetValue(panelId, out var spring))
        {
            spring = new SpringFx(node.Ratio);
            _ratioSprings[panelId] = spring;
        }

        spring.Retarget(target);
        _capsVer++;
    }

    /// <summary>
    /// Springs the horizontal minimum width of a leaf panel (HDS v1
    /// panel-resize motion). Complements <see cref="AnimateRatio" /> for
    /// show/hide transitions the ratio alone cannot express: while the
    /// sidebar's fixed 42-column minimum pins it, hide must glide the
    /// minimum to 0 (with the ratio to 1) so the solver narrows the panel
    /// across frames instead of binary-collapsing it. Each <see cref="Solve" />
    /// advances the spring one frame while unsettled — the effective leaf
    /// minimum then comes from the spring position, not the immutable
    /// <c>Min</c>. Width-only: vertical (row) minimums are never animated.
    /// </summary>
    public void AnimateMinWidth(string panelId, int target)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(target);
        if (!_panels.Contains(panelId))
        {
            throw new KeyNotFoundException($"panel '{panelId}' not found");
        }

        if (!_minWidthSprings.TryGetValue(panelId, out var spring))
        {
            spring = new SpringFx(_panels.Get(panelId).Min.Width);
            _minWidthSprings[panelId] = spring;
        }

        spring.Retarget(target);
        _capsVer++;
    }

    /// <summary>
    /// True while any spring (ratio or min-width) is still in flight — hosts
    /// use it to keep frames flowing until the resize motion settles. Also
    /// stays true for the solve on which a spring reached rest, because that
    /// solve still moved the rects and its frame must not take the narrow
    /// damage path; the next <see cref="Solve"/> clears the flag.
    /// </summary>
    public bool IsAnimating
    {
        get
        {
            if (_movedOnLastSolve)
            {
                return true;
            }

            foreach (var spring in _ratioSprings.Values)
            {
                if (!spring.Settled)
                {
                    return true;
                }
            }

            foreach (var spring in _minWidthSprings.Values)
            {
                if (!spring.Settled)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Resolves every panel rect for the given viewport. Cached.</summary>
    public void Solve(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);

        bool springsWereActive = false;
        foreach (var spring in _ratioSprings.Values)
        {
            springsWereActive |= !spring.Settled;
        }

        foreach (var spring in _minWidthSprings.Values)
        {
            springsWereActive |= !spring.Settled;
        }

        _movedOnLastSolve = false;
        bool animating = AdvanceSprings();
        if (springsWereActive)
        {
            _movedOnLastSolve = true;
        }
        var key = (width, height, _capsVer);
        if (!animating && _layoutCache.TryGetValue(key, out var hit))
        {
            CacheHitCount++;
            _layoutLru.Remove(hit);
            _layoutLru.AddFirst(hit);
            _solvedOrder.Clear();
            _solvedOrder.AddRange(hit.Value.Rects);
            _focusedId = hit.Value.FocusedId;
            ApplyCached();
            return;
        }

        if (_root is not null && width > 0 && height > 0)
        {
            _solveHeight = height;
            SolveNode(_root, new UIR.Rect(0, 0, width, height));
        }

        // Snapshot rects in stable panel order for cache replay.
        _solvedOrder.Clear();
        foreach (var panel in Ordered())
        {
            _solvedOrder.Add(panel.Rect);
        }

        ApplyCached();
        _focusedId = _panels.Values.FirstOrDefault(p => p.Focused)?.Id;
        FullSolveCount++;
        if (!animating)
        {
            // Mid-flight spring frames are not stored: the key carries no
            // spring position, so caching them would poison the settled hit.
            StoreLayout(key);
        }
    }

    private void StoreLayout((int W, int H, uint Ver) key)
    {
        if (_layoutCache.TryGetValue(key, out var existing))
        {
            _layoutLru.Remove(existing);
            _layoutCache.Remove(key);
        }

        // The ToArray below is NOT removable: _solvedOrder is a reused scratch
        // buffer cleared on every Solve, so the cache entry must own its array
        // or the next Solve would overwrite cached rects. Miss-only cost
        // (hits return before StoreLayout), and bounded by MaxCachedLayouts.
        var node = new LinkedListNode<LayoutCacheEntry>(
            new LayoutCacheEntry(key, _solvedOrder.ToArray(), _focusedId));
        _layoutLru.AddFirst(node);
        _layoutCache[key] = node;

        while (_layoutCache.Count > MaxCachedLayouts)
        {
            var last = _layoutLru.Last!;
            _layoutLru.RemoveLast();
            _layoutCache.Remove(last.Value.Key);
        }
    }

    private sealed record LayoutCacheEntry((int W, int H, uint Ver) Key, UIR.Rect[] Rects, string? FocusedId);

    private readonly List<Panel> _orderedBuffer = [];
    private readonly List<UIR.Rect> _solvedOrder = [];
    private string? _focusedId;

    private IEnumerable<Panel> Ordered()
    {
        _orderedBuffer.Clear();
        if (_root is not null)
        {
            Collect(_root, _orderedBuffer);
        }

        return _orderedBuffer;
    }

    private static void Collect(SplitNode node, List<Panel> into)
    {
        if (node.Leaf is not null)
        {
            into.Add(node.Leaf);
            return;
        }

        if (node.Children is not null)
        {
            foreach (var c in node.Children)
                Collect(c, into);
            return;
        }

        if (node.A is not null)
        {
            Collect(node.A, into);
        }

        if (node.B is not null)
        {
            Collect(node.B, into);
        }
    }

    private int _solveHeight;

    private bool IsPanelVisible(Panel panel) =>
        panel.IsVisible && (panel.CollapseBelowHeight <= 0 || _solveHeight >= panel.CollapseBelowHeight);

    private void ApplyCached()
    {
        // Reuse the shared collect buffer — this runs every steady-state frame
        // and must not allocate (an ToArray here costs per panel per frame).
        _orderedBuffer.Clear();
        if (_root is not null)
        {
            Collect(_root, _orderedBuffer);
        }

        for (int i = 0; i < _orderedBuffer.Count && i < _solvedOrder.Count; i++)
        {
            _orderedBuffer[i].Rect = _solvedOrder[i];
        }

        if (_focusedId is not null && _panels.TryGet(_focusedId, out var focused))
        {
            focused.Focused = true;
        }
    }

    private bool AdvanceSprings()
    {
        if (_ratioSprings.Count == 0 && _minWidthSprings.Count == 0)
        {
            return false;
        }

        bool anyUnsettled = false;
        foreach (var (panelId, spring) in _ratioSprings)
        {
            double position = spring.Step();
            var node = FindSplitWithAChild(_root, panelId);
            if (node is not null)
            {
                node.Ratio = (float)position;
                anyUnsettled |= !spring.Settled;
            }
        }

        foreach (var spring in _minWidthSprings.Values)
        {
            spring.Step();
            anyUnsettled |= !spring.Settled;
        }

        return anyUnsettled;
    }

    /// <summary>
    ///     The split node <paramref name="id" /> is a direct child of, on either
    ///     side. <see cref="FindSplitWithAChild" /> only inspects the A side,
    ///     which is enough for every existing caller because they all retarget a
    ///     panel that <see cref="Split" /> kept as A; chrome that lands as B (the
    ///     tab strip, #389) needs both.
    /// </summary>
    private static SplitNode? FindOwningSplit(SplitNode? node, string id)
    {
        if (node is null || node.Leaf is not null)
            return null;

        // Stack membership is not a binary split (no Ratio to retarget): only
        // descend looking for a binary node below the stack.
        if (node.Children is not null)
        {
            foreach (var c in node.Children)
            {
                var hit = FindOwningSplit(c, id);
                if (hit is not null)
                    return hit;
            }

            return null;
        }

        if (node.A?.Leaf?.Id == id || node.B?.Leaf?.Id == id)
            return node;

        return FindOwningSplit(node.A, id) ?? FindOwningSplit(node.B, id);
    }

    private static SplitNode? FindSplitWithAChild(SplitNode? node, string id)
    {
        if (node is null || node.Leaf is not null)
        {
            return null;
        }

        // Ratio springs are binary-only: descend through stacks without
        // claiming their members.
        if (node.Children is not null)
        {
            foreach (var c in node.Children)
            {
                var hit = FindSplitWithAChild(c, id);
                if (hit is not null)
                    return hit;
            }

            return null;
        }

        if (node.A?.Leaf?.Id == id)
        {
            return node;
        }

        return FindSplitWithAChild(node.A, id) ?? FindSplitWithAChild(node.B, id);
    }

    /// <summary>
    /// Leaf minimum along a split axis, honoring an active min-width spring:
    /// the spring position replaces the panel's immutable base width while an
    /// entry exists (settled at the base value it is a no-op). Split subtrees
    /// keep their summed static minimum — springs target direct leaves only.
    /// Invisible leaves read 0 (SC2 #1210): they are excluded from the split,
    /// so they must not reserve space through a visible ancestor's minimum.
    /// </summary>
    private int EffectiveMinAlong(SplitNode node, SplitDir dir)
    {
        if (!SubtreeVisible(node))
        {
            return 0;
        }

        if (dir == SplitDir.Horizontal && node.Leaf is not null
            && _minWidthSprings.TryGetValue(node.Leaf.Id, out var spring))
        {
            return Math.Max(0, (int)Math.Round(spring.Position));
        }

        return VisibleMinAlong(node, dir);
    }

    /// <summary>
    /// Minimum extent along <paramref name="dir"/> counting visible leaves
    /// only (SC2 #1210): a fully hidden side contributes 0 and no gap, so a
    /// lone visible sibling measures exactly what it needs.
    /// </summary>
    private int VisibleMinAlong(SplitNode node, SplitDir dir)
    {
        if (node.Leaf is not null)
        {
            return IsPanelVisible(node.Leaf) ? node.Leaf.MinAlong(dir) : 0;
        }

        bool visA = node.A is not null && SubtreeVisible(node.A);
        bool visB = node.B is not null && SubtreeVisible(node.B);
        if (visA && visB)
        {
            return dir == node.Dir
                ? VisibleMinAlong(node.A!, dir) + VisibleMinAlong(node.B!, dir) + node.GapSize
                : Math.Max(VisibleMinAlong(node.A!, dir), VisibleMinAlong(node.B!, dir));
        }

        if (visA)
        {
            return VisibleMinAlong(node.A!, dir);
        }

        return node.B is not null ? VisibleMinAlong(node.B, dir) : 0;
    }

    /// <summary>True when the node holds at least one visible leaf (SC2 #1210).</summary>
    private bool SubtreeVisible(SplitNode node)
    {
        if (node.Leaf is not null)
        {
            return IsPanelVisible(node.Leaf);
        }

        return (node.A is not null && SubtreeVisible(node.A))
            || (node.B is not null && SubtreeVisible(node.B));
    }

    /// <summary>
    /// Fixed size carried by a direct leaf child (SC2 #1210, Spectre Size):
    /// subtrees never carry one — chrome with exact rows/columns (tab strip,
    /// status bar) is always a leaf.
    /// </summary>
    private static int? FixedOf(SplitNode node, SplitDir dir)
    {
        if (node.Leaf is not null)
        {
            return node.Leaf.FixedAxis == dir ? node.Leaf.FixedSize : null;
        }

        if (node.Children is not null)
        {
            foreach (SplitNode child in node.Children)
            {
                int? fixedChild = FixedOf(child, dir);
                if (fixedChild.HasValue)
                {
                    return fixedChild;
                }
            }

            return null;
        }

        if (node.Dir != dir)
        {
            int? fixedA = FixedOf(node.A!, dir);
            if (fixedA.HasValue)
            {
                return fixedA;
            }

            return FixedOf(node.B!, dir);
        }

        return null;
    }

    private UIR.Rect SolveNode(SplitNode node, UIR.Rect avail)
    {
        if (node.Leaf is not null)
        {
            // Single-panel tree (or recursion base): a hidden root owns no cells.
            node.Leaf.Rect = IsPanelVisible(node.Leaf) ? avail : default;
            return avail;
        }

        // N-ary Row/Column (#1211): the solver exists in FlexLayout — seat it.
        // Bare Rect here is the engine vocabulary (same namespace); UIR.Rect
        // is the Rendering twin with the identical shape, converted fieldwise.
        if (node.Children is not null)
        {
            var children = node.Children;
            int n = children.Count;
            if (n == 0)
                return avail;
            Span<FlexTrack> tracks = n <= 256 ? stackalloc FlexTrack[n] : new FlexTrack[n];
            for (int i = 0; i < n; i++)
                tracks[i] = node.Tracks![i];
            Span<Rect> rects = n <= 256 ? stackalloc Rect[n] : new Rect[n];
            FlexLayout.Arrange(node.Dir, new Rect(avail.X, avail.Y, avail.Width, avail.Height), tracks, rects, gap: node.GapSize);
            for (int i = 0; i < n; i++)
            {
                var r = rects[i];
                _ = SolveNode(children[i], new UIR.Rect(r.X, r.Y, r.Width, r.Height));
            }

            return avail;
        }

        SplitNode childA = node.A!;
        SplitNode childB = node.B!;

        // Visibility filter (SC2 #1210, Spectre IsVisible): the visible sibling
        // takes the full extent with no gap; hidden subtrees read default rects.
        bool visA = SubtreeVisible(childA);
        bool visB = SubtreeVisible(childB);
        if (!visA && !visB)
        {
            CollapseAll(node);
            return avail;
        }

        if (!visA)
        {
            CollapseAll(childA);
            return SolveNode(childB, avail);
        }

        if (!visB)
        {
            CollapseAll(childB);
            return SolveNode(childA, avail);
        }

        bool horizontal = node.Dir == SplitDir.Horizontal;
        int total = horizontal ? avail.Width : avail.Height;
        int gap = Math.Min(node.GapSize, total);
        int usable = total - gap;

        int minA = EffectiveMinAlong(childA, node.Dir);
        int minB = EffectiveMinAlong(childB, node.Dir);

        // Collapse: when children cannot both fit, sacrifice the lower priority.
        if (usable < minA + minB)
        {
            var winner = PickWinner(node);
            var loser = ReferenceEquals(winner, childA) ? childB : childA;
            CollapseAll(loser);
            return SolveNode(winner, avail);
        }

        SplitRatio.Resolve(usable, node.Ratio, FixedOf(childA, node.Dir), FixedOf(childB, node.Dir), minA, minB, out int sizeA, out int sizeB);

        UIR.Rect rectA, rectB;
        if (horizontal)
        {
            rectA = new UIR.Rect(avail.X, avail.Y, sizeA, avail.Height);
            rectB = new UIR.Rect(avail.X + sizeA + gap, avail.Y, sizeB, avail.Height);
        }
        else
        {
            rectA = new UIR.Rect(avail.X, avail.Y, avail.Width, sizeA);
            rectB = new UIR.Rect(avail.X, avail.Y + sizeA + gap, avail.Width, sizeB);
        }

        _ = SolveNode(node.A!, rectA);
        _ = SolveNode(node.B!, rectB);
        return avail;
    }

    private static SplitNode PickWinner(SplitNode node) =>
        PriorityOf(node.A!) >= PriorityOf(node.B!) ? node.A! : node.B!;

    private static int PriorityOf(SplitNode n)
    {
        if (n.Leaf is not null)
            return n.Leaf.Priority;
        if (n.Children is not null)
        {
            // A stack defends as its strongest member (a group holding a
            // status bar survives like one); empty stacks collapse first.
            int max = int.MinValue;
            foreach (var c in n.Children)
                max = Math.Max(max, PriorityOf(c));
            return max;
        }

        return Math.Max(PriorityOf(n.A!), PriorityOf(n.B!));
    }

    private static void CollapseAll(SplitNode node)
    {
        if (node.Leaf is not null)
        {
            node.Leaf.Rect = default;
            return;
        }

        if (node.Children is not null)
        {
            foreach (var c in node.Children)
                CollapseAll(c);
            return;
        }

        CollapseAll(node.A!);
        CollapseAll(node.B!);
    }

    private SplitNode? FindAndWrap(SplitNode? node, string id)
    {
        if (node is null)
        {
            return null;
        }

        if (node.Leaf?.Id == id)
        {
            return node;
        }

        // Split/Stack target leaves nested inside a Row/Column.
        if (node.Children is not null)
        {
            foreach (var c in node.Children)
            {
                var hit = FindAndWrap(c, id);
                if (hit is not null)
                    return hit;
            }

            return null;
        }

        return FindAndWrap(node.A, id) ?? FindAndWrap(node.B, id);
    }

    private bool RemoveFrom(SplitNode? node, string id)
    {
        if (node is null || node.Leaf is not null)
        {
            return false;
        }

        if (node.Children is not null)
        {
            for (int i = 0; i < node.Children.Count; i++)
            {
                if (node.Children[i].Leaf?.Id == id)
                {
                    node.Children.RemoveAt(i);
                    node.Tracks!.RemoveAt(i);
                    _panels.Remove(id);
                    if (node.Children.Count == 1)
                    {
                        // A lone survivor needs no container: splice it in.
                        var survivor = node.Children[0];
                        node.Leaf = survivor.Leaf;
                        node.A = survivor.A;
                        node.B = survivor.B;
                        node.Children = survivor.Children;
                        node.Tracks = survivor.Tracks;
                        if (survivor.Leaf is null)
                        {
                            node.Dir = survivor.Dir;
                            node.Ratio = survivor.Ratio;
                            node.GapSize = survivor.GapSize;
                        }
                    }

                    return true;
                }
            }

            foreach (var c in node.Children)
            {
                if (RemoveFrom(c, id))
                    return true;
            }

            return false;
        }

        if (node.A?.Leaf?.Id == id)
        {
            Promote(node, keepB: true);
            _panels.Remove(id);
            return true;
        }

        if (node.B?.Leaf?.Id == id)
        {
            Promote(node, keepB: false);
            _panels.Remove(id);
            return true;
        }

        return RemoveFrom(node.A, id) || RemoveFrom(node.B, id);
    }

    private void Promote(SplitNode node, bool keepB)
    {
        var survivor = keepB ? node.B! : node.A!;
        if (survivor.Leaf is not null)
        {
            node.Leaf = survivor.Leaf;
            node.A = null;
            node.B = null;
            node.Children = null;
            node.Tracks = null;
        }
        else
        {
            node.Dir = survivor.Dir;
            node.Ratio = survivor.Ratio;
            node.GapSize = survivor.GapSize;
            node.A = survivor.A;
            node.B = survivor.B;
            node.Children = survivor.Children;
            node.Tracks = survivor.Tracks;
        }
    }

    private void Register(Panel panel) => _panels.Register(panel);
}
