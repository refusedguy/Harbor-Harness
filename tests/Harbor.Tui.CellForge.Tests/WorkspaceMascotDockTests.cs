using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Workspace mascot dock regressions: the sidebar dock must survive the
/// Welcome → Workspace mode transition, honor the auto setting, keep a status
/// footer fallback when the dock collapses, and route boop/click hits inside
/// its painted rect.
/// </summary>
[NotInParallel]
public sealed class WorkspaceMascotDockTests
{
    [After(Test)]
    public void RestoreGlobals()
    {
        MascotModeEnv.SetOverrideForTests(null);
        MascotCandidateEnv.SetOverrideForTests(null);
        MotionPreference.SetOverrideForTests(null);
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private static ChatScreen BuildWorkspace(
        MascotMode mascotMode,
        ChatScreenMode mode = ChatScreenMode.Workspace)
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Idle, Phase = AgentPhase.Auto };
        ChatScreen screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: false,
            mascotMode: mascotMode,
            timeProvider: new ManualTimeProvider(),
            enableEntranceFx: false,
            fixedTick: 0,
            mode: mode);
        screen.Composer.ShowChrome = true;
        screen.Status.ShowChrome = true;
        if (screen.Mascot is { } mascot)
        {
            mascot.Pack = MascotPack.ForCandidate(MascotCandidateId.Portopus);
            mascot.Candidate = MascotCandidateId.Portopus;
            mascot.ColorModeOverride = MascotColorMode.TrueColor;
            mascot.Quips = MascotQuips.Disabled;
            mascot.ShowQuipBubble = false;
            mascot.NowMs = 1000;
            mascot.WindowFocused = true;
            screen.Status.FooterPack = mascot.Pack;
        }

        return screen;
    }

    private static void RoundTripWelcome(ChatScreen screen, int cols, int rows)
    {
        screen.Shell.SetMode(ChatScreenMode.Welcome);
        screen.Shell.SetWelcomeSidebarHidden(true);
        screen.Tree.Solve(cols, rows);
        screen.Shell.SetMode(ChatScreenMode.Workspace);
        screen.Shell.SetWelcomeSidebarHidden(false);
        screen.Tree.Solve(cols, rows);
    }

    private static int CountPaintedCells(ScreenBuffer buffer, Rect rect, bool skipLeftRule = false)
    {
        int painted = 0;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                if (skipLeftRule && x == rect.X)
                {
                    continue;
                }

                Cell cell = buffer.Get(x, y);
                if (cell.Rune != 0 && cell.Rune != (int)' ')
                {
                    painted++;
                }
            }
        }

        return painted;
    }

    [Test]
    public async Task Workspace_AfterWelcomeTransition_RestoresMascotDockAndPaintsInsideSidebar()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        ChatScreen screen = BuildWorkspace(MascotMode.Panel);
        MascotPanel mascot = screen.Mascot!;

        screen.Shell.SetMode(ChatScreenMode.Welcome);
        screen.Shell.SetWelcomeSidebarHidden(true);
        screen.Tree.Solve(120, 36);
        await Assert.That(mascot.IsVisible).IsFalse();
        await Assert.That(mascot.Rect.Width).IsEqualTo(0);
        await Assert.That(mascot.Rect.Height).IsEqualTo(0);

        screen.Shell.SetMode(ChatScreenMode.Workspace);
        screen.Shell.SetWelcomeSidebarHidden(false);
        screen.Tree.Solve(120, 36);

        Rect sidebar = screen.Sidebar!.Rect;
        Rect dock = mascot.Rect;
        await Assert.That(mascot.IsVisible).IsTrue();
        await Assert.That(sidebar.Width).IsEqualTo(SideBarLayout.DefaultWidth);
        await Assert.That(dock.X).IsEqualTo(sidebar.X);
        await Assert.That(dock.Width).IsEqualTo(sidebar.Width);
        await Assert.That(dock.Bottom).IsEqualTo(36);
        await Assert.That(dock.Height).IsEqualTo(SideBarLayout.MascotDockRows);
        await Assert.That(dock.Y).IsEqualTo(36 - SideBarLayout.MascotDockRows);
        await Assert.That(sidebar.Bottom).IsEqualTo(dock.Y);

        screen.Timeline.Timeline.Append(new UserBlock("hello"));
        var buffer = TestRender.Buffer(120, 36);
        for (int i = 0; i < 3; i++)
        {
            screen.Tree.PaintAll(buffer);
        }

        await Assert.That(CountPaintedCells(buffer, dock, skipLeftRule: true)).IsGreaterThan(0);
    }

    [Test]
    public async Task Workspace_AutoMascot_BuildCreatesDockAndPaintsAfterWelcome()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        ChatScreen screen = BuildWorkspace(MascotMode.Auto);

        await Assert.That(screen.Mascot).IsNotNull();
        MascotPanel mascot = screen.Mascot!;
        RoundTripWelcome(screen, 120, 36);

        Rect sidebar = screen.Sidebar!.Rect;
        Rect dock = mascot.Rect;
        await Assert.That(mascot.IsVisible).IsTrue();
        await Assert.That(dock.X).IsEqualTo(sidebar.X);
        await Assert.That(dock.Width).IsEqualTo(sidebar.Width);
        await Assert.That(dock.Bottom).IsEqualTo(36);
        await Assert.That(dock.Height).IsEqualTo(SideBarLayout.MascotDockRows);

        var buffer = TestRender.Buffer(120, 36);
        for (int i = 0; i < 3; i++)
        {
            screen.Tree.PaintAll(buffer);
        }

        await Assert.That(CountPaintedCells(buffer, dock, skipLeftRule: true)).IsGreaterThan(0);
    }

    [Test]
    public async Task Workspace_KittyMode_DockPaintsCellFallbackAfterWelcome()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Kitty);
        MotionPreference.SetOverrideForTests(false);
        ChatScreen screen = BuildWorkspace(MascotMode.Kitty);
        MascotPanel mascot = screen.Mascot!;
        mascot.KittyMode = true;

        RoundTripWelcome(screen, 120, 36);

        Rect dock = mascot.Rect;
        await Assert.That(mascot.IsVisible).IsTrue();
        await Assert.That(dock.Height).IsEqualTo(SideBarLayout.MascotDockRows);

        var buffer = TestRender.Buffer(120, 36);
        for (int i = 0; i < 3; i++)
        {
            screen.Tree.PaintAll(buffer);
        }

        await Assert.That(CountPaintedCells(buffer, dock, skipLeftRule: true)).IsGreaterThan(0);
    }

    [Test]
    public async Task Workspace_WelcomeModeBuild_ShowsMascotDockOnSetModeWorkspace()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        ChatScreen screen = BuildWorkspace(MascotMode.Panel, ChatScreenMode.Welcome);
        MascotPanel mascot = screen.Mascot!;

        screen.Tree.Solve(140, 40);
        await Assert.That(mascot.IsVisible).IsFalse();
        await Assert.That(mascot.Rect.Height).IsEqualTo(0);

        screen.Shell.SetMode(ChatScreenMode.Workspace);
        screen.Shell.SetWelcomeSidebarHidden(false);
        screen.Tree.Solve(140, 40);

        Rect sidebar = screen.Sidebar!.Rect;
        Rect dock = mascot.Rect;
        await Assert.That(mascot.IsVisible).IsTrue();
        await Assert.That(dock.X).IsEqualTo(sidebar.X);
        await Assert.That(dock.Width).IsEqualTo(sidebar.Width);
        await Assert.That(dock.Bottom).IsEqualTo(40);
        await Assert.That(dock.Height).IsEqualTo(SideBarLayout.MascotDockRows);

        var buffer = TestRender.Buffer(140, 40);
        for (int i = 0; i < 3; i++)
        {
            screen.Tree.PaintAll(buffer);
        }

        await Assert.That(CountPaintedCells(buffer, dock, skipLeftRule: true)).IsGreaterThan(0);
    }

    [Test]
    public async Task Workspace_FooterMascotFallback_WhenDockCollapses()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        ChatScreen screen = BuildWorkspace(MascotMode.Panel);
        MascotPanel mascot = screen.Mascot!;

        RoundTripWelcome(screen, 120, 36);
        screen.Shell.SyncMascotFooter(welcomeActive: false);
        await Assert.That(screen.Status.FooterMascotEnabled).IsFalse();

        screen.Tree.Solve(100, 36);
        await Assert.That(mascot.Rect.Width).IsEqualTo(0);
        await Assert.That(mascot.Rect.Height).IsEqualTo(0);
        screen.Shell.SyncMascotFooter(welcomeActive: false);
        await Assert.That(screen.Status.FooterMascotEnabled).IsTrue();

        screen.Status.FooterPack = mascot.Pack;
        var buffer = TestRender.Buffer(100, 36);
        screen.Status.Paint(buffer);
        Rect status = screen.Status.Rect;
        int footerPainted = 0;
        for (int x = Math.Max(status.X, status.Right - 10); x < status.Right; x++)
        {
            Cell cell = buffer.Get(x, status.Y);
            if (cell.Rune != 0 && cell.Rune != (int)' ')
            {
                footerPainted++;
            }
        }

        await Assert.That(footerPainted).IsGreaterThan(0);
    }

    [Test]
    public async Task Workspace_BoopCommandAndClickHitTestFollowMascotDock()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        ChatScreen screen = BuildWorkspace(MascotMode.Panel);
        MascotPanel mascot = screen.Mascot!;

        RoundTripWelcome(screen, 120, 36);
        var buffer = TestRender.Buffer(120, 36);
        for (int i = 0; i < 2; i++)
        {
            screen.Tree.PaintAll(buffer);
        }

        Rect dock = mascot.Rect;
        Rect art = mascot.Mascot3DRect;
        await Assert.That(art.Width).IsGreaterThan(0);
        await Assert.That(art.Height).IsGreaterThan(0);
        await Assert.That(art.X).IsGreaterThanOrEqualTo(dock.X);
        await Assert.That(art.Right).IsLessThanOrEqualTo(dock.Right);
        await Assert.That(art.Y).IsGreaterThanOrEqualTo(dock.Y);
        await Assert.That(art.Bottom).IsLessThanOrEqualTo(dock.Bottom);

        int cx = art.X + (art.Width / 2);
        int cy = art.Y + (art.Height / 2);
        mascot.NowMs = 2000;
        await Assert.That(mascot.BoopAt(cx, cy)).IsTrue();
        await Assert.That(mascot.IsBoopActive).IsTrue();

        mascot.NowMs = 3000;
        await Assert.That(mascot.BoopAt(0, 0)).IsFalse();

        mascot.NowMs = 4000;
        mascot.BoopCommand();
        await Assert.That(mascot.IsBoopActive).IsTrue();
        await Assert.That(mascot.DealWithItActive).IsTrue();
    }
}
