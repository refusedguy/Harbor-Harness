using System.Collections.Immutable;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.Welcome;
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

    private static HarborUiState DiagnosticsState() => new()
    {
        Ui = FrameworkUiState.Empty with {
            PanelOrder = ImmutableArray.Create("diagnostics"),
            PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty
                .SetItem("diagnostics", TuiPanelState.Focused)
        },
    };

    private static void OpenDiagnostics(ChatScreen screen, int cols, int rows)
    {
        var registry = CellForgePanelRegistry.CreateDefault();
        HarborUiState state = DiagnosticsState();
        ChatScreenPanelDock.AttachPanels(screen, registry.Registry, state, null, cols, rows);
        ChatScreenPanelDock.UpdatePanels(screen, registry.Registry, state, null);
        screen.Tree.Solve(cols, rows);
    }

    private static void ClosePanels(ChatScreen screen, int cols, int rows)
    {
        var registry = CellForgePanelRegistry.CreateDefault();
        var state = new HarborUiState();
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
            screen.Shell.SetMode(ChatScreenMode.Welcome);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);

            Rect sidebar = screen.ShellSidebar!.Rect;
            Rect header = screen.Header!.Rect;
            Rect chat = screen.Shell.ChatRect;
            Rect mascot = screen.Shell.WelcomeMascotRect;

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
    public async Task L1_Welcome_HidesLeftSessionsSidebarAndContextUntilFirstPrompt()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        try
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace, MascotMode.Panel);
            screen.Timeline.Welcome.Enabled = true;
            screen.Shell.SetMode(ChatScreenMode.Welcome);
            screen.Shell.SetWelcomeSidebarHidden(true);
            screen.Shell.ApplyLayout(140, 40);
            screen.Tree.Solve(140, 40);

            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(0);
            await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
            await Assert.That(screen.Mascot!.IsVisible).IsFalse();
            await Assert.That(screen.Shell.ChatRect.X).IsEqualTo(0);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(140);

            screen.Timeline.Timeline.Append(new UserBlock("first"));
            screen.Shell.SetMode(ChatScreenMode.Workspace);
            screen.Shell.SetWelcomeSidebarHidden(false);
            screen.Shell.ApplyLayout(140, 40);
            screen.Tree.Solve(140, 40);

            await Assert.That(screen.ShellSidebar.Rect.Width).IsEqualTo(28);
            await Assert.That(screen.Sidebar.IsVisible).IsTrue();
            await Assert.That(screen.Mascot.IsVisible).IsTrue();
            await Assert.That(screen.Shell.ChatRect.X).IsEqualTo(28);
        }
        finally
        {
            MascotModeEnv.SetOverrideForTests(null);
        }
    }

    [Test]
    public async Task L1_PanelPlacement_DefaultRightDock_At80_108_140_ParkedWelcomeNeverOverlaps()
    {
        // Default placement is an explicit right dock at every width: no page
        // promotion and no placement jump when the viewport changes.
        foreach ((int cols, int rows) in new[] { (80, 24), (108, 34), (140, 40) })
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default);
            screen.Shell.SetMode(ChatScreenMode.Welcome);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            OpenDiagnostics(screen, cols, rows);

            CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
            Rect dockRect = dock.Rect;
            Rect sidebar = screen.ShellSidebar!.Rect;
            Rect mascot = screen.Shell.WelcomeMascotRect;
            int sidebarWidth = cols < 100 ? 0 : 28;
            int dockWidth = ShellChromeLayout.ResolveDockWidth(cols);
            await Assert.That(screen.Shell.PageActive).IsFalse();
            await Assert.That(sidebar.Width).IsEqualTo(sidebarWidth);
            await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.RightId);
            await Assert.That(dockRect.Width).IsEqualTo(dockWidth);
            await Assert.That(dockRect.X).IsEqualTo(cols - dockWidth);
            await Assert.That(Overlaps(dockRect, sidebar)).IsFalse();
            await Assert.That(Overlaps(mascot, dockRect)).IsFalse();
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
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            Rect header = screen.Header!.Rect;
            await Assert.That(header.Height).IsEqualTo(1);
            await Assert.That(header.Width).IsEqualTo(cols);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(0);
            Rect chat = screen.Shell.ChatRect;
            Rect mascot = screen.Shell.WelcomeMascotRect;
            await Assert.That(chat.Y).IsEqualTo(1);
            AssertInside(mascot, chat);
            await Assert.That(Overlaps(mascot, header)).IsFalse();

            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            Rect chatAfterDock = screen.Shell.ChatRect;
            Rect mascotAfterDock = screen.Shell.WelcomeMascotRect;
            await Assert.That(screen.Shell.PageActive).IsFalse();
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
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(5);
            await Assert.That(screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(expectedDock);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(expectedChat);
            Rect mascot = screen.Shell.WelcomeMascotRect;
            AssertInside(mascot, screen.Shell.ChatRect);
            await Assert.That(Overlaps(mascot, dock)).IsFalse();
            await Assert.That(Overlaps(mascot, screen.ShellSidebar.Rect)).IsFalse();
        }

        // L4 Off: no permanent sidebar; header buttons; dock right.
        {
            var config = ShellChromeConfig.Default.WithPreset("off");
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(config);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(0);
            await Assert.That(screen.Header!.Rect.Height).IsEqualTo(1);
            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(36);
            await Assert.That(Overlaps(screen.Shell.WelcomeMascotRect, dock)).IsFalse();
            await Assert.That(Overlaps(screen.Shell.WelcomeMascotRect, screen.Header.Rect)).IsFalse();
        }
    }

    [Test]
    public async Task MascotOff_AndHintsOff_AreRespectedInShellChrome()
    {
        const int cols = 108, rows = 34;
        var config = ShellChromeConfig.Default with { ShowHints = false };
        ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace, MascotMode.Off);
        screen.Shell.ApplyLayout(cols, rows);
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
        screen.Shell.SetMode(ChatScreenMode.Welcome);
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        OpenDiagnostics(screen, cols, rows);

        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Diagnostics");
        await Assert.That(art).Contains(CellForgeDockPanel.CloseLabel);

        CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.TryHitClose(dock.Rect.Right - 1, dock.Rect.Y)).IsTrue();
        await Assert.That(dock.TryHitClose(
            dock.Rect.Right - CellForgeDockPanel.CloseLabel.Length, dock.Rect.Y)).IsTrue();
        await Assert.That(dock.TryHitClose(
            dock.Rect.Right - CellForgeDockPanel.CloseLabel.Length - 1, dock.Rect.Y)).IsFalse();
        await Assert.That(dock.TryHitClose(dock.Rect.X, dock.Rect.Y)).IsFalse();
    }

    [Test]
    public async Task Collapse_RailAndExpand_ChangesSidebarWidthLive()
    {
        const int cols = 108, rows = 34;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default);
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(28);

        screen.Shell.SetCollapsed(true);
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.ShellSidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);

        screen.Shell.SetCollapsed(false);
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.ShellSidebar.Rect.Width).IsEqualTo(28);
        await Assert.That(screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Expanded);
    }

    [Test]
    public async Task WelcomeInputCard_AtDockChatWidth_KeepsFullPlaceholder()
    {
        var composer = new ComposerController();
        var card = new Harbor.Tui.CellForge.Welcome.WelcomeInputCard();
        var buffer = TestRender.Buffer(72, 30);
        buffer.FillAll(Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 72, 30), composer, WelcomeInputProjection.Default);
        await Assert.That(TestRender.Art(buffer)).Contains("Ask anything...");
    }

    [Test]
    public async Task SidebarView_PaintsSessionsOnly_AndGivesSessionsTheReclaimedRows()
    {
        var sessions = new List<ShellSessionRow>();
        for (int i = 0; i < 12; i++)
        {
            sessions.Add(new ShellSessionRow($"s{i}", $"Session {i}", "1h", IsActive: i == 0));
        }

        var state = new ShellSidebarState(
            Query: "",
            Sessions: sessions,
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
        await Assert.That(art).Contains("HARBOR");
        await Assert.That(art).Contains("Sessions");
        await Assert.That(art).Contains("+ New session");
        await Assert.That(art).Contains("Search sessions");
        await Assert.That(art).Contains("Session 0");
        await Assert.That(art).Contains("Session 11");
        await Assert.That(art).DoesNotContain("Panels");
        await Assert.That(art).DoesNotContain("Diagnostics");
        await Assert.That(art).DoesNotContain("open");
        await Assert.That(art).DoesNotContain("closed");
        await Assert.That(art).DoesNotContain("Drag border");
        await Assert.That(art).DoesNotContain("Ctrl+B");
        await Assert.That(art).DoesNotContain("CONTEXT");
        await Assert.That(art).DoesNotContain("● SESSION");

        ShellSidebarHit newHit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 1);
        await Assert.That(newHit.Zone).IsEqualTo(ShellSidebarZone.NewSession);
        ShellSidebarHit searchHit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 2);
        await Assert.That(searchHit.Zone).IsEqualTo(ShellSidebarZone.Search);
        ShellSidebarHit sessionHit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 4);
        await Assert.That(sessionHit.Zone).IsEqualTo(ShellSidebarZone.Session);
        await Assert.That(sessionHit.Id).IsEqualTo("s0");
        await Assert.That(ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 0).Zone)
            .IsEqualTo(ShellSidebarZone.None);

        for (int row = 0; row < rect.Height; row++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, row);
            await Assert.That(hit.Zone).IsNotEqualTo(ShellSidebarZone.Panel);
        }
    }

    [Test]
    public async Task ExpandedSidebar_SessionRows_PaintCloseX_AndHitTestCloseZone()
    {
        var state = new ShellSidebarState(
            Sessions:
            [
                new ShellSessionRow("s1", "First session", "1h", IsActive: true, IsOpenTab: true),
                new ShellSessionRow("s2", "Second session", "2h"),
            ]);
        var rect = new Rect(0, 0, 28, 12);
        var buffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellSidebarView.Paint(
            buffer,
            rect,
            ShellSidebarDisplayMode.Expanded,
            state,
            ShellHeaderState.Empty,
            ShellChromeConfig.Default);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("×");
        int closeCol = rect.Right - 2;
        await Assert.That(buffer.Get(closeCol, 4).Rune).IsEqualTo('×');
        ShellSidebarHit closeHit = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Expanded, state, closeCol, 4);
        await Assert.That(closeHit.Zone).IsEqualTo(ShellSidebarZone.SessionClose);
        await Assert.That(closeHit.Id).IsEqualTo("s1");
        ShellSidebarHit rowHit = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Expanded, state, 4, 4);
        await Assert.That(rowHit.Zone).IsEqualTo(ShellSidebarZone.Session);
        await Assert.That(rowHit.Id).IsEqualTo("s1");

        // A session that is not an open tab has no close affordance.
        await Assert.That(buffer.Get(closeCol, 5).Rune).IsEqualTo((int)' ');
        ShellSidebarHit closedRowClose = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Expanded, state, closeCol, 5);
        await Assert.That(closedRowClose.Zone).IsEqualTo(ShellSidebarZone.Session);
        await Assert.That(closedRowClose.Id).IsEqualTo("s2");
    }

    [Test]
    public async Task RailView_PaintsCustomSharpCellIcons_StatesFocusAndHitTargets()
    {
        string[][] icons =
        [
            ["█ █", "█▀█"],
            ["▛▀▜", "▙▄▟"],
            ["▄█▄", "▀█▀"],
            ["▄▀▄", "▀▄█"],
            ["█▐█", "█▐█"],
            ["█▄█", "▀█▀"],
        ];
        ShellSidebarZone[] zones =
        [
            ShellSidebarZone.Brand,
            ShellSidebarZone.SessionsPicker,
            ShellSidebarZone.NewSession,
            ShellSidebarZone.Search,
            ShellSidebarZone.Panels,
            ShellSidebarZone.Settings,
        ];
        string[] ids = ["brand", "sessions", "new", "search", "panels", "settings"];
        var state = new ShellSidebarState(ActiveIcon: "panels")
        {
            Sessions = Array.Empty<ShellSessionRow>(),
            Panels = Array.Empty<ShellPanelRow>(),
        };
        var rect = new Rect(0, 0, ShellChromeConfig.RailWidth, 24);
        var buffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Rail, state, ShellHeaderState.Empty, ShellChromeConfig.Default);
        const int iconX = 1;
        const int centerX = 2;
        const int rowHeight = 3;
        for (int i = 0; i < icons.Length; i++)
        {
            int bandY = rect.Y + (i * rowHeight);
            for (int row = 0; row < 2; row++)
            {
                string line = icons[i][row];
                await Assert.That(line.Length).IsEqualTo(3);
                for (int col = 0; col < line.Length; col++)
                {
                    char glyph = line[col];
                    await Assert.That(UnicodeWidth.Width(glyph.ToString())).IsEqualTo(1);
                    Cell cell = buffer.Get(iconX + col, bandY + row);
                    if (glyph == ' ')
                    {
                        await Assert.That(cell.Rune).IsEqualTo((int)' ');
                    }
                    else
                    {
                        await Assert.That(cell.Rune).IsEqualTo(glyph);
                        await Assert.That(cell.Width).IsEqualTo(Cell.Narrow);
                    }
                }
            }

            Cell border = buffer.Get(rect.Right - 1, bandY);
            await Assert.That(border.Rune).IsEqualTo('│');
            await Assert.That(border.Width).IsEqualTo(Cell.Narrow);

            ShellSidebarHit hit = ShellSidebarView.HitTest(
                rect, ShellSidebarDisplayMode.Rail, state, centerX, bandY);
            await Assert.That(hit.Zone).IsEqualTo(zones[i]);
            await Assert.That(hit.Index).IsEqualTo(i);
            await Assert.That(hit.Id).IsEqualTo(ids[i]);
            await Assert.That(hit.NavIndex).IsEqualTo(i);
            ShellSidebarHit lowerBandHit = ShellSidebarView.HitTest(
                rect, ShellSidebarDisplayMode.Rail, state, iconX, bandY + 2);
            await Assert.That(lowerBandHit.Zone).IsEqualTo(zones[i]);
            ShellSidebarHit leftHit = ShellSidebarView.HitTest(
                rect, ShellSidebarDisplayMode.Rail, state, rect.X, bandY);
            await Assert.That(leftHit.Zone).IsEqualTo(zones[i]);
        }

        // Active icon: accent tile with a sharp left indicator bar.
        int activeY = 4 * rowHeight;
        Cell activeTile = buffer.Get(centerX, activeY + 1);
        await Assert.That(activeTile.Style.Fg).IsEqualTo(ChatPalette.Accent);
        await Assert.That(activeTile.Style.Bg).IsEqualTo(ChatPalette.Surface2);
        await Assert.That((activeTile.Style.Attrs & StyleAttr.Bold) != 0).IsTrue();
        Cell indicator = buffer.Get(0, activeY);
        await Assert.That(indicator.Rune).IsEqualTo((int)'▌');
        await Assert.That(indicator.Style.Fg).IsEqualTo(ChatPalette.Accent);

        Cell inactive = buffer.Get(centerX, rowHeight + 1);
        await Assert.That(inactive.Style.Fg).IsEqualTo(ChatPalette.Text);
        await Assert.That(inactive.Style.Bg).IsEqualTo(ChatPalette.Panel);
        await Assert.That((inactive.Style.Attrs & StyleAttr.Bold) == 0).IsTrue();

        // Keyboard focus accent the border and the selected item tile.
        var focused = state with { IsFocused = true, SelectedIndex = 1 };
        var focusBuffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellSidebarView.Paint(focusBuffer, rect, ShellSidebarDisplayMode.Rail, focused, ShellHeaderState.Empty, ShellChromeConfig.Default);
        Cell focusedBorder = focusBuffer.Get(rect.Right - 1, 1);
        await Assert.That(focusedBorder.Style.Fg).IsEqualTo(ChatPalette.Accent);
        Cell selected = focusBuffer.Get(centerX, rowHeight + 1);
        await Assert.That(selected.Style.Bg).IsEqualTo(ChatPalette.Surface2);

        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, centerX, icons.Length * rowHeight).Zone)
            .IsEqualTo(ShellSidebarZone.None);
        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, rect.Right - 1, 1).Zone)
            .IsEqualTo(ShellSidebarZone.None);
    }

    [Test]
    public async Task SidebarView_FooterHint_IsContextualAndHonorsHintsSetting()
    {
        var state = new ShellSidebarState(Hint: "Drag border · Ctrl+B")
        {
            Sessions = Array.Empty<ShellSessionRow>(),
            Panels = Array.Empty<ShellPanelRow>(),
        };
        var rect = new Rect(0, 0, 46, 26);
        async Task<string> PaintAsync(ShellSidebarState snapshot, ShellChromeConfig config)
        {
            var buffer = TestRender.Buffer(46, 26);
            ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, snapshot, ShellHeaderState.Empty, config);
            return TestRender.Art(buffer);
        }

        string idle = await PaintAsync(state, ShellChromeConfig.Default);
        await Assert.That(idle).DoesNotContain("Drag border");
        await Assert.That(idle).DoesNotContain("Ctrl+B");

        string focused = await PaintAsync(
            state with { IsFocused = true, Hint = "Sidebar: ↑↓ move · Enter open · Esc back" },
            ShellChromeConfig.Default);
        await Assert.That(focused).Contains("Sidebar: ↑↓ move");

        string focusedHintsOff = await PaintAsync(
            state with { IsFocused = true, Hint = "Sidebar: ↑↓ move · Enter open · Esc back" },
            ShellChromeConfig.Default with { ShowHints = false });
        await Assert.That(focusedHintsOff).DoesNotContain("Sidebar: ↑↓ move");
        await Assert.That(focusedHintsOff).DoesNotContain("Ctrl+N");

        string searchFocused = await PaintAsync(
            state with { SearchFocused = true, Hint = "Search sessions: type to filter · Esc clear" },
            ShellChromeConfig.Default);
        await Assert.That(searchFocused).Contains("Search sessions: type to filter");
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

        // Every visible tab carries a close × hit zone.
        bool sawTabClose = false;
        for (int col = rect.X; col < rect.Right; col++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTestHeader(rect, header, col, 0);
            if (hit.Zone == ShellSidebarZone.SessionClose && hit.Id == "s1")
            {
                sawTabClose = true;
                break;
            }
        }

        await Assert.That(sawTabClose).IsTrue();
    }
    [Test]
    public async Task ShellMode_Workspace_PaintsRightContextSidebarStateAndPluginSlots()
    {
        const int cols = 140, rows = 50;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        screen.Sidebar!.State = new SideBarState(
            SessionTitle: "Restore context sidebar",
            SessionId: "session-42",
            Model: "prov/model",
            Agent: "code",
            Directory: "/repo/harbor",
            DirectoryDisplay: "/repo/harbor",
            TokensIn: 1_200,
            TokensOut: 300,
            CostUsd: 0.0123,
            ContextTokens: 2_500,
            ContextWindow: 10_000,
            ModifiedFiles: ["src/App.cs"],
            LspErrors: 1,
            LspWarnings: 2,
            McpServers: [new McpServerStatus("srv", McpServerState.Connected)]);
        screen.Sidebar.Slots =
        [
            new SideBarSlot("PLUGINS", _ => new[] { new SideBarLine("search", "enabled") }),
        ];

        Rect context = screen.Sidebar.Rect;
        Rect left = screen.ShellSidebar!.Rect;
        Rect chat = screen.Shell.ChatRect;
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);
        await Assert.That(context.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(context.X).IsEqualTo(cols - ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(context.Y).IsEqualTo(0);
        await Assert.That(context.Bottom).IsEqualTo(rows);
        await Assert.That(left.Width).IsEqualTo(28);
        await Assert.That(chat.X).IsEqualTo(28);
        await Assert.That(chat.Width).IsEqualTo(cols - 28 - ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(Overlaps(context, left)).IsFalse();
        await Assert.That(Overlaps(context, chat)).IsFalse();

        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        foreach (string expected in new[]
                 {
                     "CONTEXT", "Restore context sidebar", "SESSION", "DIRECTORY", "/repo/harbor",
                     "MODEL", "prov/model", "AGENT", "code", "TOKENS & CACHE", "$0.0123",
                     "ctx 25%", "FILES (1)", "src/App.cs", "LSP", "1 errors", "2 warnings",
                     "MCP", "1 connected", "srv", "PLUGINS", "search", "enabled",
                 })
        {
            await Assert.That(art).Contains(expected);
        }
    }

    [Test]
    public async Task ShellMode_ContextSidebar_ResponsiveBreakpointsAndPresets()
    {
        // Default Left preset: 80×24 and 108×34 hide the expanded context
        // sidebar below the 60-column chat floor; 140×40 shows the expanded
        // 36-column context sidebar (28 + 76 chat + 36).
        foreach ((int cols, int rows, bool visible, int contextWidth, bool collapsed, int chatWidth) in new[]
                 {
                     (80, 24, false, 0, false, 80),
                     (108, 34, false, 0, false, 80),
                     (140, 40, true, ShellChromeConfig.ContextSidebarWidth, false, 76),
                 })
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);

            Rect context = screen.Sidebar!.Rect;
            Rect left = screen.ShellSidebar!.Rect;
            Rect chat = screen.Shell.ChatRect;
            await Assert.That(screen.Sidebar.IsVisible).IsEqualTo(visible);
            await Assert.That(context.Width).IsEqualTo(contextWidth);
            await Assert.That(chat.Width).IsEqualTo(chatWidth);
            if (visible)
            {
                await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(
                    collapsed ? ShellSidebarDisplayMode.ContextRail : ShellSidebarDisplayMode.Context);
                await Assert.That(context.X).IsEqualTo(cols - contextWidth);
                await Assert.That(context.Bottom).IsEqualTo(rows);
                await Assert.That(Overlaps(context, left)).IsFalse();
                await Assert.That(Overlaps(context, chat)).IsFalse();
            }
        }

        // Left rail collapsed (Ctrl+B): 108 - 5 - 36 = 67 chat, so the
        // context sidebar fits beside the rail.
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
            screen.Shell.SetCollapsed(true);
            screen.Shell.ApplyLayout(108, 34);
            screen.Tree.Solve(108, 34);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(ShellChromeConfig.RailWidth);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(67);
            await Assert.That(Overlaps(screen.Sidebar.Rect, screen.ShellSidebar.Rect)).IsFalse();
            await Assert.That(Overlaps(screen.Sidebar.Rect, screen.Shell.ChatRect)).IsFalse();
        }

        // Top/Rail/Off at 108×34 all leave room for the 36-column context
        // sidebar (72 chat with Top/Off, 67 with the 5-col Rail).
        foreach ((string preset, int chatWidth, int contextY) in new[]
                 {
                     ("top", 72, 1),
                     ("rail", 67, 0),
                     ("off", 72, 1),
                 })
        {
            ShellChromeConfig config = ShellChromeConfig.Default.WithPreset(preset);
            ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(108, 34);
            screen.Tree.Solve(108, 34);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.Sidebar.Rect.Y).IsEqualTo(contextY);
            await Assert.That(screen.Sidebar.Rect.Bottom).IsEqualTo(34);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(chatWidth);
            await Assert.That(Overlaps(screen.Sidebar.Rect, screen.Shell.ChatRect)).IsFalse();
            if (screen.Header!.Rect.Height > 0)
            {
                await Assert.That(Overlaps(screen.Sidebar.Rect, screen.Header.Rect)).IsFalse();
            }
        }

        // At 80×24 every preset stays with the context sidebar hidden.
        foreach (string preset in new[] { "top", "rail", "off" })
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset(preset), ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(80, 24);
            screen.Tree.Solve(80, 24);
            await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(0);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(80);
        }
    }

    [Test]
    public async Task ShellMode_ContextSidebar_RightDockHidesAndRestores_PageKeepsWhenRoom()
    {
        // 140×40 L1: right dock opens at 40; context sidebar hides and comes
        // back after the dock closes.
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(140, 40);
            screen.Tree.Solve(140, 40);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            OpenDiagnostics(screen, 140, 40);
            await Assert.That(screen.Shell.PageActive).IsFalse();
            await Assert.That(screen.Sidebar.IsVisible).IsFalse();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(0);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(40);
            await Assert.That(dock.X).IsEqualTo(100);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(72);

            ClosePanels(screen, 140, 40);
            await Assert.That(screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
            await Assert.That(screen.Sidebar.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(76);
        }

        // 108×34 L1 page: left 28 + expanded context 36 would leave 44 chat
        // (< 60), so the page fills the main area without the context sidebar.
        {
            ChatScreen screen = BuildShell(
                ShellChromeConfig.Default with { Panels = ShellPanelsPlacement.Page },
                ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(108, 34);
            screen.Tree.Solve(108, 34);
            OpenDiagnostics(screen, 108, 34);
            await Assert.That(screen.Shell.PageActive).IsTrue();
            await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
            Rect page = DockRect(screen);
            await Assert.That(page.X).IsEqualTo(28);
            await Assert.That(page.Width).IsEqualTo(80);
        }

        // 108×34 Rail with page placement: 5 + 67 page + 36 context fits.
        {
            ShellChromeConfig config = ShellChromeConfig.Default.WithPreset("rail")
                with { Panels = ShellPanelsPlacement.Page };
            ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(108, 34);
            screen.Tree.Solve(108, 34);
            OpenDiagnostics(screen, 108, 34);
            await Assert.That(screen.Shell.PageActive).IsTrue();
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            Rect page = DockRect(screen);
            await Assert.That(page.X).IsEqualTo(ShellChromeConfig.RailWidth);
            await Assert.That(page.Width).IsEqualTo(67);
            await Assert.That(Overlaps(page, screen.Sidebar.Rect)).IsFalse();
        }
    }

    [Test]
    public async Task ShellMode_PanelDock_LeftSidePlacesDockBeforeChat_AndKeepsReservations()
    {
        const int cols = 140, rows = 40;
        ShellChromeConfig config = ShellChromeConfig.Default with { PanelsSide = SidebarSide.Left };
        ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        OpenDiagnostics(screen, cols, rows);

        CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.LeftId);
        await Assert.That(dock.Placement).IsEqualTo(TuiPanelPlacement.Left);
        await Assert.That(dock.Rect.X).IsEqualTo(ShellChromeConfig.DefaultWidth);
        await Assert.That(dock.Rect.Width).IsEqualTo(ShellChromeLayout.ResolveDockWidth(cols));
        Rect chat = screen.Shell.ChatRect;
        await Assert.That(chat.X).IsEqualTo(ShellChromeConfig.DefaultWidth + dock.Rect.Width);
        await Assert.That(chat.Width).IsEqualTo(cols - ShellChromeConfig.DefaultWidth - dock.Rect.Width);
        await Assert.That(Overlaps(dock.Rect, screen.ShellSidebar!.Rect)).IsFalse();
        await Assert.That(Overlaps(dock.Rect, chat)).IsFalse();
        await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
        Rect mascot = screen.Shell.WelcomeMascotRect;
        AssertInside(mascot, chat);
        await Assert.That(Overlaps(mascot, dock.Rect)).IsFalse();
        await Assert.That(Overlaps(mascot, screen.ShellSidebar.Rect)).IsFalse();

        // Right preset with a left dock keeps the dock at the left edge and
        // the sessions sidebar at the right edge.
        ShellChromeConfig rightConfig = ShellChromeConfig.Default.WithPreset("right")
            with { PanelsSide = SidebarSide.Left };
        ChatScreen right = BuildShell(rightConfig, ChatScreenMode.Workspace);
        right.Shell.ApplyLayout(cols, rows);
        right.Tree.Solve(cols, rows);
        OpenDiagnostics(right, cols, rows);
        CellForgeDockPanel rightDock = right.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(rightDock.Rect.X).IsEqualTo(0);
        await Assert.That(rightDock.Rect.Width).IsEqualTo(ShellChromeLayout.ResolveDockWidth(cols));
        await Assert.That(right.Shell.ChatRect.X).IsEqualTo(rightDock.Rect.Width);
        await Assert.That(right.Shell.ChatRect.Width).IsEqualTo(cols - rightDock.Rect.Width - ShellChromeConfig.DefaultWidth);
        await Assert.That(right.ShellSidebar!.Rect.X).IsEqualTo(cols - ShellChromeConfig.DefaultWidth);
    }

    [Test]
    public async Task ShellMode_PanelDock_CustomWidthClampsToResizeRangeAndChatFloor()
    {
        // Explicit width 48 at 140 leaves 64 chat columns beside the 28 sidebar.
        {
            const int cols = 140, rows = 40;
            ShellChromeConfig config = ShellChromeConfig.Default with { PanelWidth = 48 };
            ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            OpenDiagnostics(screen, cols, rows);
            CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
            await Assert.That(dock.Rect.Width).IsEqualTo(48);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(cols - ShellChromeConfig.DefaultWidth - 48);
        }

        // At 108 the same 48 would leave 32 chat columns, so the dock clamps
        // to 40 and keeps the 40-column chat floor.
        {
            const int cols = 108, rows = 34;
            ShellChromeConfig config = ShellChromeConfig.Default with { PanelWidth = 48 };
            ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            OpenDiagnostics(screen, cols, rows);
            CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
            await Assert.That(dock.Rect.Width).IsEqualTo(40);
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(ShellChromeConfig.MinChatColumns);
        }

        // Out-of-range explicit widths clamp to the 22..80 range.
        await Assert.That(ShellChromeLayout.ResolvePanelDockWidth(ShellChromeConfig.Default with { PanelWidth = 5 }, 140))
            .IsEqualTo(ShellChromeConfig.MinPanelWidth);
        await Assert.That(ShellChromeLayout.ResolvePanelDockColumns(
                ShellChromeConfig.Default with { PanelWidth = 200 }, 200, false))
            .IsEqualTo(ShellChromeConfig.MaxPanelWidth);
    }

    [Test]
    public async Task ShellMode_ContextSidebar_CollapsesToCompactRail_AndHonorsConfiguredWidth()
    {
        const int cols = 140, rows = 40;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
        screen.Shell.SetConfig(ShellChromeConfig.Default with { ContextCollapsed = true });
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);

        Rect rail = screen.Sidebar!.Rect;
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
        await Assert.That(rail.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(rail.X).IsEqualTo(cols - ShellChromeConfig.ContextRailWidth);
        await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(cols - 28 - ShellChromeConfig.ContextRailWidth);
        await Assert.That(SideBarPanel.TryHitContextRailExpandHandle(rail, rail.X + 1, rail.Y)).IsTrue();
        await Assert.That(SideBarPanel.TryHitContextRailExpandHandle(rail, rail.X - 1, rail.Y)).IsFalse();
        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("CTX");
        await Assert.That(art).Contains("‹");

        // Collapsed rail at 108 with Left expanded still fits (28 + 75 chat + 5).
        screen.Shell.ApplyLayout(108, 34);
        screen.Tree.Solve(108, 34);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(75);

        // Collapsed rail is discoverable even on 80×24 (compact header row + 75 chat).
        screen.Shell.ApplyLayout(80, 24);
        screen.Tree.Solve(80, 24);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(screen.Sidebar.Rect.Y).IsEqualTo(1);
        await Assert.That(screen.Sidebar.Rect.Bottom).IsEqualTo(24);
        await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(75);

        // Configured expanded width (22..40) is honored and clamps to the range.
        screen.Shell.SetConfig(ShellChromeConfig.Default with { ContextCollapsed = false, ContextWidth = 24 });
        screen.Shell.ApplyLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(24);
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);
        await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(cols - 28 - 24);

        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(140, 40, 28, 36, collapsed: false)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(108, 34, 28, 36, collapsed: false)).IsFalse();
        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(108, 34, 5, 36, collapsed: false)).IsTrue();
        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(80, 24, 0, 36, collapsed: false)).IsFalse();
        await Assert.That(ShellChromeLayout.ShouldShowContextSidebar(80, 24, 0, 36, collapsed: true)).IsTrue();

        // 108×34 with an expanded sidebar stays hidden to keep the 60-column
        // chat floor; 80×24 stays hidden as well.
        ShellChromeConfig config = ShellChromeConfig.Default;
        ShellContextSidebarLayout at108 = ShellChromeLayout.ResolveContextSidebar(config, 108, 34, 28);
        await Assert.That(at108.Visible).IsFalse();
        ShellContextSidebarLayout at80 = ShellChromeLayout.ResolveContextSidebar(config, 80, 24, 0);
        await Assert.That(at80.Visible).IsFalse();
        ShellContextSidebarLayout at140 = ShellChromeLayout.ResolveContextSidebar(config, 140, 40, 28);
        await Assert.That(at140.Visible).IsTrue();
        await Assert.That(at140.Collapsed).IsFalse();
        await Assert.That(at140.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
    }

    [Test]
    public async Task ShellMode_PanelPlacementMatrix_ExplicitStable_At80_108_140()
    {
        foreach ((int cols, int rows) in new[] { (80, 24), (108, 34), (140, 40) })
        {
            foreach (string preset in new[] { "left", "top", "rail", "off" })
            {
                foreach (ShellPanelsPlacement placement in new[]
                         {
                             ShellPanelsPlacement.Auto,
                             ShellPanelsPlacement.Dock,
                             ShellPanelsPlacement.Page,
                         })
                {
                    ShellChromeConfig config = ShellChromeConfig.Default.WithPreset(preset) with { Panels = placement };
                    ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
                    screen.Shell.ApplyLayout(cols, rows);
                    screen.Tree.Solve(cols, rows);
                    OpenDiagnostics(screen, cols, rows);

                    // Explicit placement is stable across widths; legacy Auto
                    // resolves to Dock and never switches to Page on resize.
                    bool expectsPage = placement == ShellPanelsPlacement.Page;
                    string label = $"{preset}/{placement}/{cols}x{rows}";
                    await Assert.That(screen.Shell.PageActive).IsEqualTo(expectsPage).Because(label);
                    Rect panel = DockRect(screen);
                    await Assert.That(panel.Width).IsGreaterThan(0).Because(label);
                    if (expectsPage)
                    {
                        int sidebarWidth = cols < 100 ? 0 : preset == "left" ? 28 : preset == "rail" ? 5 : 0;
                        ShellContextSidebarLayout context = ShellChromeLayout.ResolveContextSidebar(
                            config, cols, rows, sidebarWidth);
                        await Assert.That(panel.X).IsEqualTo(sidebarWidth).Because(label);
                        await Assert.That(panel.Width).IsEqualTo(cols - sidebarWidth - context.Width).Because(label);
                        await Assert.That(screen.Sidebar!.IsVisible).IsEqualTo(context.Visible).Because(label);
                    }
                    else
                    {
                        int dockWidth = ShellChromeLayout.ResolveDockWidth(cols);
                        CellForgeDockPanel dock = screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
                        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.RightId).Because(label);
                        await Assert.That(panel.Width).IsEqualTo(dockWidth).Because(label);
                        await Assert.That(panel.X).IsEqualTo(cols - dockWidth).Because(label);
                        await Assert.That(screen.Sidebar!.IsVisible).IsFalse().Because(label);
                    }
                }
            }
        }
    }

    [Test]
    public async Task ShellMode_RightPreset_DocksSidebarRight_SwapsLive_AndKeepsMascotReservation()
    {
        // Right preset at 140×40: chat 76 + context 36 + right shell sidebar 28.
        {
            const int cols = 140, rows = 40;
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset("right"), ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            Rect shell = screen.ShellSidebar!.Rect;
            Rect context = screen.Sidebar!.Rect;
            Rect chat = screen.Shell.ChatRect;
            await Assert.That(screen.Shell.SidebarSide).IsEqualTo(SidebarSide.Right);
            await Assert.That(shell.X).IsEqualTo(cols - ShellChromeConfig.DefaultWidth);
            await Assert.That(shell.Width).IsEqualTo(ShellChromeConfig.DefaultWidth);
            await Assert.That(screen.Sidebar.IsVisible).IsTrue();
            await Assert.That(context.X).IsEqualTo(cols - ShellChromeConfig.DefaultWidth - ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(chat.Width).IsEqualTo(76);
            await Assert.That(Overlaps(shell, chat)).IsFalse();
            await Assert.That(Overlaps(context, chat)).IsFalse();
            await Assert.That(Overlaps(shell, context)).IsFalse();

            var buffer = TestRender.Buffer(cols, rows);
            screen.Tree.PaintAll(buffer);
            await Assert.That(buffer.Get(shell.X, 4).Rune).IsEqualTo('│');

            screen.Shell.SetSidebarSide(SidebarSide.Left);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.Shell.SidebarSide).IsEqualTo(SidebarSide.Left);
            await Assert.That(screen.ShellSidebar.Rect.X).IsEqualTo(0);
            await Assert.That(screen.Sidebar.Rect.X).IsEqualTo(cols - ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.Shell.ChatRect.X).IsEqualTo(ShellChromeConfig.DefaultWidth);
        }

        // Right preset at 108×34: shell sidebar on right; context hides below
        // the 60-column chat floor like Left.
        {
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset("right"), ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.ShellSidebar!.Rect.X).IsEqualTo(cols - 28);
            await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
            await Assert.That(screen.Shell.ChatRect.Width).IsEqualTo(80);
        }

        // Right preset at 80×24 folds into the header like Left.
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset("right"), ChatScreenMode.Workspace);
            screen.Shell.ApplyLayout(80, 24);
            screen.Tree.Solve(80, 24);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(0);
            await Assert.That(screen.Header!.Rect.Width).IsEqualTo(80);
            await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
        }
    }

    [Test]
    public async Task ShellMode_Mascot_DocksInExpandedContextSidebar_AndFallsBackToFooter()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        try
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace, MascotMode.Panel);
            screen.Shell.ApplyLayout(140, 40);
            screen.Tree.Solve(140, 40);
            screen.Shell.SyncMascotFooter(welcomeActive: false);

            await Assert.That(screen.Mascot).IsNotNull();
            MascotPanel mascot = screen.Mascot!;
            Rect context = screen.Sidebar!.Rect;
            Rect mascotRect = mascot.Rect;
            await Assert.That(context.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(mascot.IsVisible).IsTrue();
            await Assert.That(mascotRect.X).IsEqualTo(context.X);
            await Assert.That(mascotRect.Width).IsEqualTo(context.Width);
            await Assert.That(mascotRect.Bottom).IsEqualTo(40);
            await Assert.That(mascotRect.Height).IsEqualTo(SideBarLayout.MascotDockRows);
            await Assert.That(Overlaps(mascotRect, screen.Shell.ChatRect)).IsFalse();
            await Assert.That(Overlaps(mascotRect, screen.ShellSidebar!.Rect)).IsFalse();
            await Assert.That(screen.Status.FooterMascotEnabled).IsFalse();
            await Assert.That(mascot.CollapseWithSidebar).IsTrue();

            // Expanded context hidden at 108 L1: mascot hides, footer fallback on.
            screen.Shell.ApplyLayout(108, 34);
            screen.Tree.Solve(108, 34);
            screen.Shell.SyncMascotFooter(welcomeActive: false);
            await Assert.That(screen.Sidebar.IsVisible).IsFalse();
            await Assert.That(mascot.IsVisible).IsFalse();
            await Assert.That(screen.Status.FooterMascotEnabled).IsTrue();

            // Collapsed rail is visible but the full mascot dock is parked.
            screen.Shell.SetConfig(ShellChromeConfig.Default with { ContextCollapsed = true });
            screen.Shell.ApplyLayout(140, 40);
            screen.Tree.Solve(140, 40);
            screen.Shell.SyncMascotFooter(welcomeActive: false);
            await Assert.That(screen.Sidebar.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
            await Assert.That(mascot.IsVisible).IsFalse();
            await Assert.That(screen.Status.FooterMascotEnabled).IsTrue();

            // Auto resolves to 3D/panel in the default environment and is not
            // forced off; explicit off removes the panel and footer glyph.
            MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
            ChatScreen auto = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace, MascotMode.Auto);
            await Assert.That(auto.Mascot).IsNotNull();
            ChatScreen off = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace, MascotMode.Off);
            await Assert.That(off.Mascot).IsNull();
            await Assert.That(off.Status.FooterMascotEnabled).IsFalse();
        }
        finally
        {
            MascotModeEnv.SetOverrideForTests(null);
        }
    }
}

internal static class ShellChromeConfigTestExtensions
{
    public static ShellChromeConfig WithPreset(this ShellChromeConfig _, string preset) =>
        UiSettings.Default.WithShellPreset(preset).ToShellChrome();
}
