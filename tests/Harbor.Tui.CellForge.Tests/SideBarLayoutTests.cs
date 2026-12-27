using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

public class SideBarLayoutTests
{
    private static ChatScreen Build() => ChatScreen.Build(new ComposerController(), new StatusViewModel { Model = "m" });

    [Test]
    public async Task Build_Default_IncludesSidebarPanel()
    {
        var screen = Build();
        await Assert.That(screen.Sidebar).IsNotNull();
        await Assert.That(screen.Tree.Panels.Any(p => p.Id == SideBarPanel.DefaultId)).IsTrue();
    }

    [Test]
    public async Task Build_NoSidebar_KeepsLegacyLayout()
    {
        var screen = ChatScreen.Build(new ComposerController(), new StatusViewModel(), includeSidebar: false);
        await Assert.That(screen.Sidebar).IsNull();
        await Assert.That(screen.Tree.Panels.Any(p => p.Id == SideBarPanel.DefaultId)).IsFalse();
    }

    [Test]
    public async Task Solve_NarrowTerminal_SidebarCollapsed()
    {
        var screen = Build();
        screen.Tree.Solve(40, 24);
        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(0);
        await Assert.That(screen.Timeline.Rect.Width).IsEqualTo(40);
    }

    [Test]
    public async Task Solve_BelowAutoShow_SidebarCollapsed()
    {
        var screen = Build();
        screen.Tree.Solve(119, 30);
        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(0);
    }

    [Test]
    public async Task Solve_WideTerminal_SidebarPinnedAt42()
    {
        var screen = Build();
        screen.Tree.Solve(160, 40);

        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(42);
        await Assert.That(screen.Sidebar.Rect.X).IsEqualTo(160 - 42);
        await Assert.That(screen.Sidebar.Rect.Right).IsEqualTo(160);
        await Assert.That(screen.Timeline.Rect.Width).IsEqualTo(160 - 42);
        await Assert.That(screen.Timeline.Rect.X).IsEqualTo(0);
    }

    [Test]
    public async Task Solve_LeftSidebar_DocksOnLeftEdge()
    {
        var screen = ChatScreen.Build(new ComposerController(), new StatusViewModel { Model = "m" },
            sidebarSide: SidebarSide.Left, sidebarWidth: 42);
        screen.Tree.Solve(160, 40);

        await Assert.That(screen.Sidebar!.Rect.X).IsEqualTo(0);
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(42);
        await Assert.That(screen.Timeline.Rect.X).IsEqualTo(42);
        await Assert.That(screen.Timeline.Rect.Width).IsEqualTo(160 - 42);
    }

    [Test]
    public async Task Solve_CustomSidebarWidth_ShrinksMainColumn()
    {
        var screen = ChatScreen.Build(new ComposerController(), new StatusViewModel { Model = "m" },
            sidebarWidth: 56);
        screen.Tree.Solve(160, 40);

        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(56);
        await Assert.That(screen.Sidebar.Rect.X).IsEqualTo(160 - 56);
        await Assert.That(screen.Timeline.Rect.Width).IsEqualTo(160 - 56);
        await Assert.That(screen.Composer.Rect.Width).IsEqualTo(160 - 56);
        await Assert.That(screen.Status.Rect.Width).IsEqualTo(160 - 56);
        await Assert.That(screen.Status.Rect.X).IsEqualTo(0);
    }

    [Test]
    public async Task SetSidebarSide_SwapsEdgesWithoutRebuildingPanels()
    {
        var screen = Build();
        screen.Tree.Solve(160, 40);
        SideBarPanel panel = screen.Sidebar!;

        screen.Shell.SetSidebarSide(SidebarSide.Left);
        screen.Tree.Solve(160, 40);

        await Assert.That(screen.Shell.SidebarSide).IsEqualTo(SidebarSide.Left);
        await Assert.That(screen.Sidebar).IsSameReferenceAs(panel);
        await Assert.That(panel.Rect.X).IsEqualTo(0);
        await Assert.That(screen.Timeline.Rect.X).IsEqualTo(42);
    }

    [Test]
    public async Task Solve_CompactHeight_CollapsesSidebarBelowThirtyRows()
    {
        var screen = Build();
        screen.Tree.Solve(120, 29);
        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(0);
        await Assert.That(screen.Timeline.Rect.Width).IsEqualTo(120);

        screen.Tree.Solve(120, 30);
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(42);
    }

    [Test]
    public async Task Solve_AtAutoShowThreshold_SidebarVisible()
    {
        var screen = Build();
        screen.Tree.Solve(120, 30);
        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(42);
    }

    [Test]
    public async Task Solve_WideTerminal_StatusRowStaysInsideMainColumn()
    {
        var screen = Build();
        screen.Tree.Solve(160, 40);
        await Assert.That(screen.Status.Rect.X).IsEqualTo(0);
        await Assert.That(screen.Status.Rect.Width).IsEqualTo(160 - 42);
        await Assert.That(screen.Composer.Rect.X).IsEqualTo(0);
        await Assert.That(screen.Composer.Rect.Width).IsEqualTo(160 - 42);
    }

    [Test]
    public async Task Paint_CollapsedSidebar_Skips()
    {
        var screen = Build();
        screen.Tree.Solve(40, 24);
        var buffer = TestRender.Buffer(40, 24);
        screen.Sidebar!.Paint(buffer);
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(0);
    }
}
