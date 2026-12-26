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
    private ChatShellLayout? _shellLayout;

    /// <summary>Shell and dock layout model that owns the screen's chrome state.</summary>
    internal ChatShellLayout Shell => _shellLayout ??= new ChatShellLayout(this);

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
        var timeline = new ChatTimelinePanel(ChatTimelinePanel.DefaultId, minWidth: timelineMinWidth, minHeight: 4, priority: int.MaxValue);
        var composerPanel = new ComposerPanel(ComposerPanel.DefaultId, composer, minWidth: 10, minHeight: minComposerRows, priority: 50)
        {
            ShowCard = true,
        };
        var statusRow = new StatusPanel(StatusPanel.DefaultId, status, minWidth: 10, minHeight: 1, priority: int.MaxValue, timeProvider: timeProvider);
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
            ? new SideBarPanel(SideBarPanel.DefaultId, minWidth: shellMode ? ShellChromeConfig.ContextSidebarWidth : sidebarWidth, priority: 5)
            : null;
        SideBarPanel? shellSidebar = shellMode
            ? new SideBarPanel(SideBarPanel.ShellSidebarId, minWidth: ShellChromeConfig.RailWidth, priority: 5)
            : null;
        SideBarPanel? header = shellMode
            ? new SideBarPanel(SideBarPanel.HeaderId, minWidth: 1, priority: 5)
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
            tree.Split(SideBarPanel.HeaderId, SplitDir.Vertical, 0.05f, shellSidebar, gap: 0);
            tree.Split(SideBarPanel.ShellSidebarId, SplitDir.Horizontal, 0.26f, timeline, gap: 0);
            tree.Split(ChatTimelinePanel.DefaultId, SplitDir.Horizontal, 0.72f, sidebar, gap: 0);
            tree.SetFixedSize(SideBarPanel.HeaderId, 1, SplitDir.Vertical);
            tree.SetFixedSize(SideBarPanel.ShellSidebarId, sidebarWidth, SplitDir.Horizontal);
            tree.SetFixedSize(
                SideBarPanel.DefaultId,
                ShellChromeConfig.ClampWidth(shell!.ContextWidth),
                SplitDir.Horizontal);
            if (shell.Side == SidebarSide.Right)
            {
                tree.SwapChildren(SideBarPanel.ShellSidebarId);
            }
        }
        else if (sidebar is not null)
        {
            // The sidebar is a fixed-width root column on the configured
            // edge; the main column owns tabs, timeline, composer and status.
            if (sidebarSide == SidebarSide.Left)
            {
                tree.AddRoot(sidebar);
                tree.Split(SideBarPanel.DefaultId, SplitDir.Horizontal, 0.26f, timeline, gap: 0);
            }
            else
            {
                tree.AddRoot(timeline);
                tree.Split(ChatTimelinePanel.DefaultId, SplitDir.Horizontal, 0.74f, sidebar, gap: 0);
            }

            tree.SetFixedSize(SideBarPanel.DefaultId, sidebarWidth, SplitDir.Horizontal);
        }
        else
        {
            tree.AddRoot(timeline);
        }

        tree.Split(ChatTimelinePanel.DefaultId, SplitDir.Vertical, timelineRatio, composerPanel, gap: 0);
        tree.Split(ComposerPanel.DefaultId, SplitDir.Vertical, ratio: 1f - (1f / Math.Max(2, minComposerRows)), statusRow, gap: 0);
        // Flush single-row footer: the status row never grows into dead panel
        // rows below the status line; the extra rows stay in the transcript.
        tree.SetFixedSize(StatusPanel.DefaultId, 1, SplitDir.Vertical);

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
            tree.Split(ChatTimelinePanel.DefaultId, SplitDir.Vertical, 1f, tabStrip, gap: 0);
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
            mascotPanel = new MascotPanel(MascotPanel.DefaultId, status, priority: 4, timeProvider: timeProvider);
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
                tree.Split(SideBarPanel.DefaultId, SplitDir.Vertical, 1f, mascotPanel, gap: 0);
                tree.SetFixedSize(MascotPanel.DefaultId, SideBarLayout.MascotDockRows, SplitDir.Vertical);
            }
            else if (sidebar is not null)
            {
                mascotPanel.CollapseWithSidebar = true;
                tree.Split(SideBarPanel.DefaultId, SplitDir.Vertical, 1f, mascotPanel, gap: 0);
                tree.SetFixedSize(MascotPanel.DefaultId, SideBarLayout.MascotDockRows, SplitDir.Vertical);
            }
            else
            {
                tree.Split(ComposerPanel.DefaultId, SplitDir.Horizontal, 0.88f, mascotPanel, gap: 0);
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
            CompositionRoot = composition
        };
        screen.Shell.Initialize(sidebarSide, shellMode ? shell : null);

        if (mode == ChatScreenMode.Welcome)
        {
            screen.Shell.SetMode(ChatScreenMode.Welcome);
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
        Tree.SetRatio(SessionTabStripPanel.DefaultId, target);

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
}
