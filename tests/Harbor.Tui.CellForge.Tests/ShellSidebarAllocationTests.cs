using System.Collections.Immutable;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Steady-frame allocation gate for the W16 shell sidebar layout: after the
///     first plan build, repeated paint and hit-test calls reuse the cached row
///     and header-segment plans and allocate nothing.
/// </summary>
public class ShellSidebarAllocationTests
{
    private static ShellSidebarState SidebarState() => new(
        Query: string.Empty,
        Sessions:
        [
            new ShellSessionRow("s1", "First session", "2m", string.Empty, IsActive: true, IsPinned: true, StatusKind: SessionPickerStatus.Running, IsOpenTab: true),
            new ShellSessionRow("s2", "Second session", "12m", string.Empty, IsDirty: true, StatusKind: SessionPickerStatus.Unread),
            new ShellSessionRow("s3", "Third session", "1h"),
            new ShellSessionRow("s4", "Fourth session", "2d", IsOpenTab: true),
        ],
        Panels: Array.Empty<ShellPanelRow>(),
        SelectedIndex: 2,
        IsFocused: true,
        SearchFocused: false,
        ActiveIcon: "sessions",
        Hint: "Sidebar: ↑↓ move · Enter open · p pin · r rename · d delete · / search · Esc back",
        UpdateVersion: "1.2.3");

    private static ShellHeaderState HeaderState() => new(
        Mode: SidebarMode.Top,
        Title: "First session",
        Tabs:
        [
            new ShellSessionRow("s1", "First session", Status: "●", IsActive: true),
            new ShellSessionRow("s2", "Second session"),
            new ShellSessionRow("s3", "Third session"),
        ],
        IsCompact: false,
        Hint: string.Empty);

    private static long Measure(Action action, int iterations)
    {
        for (int i = 0; i < 2_000; i++)
        {
            action();
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            action();
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test]
    public async Task SteadyPaintAndHitTest_ReusesCachedPlan_AndAllocatesNothing()
    {
        var layout = new ShellSidebarLayout();
        var buffer = TestRender.Buffer(120, 34);
        var rect = new Rect(0, 0, 28, 34);
        ShellSidebarState sidebar = SidebarState();
        ShellHeaderState header = HeaderState();
        ShellChromeConfig config = ShellChromeConfig.Default;
        var headerRect = new Rect(0, 0, 120, 1);

        long expanded = Measure(() =>
        {
            layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, sidebar, header, config);
            _ = layout.HitTest(rect, ShellSidebarDisplayMode.Expanded, sidebar, 4, 4, config.ShowHints, config.Side);
            _ = layout.HitTest(rect, ShellSidebarDisplayMode.Expanded, sidebar, 2, 1, config.ShowHints, config.Side);
        }, 2_000);
        await Assert.That(expanded).IsEqualTo(0)
            .Because("the expanded sidebar plan is cached by state/rect/showHints; steady paint and hit-test must not allocate");

        ShellHeaderState headerOnly = header with { Mode = SidebarMode.Top };
        long headerBytes = Measure(() =>
        {
            layout.Paint(buffer, headerRect, ShellSidebarDisplayMode.Header, ShellSidebarState.Empty, headerOnly, config);
            _ = layout.HitTestHeader(headerRect, headerOnly, 16, 0);
            _ = layout.HitTestHeader(headerRect, headerOnly, 120, 0);
        }, 2_000);
        await Assert.That(headerBytes).IsEqualTo(0)
            .Because("header segments are cached by snapshot reference; steady paint and hit-test must not allocate");

        ShellSidebarState rail = sidebar with { SelectedIndex = 1 };
        var railRect = new Rect(0, 0, 5, 34);
        long railBytes = Measure(() =>
        {
            layout.Paint(buffer, railRect, ShellSidebarDisplayMode.Rail, rail, headerOnly, config);
            _ = layout.HitTest(railRect, ShellSidebarDisplayMode.Rail, rail, 2, 4, config.ShowHints, config.Side);
        }, 2_000);
        await Assert.That(railBytes).IsEqualTo(0)
            .Because("rail paint/hit reads static glyph tables only; steady calls must not allocate");
    }

    [Test]
    public async Task PanelPaths_ReuseLayoutCache_ForPaintAndHitTest()
    {
        var panel = new SideBarPanel(SideBarPanel.ShellSidebarId)
        {
            DisplayMode = ShellSidebarDisplayMode.Expanded,
            Shell = ShellChromeConfig.Default,
            ShellState = SidebarState(),
            HeaderState = HeaderState(),
        };
        var tree = new LayoutTree();
        tree.AddRoot(panel);
        tree.Solve(120, 34);
        var buffer = TestRender.Buffer(120, 34);

        long bytes = Measure(() =>
        {
            panel.Paint(buffer);
            _ = panel.HitTestShell(4, 4, showHints: true, side: SidebarSide.Left);
            _ = panel.HitTestShellHeader(16, 0);
        }, 2_000);
        await Assert.That(bytes).IsEqualTo(0)
            .Because("SideBarPanel owns one layout instance so its paint and hit paths share the cached plan");
    }
}
