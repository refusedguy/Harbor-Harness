using System.Collections.Immutable;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// W16 shell foundation contract: responsive L1/L2/L3/L4 layout, panel
/// page/dock promotion, and the mascot reservation invariant
/// (<c>mascot ∩ sidebar = ∅</c>, <c>mascot ∩ dock = ∅</c>,
/// <c>mascot ∩ panel = ∅</c> at 80×24 / 108×34 / 140×40).
/// </summary>
public class ShellLayoutContractTests
{
    private static ChatScreen BuildShell(
        ShellChromeConfig config,
        ChatScreenMode mode = ChatScreenMode.Welcome,
        MascotMode mascotMode = MascotMode.Footer)
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle, Phase = AgentPhase.Auto };
        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: false,
            mascotMode: mascotMode,
            enableEntranceFx: false,
            fixedTick: 0,
            mode: mode,
            shell: config);
        screen.Composer.ShowChrome = true;
        screen.Status.ShowChrome = true;
        return screen;
    }

    private static UiState DiagnosticsState() => new()
    {
        Ui = TerminalUiState.Empty with
        {
            RegisteredPanelIds = ImmutableArray.Create("diagnostics"),
            PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty
                .SetItem("diagnostics", TuiPanelState.Focused),
        },
    };

    private static void OpenDiagnostics(ChatScreen screen, int cols, int rows)
    {
        var registry = CellForgePanelRegistry.CreateDefault();
        UiState state = DiagnosticsState();
        ChatScreenPanelDock.AttachPanels(screen, registry.Registry, state, null, cols, rows);
        ChatScreenPanelDock.UpdatePanels(screen, registry.Registry, state, null);
        screen.Tree.Solve(cols, rows);
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
        && a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

    private static Rect DockRect(ChatScreen screen)
    {
        foreach (Panel panel in screen.Tree.Panels)
        {
            if (panel is CellForgeDockPanel)
            {
                return panel.Rect;
            }
        }

        return default;
    }

    private static void AssertInside(Rect inner, Rect outer)
    {
        if (inner.Width <= 0 || inner.Height <= 0)
        {
            return;
        }

        if (inner.X < outer.X || inner.Y < outer.Y || inner.Right > outer.Right || inner.Bottom > outer.Bottom)
        {
            throw new InvalidOperationException($"rect {inner} is not inside {outer}");
        }
    }

    [Test]
    public async Task L1_Welcome_ResponsiveRects_AndMascotNeverOverlaps_SidebarOrHeader()
    {
        foreach ((int cols, int rows) in new[] { (80, 24), (108, 34), (140, 40) })
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default);
            screen.SetMode(ChatScreenMode.Welcome);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);

            Rect sidebar = screen.Sidebar!.Rect;
            Rect header = screen.Header!.Rect;
            Rect chat = screen.ShellChatRect;
            Rect mascot = screen.ShellWelcomeMascotRect;

            if (cols < 100)
            {
                await Assert.That(sidebar.Width).IsEqualTo(0);
                await Assert.That(header.Width).IsEqualTo(cols);
                await Assert.That(header.Height).IsEqualTo(1);
                await Assert.That(chat.X).IsEqualTo(0);
                await Assert.That(chat.Width).IsEqualTo(cols);
            }
            else
            {
                await Assert.That(sidebar.Width).IsEqualTo(28);
                await Assert.That(sidebar.X).IsEqualTo(0);
                await Assert.That(header.Height).IsEqualTo(0);
                await Assert.That(chat.X).IsEqualTo(28);
                await Assert.That(chat.Width).IsEqualTo(cols - 28);
            }

            await Assert.That(mascot.Width).IsGreaterThan(0);
            await Assert.That(mascot.Height).IsGreaterThan(0);
            AssertInside(mascot, chat);
            await Assert.That(Overlaps(mascot, sidebar)).IsFalse();
            await Assert.That(Overlaps(mascot, header)).IsFalse();
        }
    }

    [Test]
    public async Task L1_PanelPromotion_PageAt108_DockAt140_ParkedWelcomeNeverOverlaps()
    {
        // 80×24: full-page promotion, sidebar folded into the header.
        {
            const int cols = 80, rows = 24;
            ChatScreen screen = BuildShell(ShellChromeConfig.Default);
            screen.SetMode(ChatScreenMode.Welcome);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            OpenDiagnostics(screen, cols, rows);

            Rect page = DockRect(screen);
            Rect sidebar = screen.Sidebar!.Rect;
            await Assert.That(screen.ShellPageActive).IsTrue();
            await Assert.That(page.Width).IsEqualTo(cols);
            await Assert.That(sidebar.Width).IsEqualTo(0);
            await Assert.That(screen.ShellWelcomeMascotRect.Width).IsEqualTo(0);
            await Assert.That(Overlaps(screen.ShellWelcomeMascotRect, page)).IsFalse();
        }

        // 108×34: L1 opens the panel as a main-area page; sidebar stays, welcome parks.
        {
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(ShellChromeConfig.Default);
            screen.SetMode(ChatScreenMode.Welcome);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            OpenDiagnostics(screen, cols, rows);

            Rect page = DockRect(screen);
            Rect sidebar = screen.Sidebar!.Rect;
            await Assert.That(screen.ShellPageActive).IsTrue();
            await Assert.That(sidebar.Width).IsEqualTo(28);
            await Assert.That(page.X).IsEqualTo(28);
            await Assert.That(page.Width).IsEqualTo(cols - 28);
            await Assert.That(screen.ShellWelcomeMascotRect.Width).IsEqualTo(0);
            await Assert.That(Overlaps(page, sidebar)).IsFalse();
        }

        // 140×40: sidebar 28 + chat 72 + right dock 40; mascot stays in chat.
        {
            const int cols = 140, rows = 40;
            ChatScreen screen = BuildShell(ShellChromeConfig.Default);
            screen.SetMode(ChatScreenMode.Welcome);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            OpenDiagnostics(screen, cols, rows);

            Rect dock = DockRect(screen);
            Rect sidebar = screen.Sidebar!.Rect;
            Rect chat = screen.ShellChatRect;
            Rect mascot = screen.ShellWelcomeMascotRect;
            await Assert.That(screen.ShellPageActive).IsFalse();
            await Assert.That(sidebar.Width).IsEqualTo(28);
            await Assert.That(chat.Width).IsEqualTo(72);
            await Assert.That(dock.Width).IsEqualTo(40);
            await Assert.That(dock.X).IsEqualTo(100);
            await Assert.That(mascot.Width).IsGreaterThan(0);
            AssertInside(mascot, chat);
            await Assert.That(Overlaps(mascot, dock)).IsFalse();
            await Assert.That(Overlaps(mascot, sidebar)).IsFalse();
        }
    }

    [Test]
    public async Task Presets_Top_Rail_Off_DockAndMascotReservation()
    {
        // L2 Top Strip: 1-row strip, no sidebar, dock 36 at 108.
        {
            var config = ShellChromeConfig.Default.WithPreset("top");
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(config);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            Rect header = screen.Header!.Rect;
            await Assert.That(header.Height).IsEqualTo(1);
            await Assert.That(header.Width).IsEqualTo(cols);
            await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(0);
            Rect chat = screen.ShellChatRect;
            Rect mascot = screen.ShellWelcomeMascotRect;
            await Assert.That(chat.Y).IsEqualTo(1);
            AssertInside(mascot, chat);
            await Assert.That(Overlaps(mascot, header)).IsFalse();

            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            Rect chatAfterDock = screen.ShellChatRect;
            Rect mascotAfterDock = screen.ShellWelcomeMascotRect;
            await Assert.That(screen.ShellPageActive).IsFalse();
            await Assert.That(dock.Width).IsEqualTo(36);
            await Assert.That(dock.X).IsEqualTo(cols - 36);
            await Assert.That(chatAfterDock.Width).IsEqualTo(cols - 36);
            AssertInside(mascotAfterDock, chatAfterDock);
            await Assert.That(Overlaps(mascotAfterDock, dock)).IsFalse();
            await Assert.That(Overlaps(mascotAfterDock, header)).IsFalse();
        }

        // L3 Rail: 5-col rail + 67 chat + 36 dock = 108; 5 + 95 + 40 = 140.
        foreach ((int cols, int rows, int expectedChat, int expectedDock) in new[] { (108, 34, 67, 36), (140, 40, 95, 40) })
        {
            var config = ShellChromeConfig.Default.WithPreset("rail");
            ChatScreen screen = BuildShell(config);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(5);
            await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(expectedDock);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(expectedChat);
            Rect mascot = screen.ShellWelcomeMascotRect;
            AssertInside(mascot, screen.ShellChatRect);
            await Assert.That(Overlaps(mascot, dock)).IsFalse();
            await Assert.That(Overlaps(mascot, screen.Sidebar.Rect)).IsFalse();
        }

        // L4 Off: no permanent sidebar; header buttons; dock right.
        {
            var config = ShellChromeConfig.Default.WithPreset("off");
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(config);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(0);
            await Assert.That(screen.Header!.Rect.Height).IsEqualTo(1);
            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(36);
            await Assert.That(Overlaps(screen.ShellWelcomeMascotRect, dock)).IsFalse();
            await Assert.That(Overlaps(screen.ShellWelcomeMascotRect, screen.Header.Rect)).IsFalse();
        }
    }

    [Test]
    public async Task MascotOff_AndHintsOff_AreRespectedInShellChrome()
    {
        const int cols = 108, rows = 34;
        var config = ShellChromeConfig.Default with { ShowHints = false };
        ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace, MascotMode.Off);
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);

        await Assert.That(screen.Mascot).IsNull();
        await Assert.That(screen.Status.FooterMascotEnabled).IsFalse();
        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).DoesNotContain("Ctrl+B");
        await Assert.That(art).DoesNotContain("Ctrl+N");
    }

    [Test]
    public async Task ShellDockHeader_PaintsTitleAndCloseAffordance_HitTestsCloseZone()
    {
        const int cols = 140, rows = 40;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default);
        screen.SetMode(ChatScreenMode.Welcome);
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        OpenDiagnostics(screen, cols, rows);

        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Diagnostics");
        await Assert.That(art).Contains("[x]");

        CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(ChatScreenPanelDock.TryHitDockClose(dock, dock.Rect.Right - 1, dock.Rect.Y)).IsTrue();
        await Assert.That(ChatScreenPanelDock.TryHitDockClose(dock, dock.Rect.X, dock.Rect.Y)).IsFalse();
    }

    [Test]
    public async Task Collapse_RailAndExpand_ChangesSidebarWidthLive()
    {
        const int cols = 108, rows = 34;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default);
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(28);

        screen.SetShellCollapsed(true);
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);

        screen.SetShellCollapsed(false);
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(28);
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Expanded);
    }

    [Test]
    public async Task WelcomeInputCard_AtDockChatWidth_KeepsFullPlaceholder()
    {
        var composer = new ComposerController();
        var card = new Harbor.Tui.CellForge.Welcome.WelcomeInputCard();
        var buffer = TestRender.Buffer(72, 30);
        buffer.FillAll(Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 72, 30), composer);
        await Assert.That(TestRender.Art(buffer)).Contains("Ask anything...");
    }

    [Test]
    public async Task SidebarView_PaintsExpandedRows_AndHitTestsPanelsAndSessions()
    {
        var state = new ShellSidebarState(
            Query: "",
            Sessions:
            [
                new ShellSessionRow("s1", "Fix widget test", "12m", "●", IsActive: true),
                new ShellSessionRow("s2", "Panel layout", "1h"),
            ],
            Panels:
            [
                new ShellPanelRow("diagnostics", "Diagnostics", true),
                new ShellPanelRow("tools", "Tools", false),
                new ShellPanelRow("terminal", "Terminal", false),
                new ShellPanelRow("dev-tools", "Dev Tools", false),
                new ShellPanelRow("bench", "Bench", false),
            ]);
        var rect = new Rect(0, 0, 30, 26);
        var buffer = TestRender.Buffer(30, 26);
        ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, state, ShellHeaderState.Empty, ShellChromeConfig.Default);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("+ New session");
        await Assert.That(art).Contains("Search sessions");
        await Assert.That(art).Contains("Fix widget test");
        await Assert.That(art).Contains("Panel layout");
        await Assert.That(art).Contains("Panels");
        await Assert.That(art).Contains("Diagnostics");
        await Assert.That(art).Contains("open");
        await Assert.That(art).Contains("closed");
        await Assert.That(art).Contains("Ctrl+B");
        await Assert.That(art).DoesNotContain("CONTEXT");
        await Assert.That(art).DoesNotContain("● SESSION");

        ShellSidebarHit newHit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 0);
        await Assert.That(newHit.Zone).IsEqualTo(ShellSidebarZone.NewSession);
        ShellSidebarHit searchHit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 1);
        await Assert.That(searchHit.Zone).IsEqualTo(ShellSidebarZone.Search);
        ShellSidebarHit sessionHit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 4);
        await Assert.That(sessionHit.Zone).IsEqualTo(ShellSidebarZone.Session);
        await Assert.That(sessionHit.Id).IsEqualTo("s1");

        int panelRow = -1;
        for (int row = 0; row < rect.Height; row++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, row);
            if (hit.Zone == ShellSidebarZone.Panel && hit.Id == "diagnostics")
            {
                panelRow = row;
                break;
            }
        }

        await Assert.That(panelRow).IsGreaterThan(0);
    }

    [Test]
    public async Task RailView_PaintsIcons_AndHitTestsEveryAction()
    {
        var state = new ShellSidebarState(ActiveIcon: "sessions")
        {
            Sessions = Array.Empty<ShellSessionRow>(),
            Panels = Array.Empty<ShellPanelRow>(),
        };
        var rect = new Rect(0, 0, 5, 10);
        var buffer = TestRender.Buffer(5, 10);
        ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Rail, state, ShellHeaderState.Empty, ShellChromeConfig.Default);
        string art = TestRender.Art(buffer);
        foreach (string glyph in new[] { "◈", "▤", "+", "⌕", "▣", "⚙" })
        {
            await Assert.That(art).Contains(glyph);
        }

        ShellSidebarHit sessions = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Rail, state, 2, 1);
        await Assert.That(sessions.Zone).IsEqualTo(ShellSidebarZone.SessionsPicker);
        ShellSidebarHit panels = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Rail, state, 2, 4);
        await Assert.That(panels.Zone).IsEqualTo(ShellSidebarZone.Panels);
        ShellSidebarHit settings = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Rail, state, 2, 5);
        await Assert.That(settings.Zone).IsEqualTo(ShellSidebarZone.Settings);
    }

    [Test]
    public async Task TopStrip_PaintsSingleLineWithOverflow_AndHitTests()
    {
        var header = new ShellHeaderState(
            Mode: SidebarMode.Top,
            Title: "Fix widget test",
            Tabs:
            [
                new ShellSessionRow("s1", "Fix widget test", IsActive: true),
                new ShellSessionRow("s2", "Panel layout"),
                new ShellSessionRow("s3", "Provider auth"),
                new ShellSessionRow("s4", "Russian folders"),
                new ShellSessionRow("s5", "Overflow one"),
            ],
            IsCompact: false);
        var rect = new Rect(0, 0, 108, 1);
        var buffer = TestRender.Buffer(108, 1);
        ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Header, ShellSidebarState.Empty, header, ShellChromeConfig.Default.WithPreset("top"));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("HARBOR");
        await Assert.That(art).Contains("+ New");
        await Assert.That(art).Contains("Fix widget test");
        await Assert.That(art).Contains("+1 ▾");

        ShellSidebarHit newHit = ShellSidebarView.HitTestHeader(rect, header, 16, 0);
        await Assert.That(newHit.Zone).IsEqualTo(ShellSidebarZone.NewSession);
    }
}

internal static class ShellChromeConfigTestExtensions
{
    public static ShellChromeConfig WithPreset(this ShellChromeConfig _, string preset) =>
        UiSettings.Default.WithShellPreset(preset).ToShellChrome();
}
