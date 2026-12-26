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
    /// <summary>Finds the visible shell side dock leaf (left or right), if any.</summary>
    internal static CellForgeDockPanel? FindVisibleSideDock(ChatScreen screen)
    {
        foreach (Panel panel in screen.Tree.Panels)
        {
            if (panel is CellForgeDockPanel dock
                && dock.HostsAnyPlacement
                && dock.IsVisible
                && dock.Placement is TuiPanelPlacement.Left or TuiPanelPlacement.Right)
            {
                return dock;
            }
        }

        return null;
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

        if (screen.Shell.SupportsShell)
        {
            screen.Shell.SetPageActive(false);
            RefreshShellLayout(screen, viewportWidth, viewportHeight);
        }

        var view = registry.View(state);

        bool timelinePresent = false;
        foreach (var panel in screen.Tree.Panels)
        {
            if (panel.Id == ChatTimelinePanel.DefaultId)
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
            if (screen.Shell.SupportsShell)
            {
                screen.Shell.SetPageActive(false);
                RefreshShellLayout(screen, viewportWidth, viewportHeight);
            }

            return;
        }

        if (screen.Shell.SupportsShell)
        {
            ShellPanelsPlacement placement = screen.Shell.Config.ResolvePanelsPlacement(viewportWidth);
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
        ScreenBuilder.AttachLeaf(screen.Tree, ChatTimelinePanel.DefaultId, SplitDir.Vertical, leaf, height, gap: 0);
        screen.Shell.SetPageActive(true);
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
        screen.Shell.SetPageActive(false);
        screen.Shell.ApplyVisibility();
        bool left = screen.Shell.Config.PanelsSide == SidebarSide.Left;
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
        int width = screen.Shell.Config.ResolvePanelDockColumns(Math.Max(1, viewportWidth), screen.Shell.Collapsed);
        ScreenBuilder.AttachLeaf(screen.Tree, ChatTimelinePanel.DefaultId, SplitDir.Horizontal, leaf, width, gap: 0);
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
            screen.Shell.ApplyLayout(viewportWidth, viewportHeight);
        }
        else
        {
            screen.Shell.ApplyVisibility();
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
        int h = CellForgeDockPanel.SizeOf(view, active);
        var leaf = new CellForgeDockPanel(CellForgeDockPanel.BottomId, TuiPanelPlacement.Bottom, CellForgeDockPanel.BottomPriority)
        {
            Providers = new[] { active },
            View = view,
            State = state,
            Services = services,
        };
        // Ratio math lives in ScreenBuilder.AttachLeaf (#1201): the single
        // home for the bottom/side reservation so both stay identical.
        ScreenBuilder.AttachLeaf(screen.Tree, ChatTimelinePanel.DefaultId, SplitDir.Vertical, leaf, h, gap: 0);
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
        int w = Math.Max(1, CellForgeDockPanel.SizeOf(view, active));
        ScreenBuilder.AttachLeaf(screen.Tree, ChatTimelinePanel.DefaultId, SplitDir.Horizontal, leaf, w, gap: 1);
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
                ? CellForgeDockPanel.SizeOf(view, provider)
                : Math.Max(1, width);
            h = provider.DefaultPlacement is TuiPanelPlacement.Left or TuiPanelPlacement.Right
                ? Math.Max(1, height)
                : CellForgeDockPanel.SizeOf(view, provider);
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
        int h = Math.Min(CellForgeDockPanel.SizeOf(view, active), buffer.Rows - y);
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
