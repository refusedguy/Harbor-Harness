using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

public class ShellChromeLayoutTests
{
    [Test]
    public async Task IsNarrow_Threshold_IsBelow100Columns()
    {
        await Assert.That(ShellChromeLayout.IsNarrow(99)).IsTrue();
        await Assert.That(ShellChromeLayout.IsNarrow(100)).IsFalse();
    }

    [Test]
    public async Task Config_Ranges_ClampToShellAndPanelBounds()
    {
        await Assert.That(ShellChromeLayout.ClampWidth(5)).IsEqualTo(ShellChromeConfig.MinWidth);
        await Assert.That(ShellChromeLayout.ClampWidth(99)).IsEqualTo(ShellChromeConfig.MaxWidth);
        await Assert.That(ShellChromeLayout.ClampPanelWidth(5)).IsEqualTo(ShellChromeConfig.MinPanelWidth);
        await Assert.That(ShellChromeLayout.ClampPanelWidth(200)).IsEqualTo(ShellChromeConfig.MaxPanelWidth);
        await Assert.That(ShellChromeConfig.Default.Width).IsEqualTo(ShellChromeConfig.DefaultWidth);
        await Assert.That(ShellChromeConfig.None.UsesShellChrome).IsFalse();
    }

    [Test]
    public async Task ResolvePanelsPlacement_KeepsExplicitDockOrPageStableAcrossWidths()
    {
        ShellChromeConfig page = ShellChromeConfig.Default with { Panels = ShellPanelsPlacement.Page };
        ShellChromeConfig dock = ShellChromeConfig.Default with { Panels = ShellPanelsPlacement.Dock };
        ShellChromeConfig legacy = ShellChromeConfig.Default with { Panels = ShellPanelsPlacement.Auto };
        foreach (int cols in new[] { 80, 108, 140, 200 })
        {
            await Assert.That(ShellChromeLayout.ResolvePanelsPlacement(page, cols)).IsEqualTo(ShellPanelsPlacement.Page);
            await Assert.That(ShellChromeLayout.ResolvePanelsPlacement(dock, cols)).IsEqualTo(ShellPanelsPlacement.Dock);
            await Assert.That(ShellChromeLayout.ResolvePanelsPlacement(legacy, cols)).IsEqualTo(ShellPanelsPlacement.Dock);
        }
    }

    [Test]
    public async Task HeaderVisibility_IsNarrowOrTopOrOff()
    {
        ShellChromeConfig always = ShellChromeConfig.Default;
        await Assert.That(ShellChromeLayout.ShouldShowHeader(always, 108)).IsFalse();
        await Assert.That(ShellChromeLayout.ShouldShowHeader(always, 80)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowHeader(always with { Mode = SidebarMode.Top }, 108)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowHeader(always with { Mode = SidebarMode.Hidden }, 108)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowHeader(always with { Mode = SidebarMode.Rail }, 108)).IsFalse();
    }

    [Test]
    public async Task SidebarColumns_ModeCollapseAndViewport()
    {
        ShellChromeConfig expanded = ShellChromeConfig.Default with { Width = 32 };
        await Assert.That(ShellChromeLayout.ResolveSidebarColumns(expanded, 108, collapsed: false)).IsEqualTo(32);
        await Assert.That(ShellChromeLayout.ResolveSidebarColumns(expanded, 108, collapsed: true))
            .IsEqualTo(ShellChromeConfig.RailWidth);
        await Assert.That(ShellChromeLayout.ResolveSidebarColumns(
                expanded with { Mode = SidebarMode.Rail }, 108, collapsed: true))
            .IsEqualTo(ShellChromeConfig.RailWidth);
        await Assert.That(ShellChromeLayout.ResolveSidebarColumns(
                expanded with { Mode = SidebarMode.Top }, 108, collapsed: false))
            .IsEqualTo(0);
        await Assert.That(ShellChromeLayout.ResolveSidebarColumns(expanded, 99, collapsed: false)).IsEqualTo(0);
        await Assert.That(ShellChromeLayout.ShouldShowSidebar(expanded, 108, hasShellSidebar: true)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowSidebar(expanded, 108, hasShellSidebar: false)).IsFalse();
    }

    [Test]
    public async Task ShellSidebarColumns_ShrinksBesideDockOnlyWhenExpanded()
    {
        ShellChromeConfig wide = ShellChromeConfig.Default with { Width = 40, PanelWidth = 48 };
        await Assert.That(ShellChromeLayout.ResolveShellSidebarColumns(wide, 140, collapsed: false, sideDockOpen: false))
            .IsEqualTo(40);
        await Assert.That(ShellChromeLayout.ResolveShellSidebarColumns(wide, 140, collapsed: false, sideDockOpen: true))
            .IsEqualTo(40);
        await Assert.That(ShellChromeLayout.ResolveShellSidebarColumns(wide, 120, collapsed: false, sideDockOpen: true))
            .IsEqualTo(40);
        await Assert.That(ShellChromeLayout.ResolveShellSidebarColumns(wide, 100, collapsed: false, sideDockOpen: true))
            .IsEqualTo(38);
        await Assert.That(ShellChromeLayout.ResolveShellSidebarColumns(wide, 100, collapsed: true, sideDockOpen: true))
            .IsEqualTo(ShellChromeConfig.RailWidth);
    }

    [Test]
    public async Task PanelDockWidth_ClampsExplicitWidthAndKeepsChatFloor()
    {
        ShellChromeConfig config = ShellChromeConfig.Default with { PanelWidth = 200 };
        await Assert.That(ShellChromeLayout.ResolvePanelDockWidth(config, 140))
            .IsEqualTo(ShellChromeConfig.MaxPanelWidth);
        await Assert.That(ShellChromeLayout.ResolvePanelDockWidth(config, 140, shellSidebarWidth: 28))
            .IsEqualTo(72);
        await Assert.That(ShellChromeLayout.ResolveDockWidth(139)).IsEqualTo(36);
        await Assert.That(ShellChromeLayout.ResolveDockWidth(140)).IsEqualTo(40);
    }

    [Test]
    public async Task ContextSidebar_RespectsCollapseClampDockAndFloors()
    {
        ShellChromeConfig config = ShellChromeConfig.Default with { ContextWidth = 99 };
        ShellContextSidebarLayout wide = ShellChromeLayout.ResolveContextSidebar(config, 140, 40, 28);
        await Assert.That(wide.Visible).IsTrue();
        await Assert.That(wide.Width).IsEqualTo(ShellChromeConfig.MaxWidth);
        await Assert.That(ShellChromeLayout.ResolveContextSidebar(config, 140, 40, 28, rightDockOpen: true))
            .IsEqualTo(ShellContextSidebarLayout.Hidden);
        ShellContextSidebarLayout collapsed = ShellChromeLayout.ResolveContextSidebar(
            config with { ContextCollapsed = true }, 80, 24, 0);
        await Assert.That(collapsed.Visible).IsTrue();
        await Assert.That(collapsed.Collapsed).IsTrue();
        await Assert.That(collapsed.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(140, 40, 28)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(108, 34, 28)).IsFalse();
    }
}
