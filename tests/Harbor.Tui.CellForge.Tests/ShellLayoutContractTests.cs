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

    private static void ClosePanels(ChatScreen screen, int cols, int rows)
    {
        var registry = CellForgePanelRegistry.CreateDefault();
        var state = new UiState();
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

            Rect sidebar = screen.ShellSidebar!.Rect;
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
            Rect sidebar = screen.ShellSidebar!.Rect;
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
            Rect sidebar = screen.ShellSidebar!.Rect;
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
            Rect sidebar = screen.ShellSidebar!.Rect;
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
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(0);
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
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(5);
            await Assert.That(screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
            OpenDiagnostics(screen, cols, rows);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(expectedDock);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(expectedChat);
            Rect mascot = screen.ShellWelcomeMascotRect;
            AssertInside(mascot, screen.ShellChatRect);
            await Assert.That(Overlaps(mascot, dock)).IsFalse();
            await Assert.That(Overlaps(mascot, screen.ShellSidebar.Rect)).IsFalse();
        }

        // L4 Off: no permanent sidebar; header buttons; dock right.
        {
            var config = ShellChromeConfig.Default.WithPreset("off");
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(config);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(0);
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
        await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(28);

        screen.SetShellCollapsed(true);
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.ShellSidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);

        screen.SetShellCollapsed(false);
        screen.ApplyShellLayout(cols, rows);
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
        card.Paint(buffer, new Rect(0, 0, 72, 30), composer);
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
        await Assert.That(art).Contains("SESSIONS");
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
    public async Task RailView_PaintsCenteredSingleCellIcons_AndHitTestsEveryAction()
    {
        string[] glyphs = ["⌂", "≣", "+", "⌕", "⊞", "⚙"];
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
        var rect = new Rect(0, 0, ShellChromeConfig.RailWidth, 10);
        var buffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Rail, state, ShellHeaderState.Empty, ShellChromeConfig.Default);
        string art = TestRender.Art(buffer);
        int centerX = (rect.Width - 1) / 2;
        for (int i = 0; i < glyphs.Length; i++)
        {
            string glyph = glyphs[i];
            int y = rect.Y + i;
            await Assert.That(art).Contains(glyph);
            await Assert.That(glyph.Length).IsEqualTo(1);
            await Assert.That(UnicodeWidth.Width(glyph)).IsEqualTo(1);

            Cell cell = buffer.Get(centerX, y);
            await Assert.That(cell.Rune).IsEqualTo(glyph[0]);
            await Assert.That(cell.Width).IsEqualTo(Cell.Narrow);

            for (int x = rect.X; x < rect.Right - 1; x++)
            {
                if (x != centerX)
                {
                    await Assert.That(buffer.Get(x, y).Rune).IsEqualTo((int)' ');
                }
            }

            Cell border = buffer.Get(rect.Right - 1, y);
            await Assert.That(border.Rune).IsEqualTo('│');
            await Assert.That(border.Width).IsEqualTo(Cell.Narrow);

            ShellSidebarHit hit = ShellSidebarView.HitTest(
                rect, ShellSidebarDisplayMode.Rail, state, centerX, y);
            await Assert.That(hit.Zone).IsEqualTo(zones[i]);
            await Assert.That(hit.Index).IsEqualTo(i);
            await Assert.That(hit.Id).IsEqualTo(ids[i]);
            await Assert.That(hit.NavIndex).IsEqualTo(i);
            ShellSidebarHit leftHit = ShellSidebarView.HitTest(
                rect, ShellSidebarDisplayMode.Rail, state, rect.X, y);
            await Assert.That(leftHit.Zone).IsEqualTo(zones[i]);
        }

        Cell active = buffer.Get(centerX, 4);
        await Assert.That(active.Style.Fg).IsEqualTo(ChatPalette.Accent);
        await Assert.That((active.Style.Attrs & StyleAttr.Bold) != 0).IsTrue();
        Cell inactive = buffer.Get(centerX, 1);
        await Assert.That(inactive.Style.Fg).IsEqualTo(ChatPalette.Text);
        await Assert.That((inactive.Style.Attrs & StyleAttr.Bold) == 0).IsTrue();
        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, centerX, glyphs.Length).Zone)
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
    }
    [Test]
    public async Task ShellMode_Workspace_PaintsRightContextSidebarStateAndPluginSlots()
    {
        const int cols = 140, rows = 50;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
        screen.ApplyShellLayout(cols, rows);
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
        Rect chat = screen.ShellChatRect;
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
        // Default Left preset: 80×24 hides the context sidebar; 108×34 falls
        // back to the compact rail (28 + 75 chat + 5 rail); 140×40 shows the
        // expanded 36-column context sidebar (28 + 76 chat + 36).
        foreach ((int cols, int rows, bool visible, int contextWidth, bool collapsed, int chatWidth) in new[]
                 {
                     (80, 24, false, 0, false, 80),
                     (108, 34, true, ShellChromeConfig.ContextRailWidth, true, 75),
                     (140, 40, true, ShellChromeConfig.ContextSidebarWidth, false, 76),
                 })
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);

            Rect context = screen.Sidebar!.Rect;
            Rect left = screen.ShellSidebar!.Rect;
            Rect chat = screen.ShellChatRect;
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
            screen.SetShellCollapsed(true);
            screen.ApplyShellLayout(108, 34);
            screen.Tree.Solve(108, 34);
            await Assert.That(screen.ShellSidebar!.Rect.Width).IsEqualTo(ShellChromeConfig.RailWidth);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(67);
            await Assert.That(Overlaps(screen.Sidebar.Rect, screen.ShellSidebar.Rect)).IsFalse();
            await Assert.That(Overlaps(screen.Sidebar.Rect, screen.ShellChatRect)).IsFalse();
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
            screen.ApplyShellLayout(108, 34);
            screen.Tree.Solve(108, 34);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.Sidebar.Rect.Y).IsEqualTo(contextY);
            await Assert.That(screen.Sidebar.Rect.Bottom).IsEqualTo(34);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(chatWidth);
            await Assert.That(Overlaps(screen.Sidebar.Rect, screen.ShellChatRect)).IsFalse();
            if (screen.Header!.Rect.Height > 0)
            {
                await Assert.That(Overlaps(screen.Sidebar.Rect, screen.Header.Rect)).IsFalse();
            }
        }

        // At 80×24 every preset stays with the context sidebar hidden.
        foreach (string preset in new[] { "top", "rail", "off" })
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset(preset), ChatScreenMode.Workspace);
            screen.ApplyShellLayout(80, 24);
            screen.Tree.Solve(80, 24);
            await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(0);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(80);
        }
    }

    [Test]
    public async Task ShellMode_ContextSidebar_RightDockHidesAndRestores_PageKeepsWhenRoom()
    {
        // 140×40 L1: right dock opens at 40; context sidebar hides and comes
        // back after the dock closes.
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
            screen.ApplyShellLayout(140, 40);
            screen.Tree.Solve(140, 40);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            OpenDiagnostics(screen, 140, 40);
            await Assert.That(screen.ShellPageActive).IsFalse();
            await Assert.That(screen.Sidebar.IsVisible).IsFalse();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(0);
            Rect dock = DockRect(screen);
            await Assert.That(dock.Width).IsEqualTo(40);
            await Assert.That(dock.X).IsEqualTo(100);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(72);

            ClosePanels(screen, 140, 40);
            await Assert.That(screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
            await Assert.That(screen.Sidebar.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(76);
        }

        // 108×34 L1 page: left 28 + expanded context 36 would leave 44 chat
        // (< 60), so the context sidebar falls back to its 5-column rail and
        // the page keeps 75 columns.
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
            screen.ApplyShellLayout(108, 34);
            screen.Tree.Solve(108, 34);
            OpenDiagnostics(screen, 108, 34);
            await Assert.That(screen.ShellPageActive).IsTrue();
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
            Rect page = DockRect(screen);
            await Assert.That(page.X).IsEqualTo(28);
            await Assert.That(page.Width).IsEqualTo(75);
        }

        // 108×34 Rail with page placement: 5 + 67 page + 36 context fits.
        {
            ShellChromeConfig config = ShellChromeConfig.Default.WithPreset("rail")
                with { Panels = ShellPanelsPlacement.Page };
            ChatScreen screen = BuildShell(config, ChatScreenMode.Workspace);
            screen.ApplyShellLayout(108, 34);
            screen.Tree.Solve(108, 34);
            OpenDiagnostics(screen, 108, 34);
            await Assert.That(screen.ShellPageActive).IsTrue();
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            Rect page = DockRect(screen);
            await Assert.That(page.X).IsEqualTo(ShellChromeConfig.RailWidth);
            await Assert.That(page.Width).IsEqualTo(67);
            await Assert.That(Overlaps(page, screen.Sidebar.Rect)).IsFalse();
        }
    }

    [Test]
    public async Task ShellMode_ContextSidebar_CollapsesToCompactRail_AndHonorsConfiguredWidth()
    {
        const int cols = 140, rows = 40;
        ChatScreen screen = BuildShell(ShellChromeConfig.Default, ChatScreenMode.Workspace);
        screen.SetShellConfig(ShellChromeConfig.Default with { ContextCollapsed = true });
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);

        Rect rail = screen.Sidebar!.Rect;
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
        await Assert.That(rail.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(rail.X).IsEqualTo(cols - ShellChromeConfig.ContextRailWidth);
        await Assert.That(screen.ShellChatRect.Width).IsEqualTo(cols - 28 - ShellChromeConfig.ContextRailWidth);
        await Assert.That(SideBarPanel.TryHitContextRailExpandHandle(rail, rail.X + 1, rail.Y)).IsTrue();
        await Assert.That(SideBarPanel.TryHitContextRailExpandHandle(rail, rail.X - 1, rail.Y)).IsFalse();
        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("CTX");
        await Assert.That(art).Contains("‹");

        // Collapsed rail at 108 with Left expanded still fits (28 + 75 chat + 5).
        screen.ApplyShellLayout(108, 34);
        screen.Tree.Solve(108, 34);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(screen.ShellChatRect.Width).IsEqualTo(75);

        // Collapsed rail is discoverable even on 80×24 (compact header row + 75 chat).
        screen.ApplyShellLayout(80, 24);
        screen.Tree.Solve(80, 24);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(screen.Sidebar.Rect.Y).IsEqualTo(1);
        await Assert.That(screen.Sidebar.Rect.Bottom).IsEqualTo(24);
        await Assert.That(screen.ShellChatRect.Width).IsEqualTo(75);

        // Configured expanded width (22..40) is honored and clamps to the range.
        screen.SetShellConfig(ShellChromeConfig.Default with { ContextCollapsed = false, ContextWidth = 24 });
        screen.ApplyShellLayout(cols, rows);
        screen.Tree.Solve(cols, rows);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(24);
        await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);
        await Assert.That(screen.ShellChatRect.Width).IsEqualTo(cols - 28 - 24);

        await Assert.That(ShellChromeConfig.ShouldShowContextSidebar(140, 40, 28, 36, collapsed: false)).IsTrue();
        await Assert.That(ShellChromeConfig.ShouldShowContextSidebar(108, 34, 28, 36, collapsed: false)).IsFalse();
        await Assert.That(ShellChromeConfig.ShouldShowContextSidebar(108, 34, 5, 36, collapsed: false)).IsTrue();
        await Assert.That(ShellChromeConfig.ShouldShowContextSidebar(80, 24, 0, 36, collapsed: false)).IsFalse();
        await Assert.That(ShellChromeConfig.ShouldShowContextSidebar(80, 24, 0, 36, collapsed: true)).IsTrue();

        // 108×34 with an expanded sidebar auto-falls back to the compact rail
        // while preserving the 60-column chat floor; 80×24 stays hidden.
        ShellChromeConfig config = ShellChromeConfig.Default;
        ShellContextSidebarLayout at108 = config.ResolveContextSidebar(108, 34, 28);
        await Assert.That(at108.Visible).IsTrue();
        await Assert.That(at108.Collapsed).IsTrue();
        await Assert.That(at108.AutoCollapsed).IsTrue();
        await Assert.That(at108.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        ShellContextSidebarLayout at80 = config.ResolveContextSidebar(80, 24, 0);
        await Assert.That(at80.Visible).IsFalse();
        ShellContextSidebarLayout at140 = config.ResolveContextSidebar(140, 40, 28);
        await Assert.That(at140.Visible).IsTrue();
        await Assert.That(at140.AutoCollapsed).IsFalse();
        await Assert.That(at140.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
    }

    [Test]
    public async Task ShellMode_PanelPlacementMatrix_AutoDockPage_At80_108_140()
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
                    screen.ApplyShellLayout(cols, rows);
                    screen.Tree.Solve(cols, rows);
                    OpenDiagnostics(screen, cols, rows);

                    bool expectsPage = cols < 100
                        || placement == ShellPanelsPlacement.Page
                        || (placement == ShellPanelsPlacement.Auto && preset == "left" && cols < 140);
                    string label = $"{preset}/{placement}/{cols}x{rows}";
                    await Assert.That(screen.ShellPageActive).IsEqualTo(expectsPage).Because(label);
                    Rect panel = DockRect(screen);
                    await Assert.That(panel.Width).IsGreaterThan(0).Because(label);
                    if (expectsPage)
                    {
                        int sidebarWidth = cols < 100 ? 0 : preset == "left" ? 28 : preset == "rail" ? 5 : 0;
                        ShellContextSidebarLayout context = config.ResolveContextSidebar(cols, rows, sidebarWidth);
                        await Assert.That(panel.X).IsEqualTo(sidebarWidth).Because(label);
                        await Assert.That(panel.Width).IsEqualTo(cols - sidebarWidth - context.Width).Because(label);
                        await Assert.That(screen.Sidebar!.IsVisible).IsEqualTo(context.Visible).Because(label);
                    }
                    else
                    {
                        int dockWidth = ShellChromeConfig.ResolveDockWidth(cols);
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
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            Rect shell = screen.ShellSidebar!.Rect;
            Rect context = screen.Sidebar!.Rect;
            Rect chat = screen.ShellChatRect;
            await Assert.That(screen.SidebarSide).IsEqualTo(SidebarSide.Right);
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

            screen.SetSidebarSide(SidebarSide.Left);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.SidebarSide).IsEqualTo(SidebarSide.Left);
            await Assert.That(screen.ShellSidebar.Rect.X).IsEqualTo(0);
            await Assert.That(screen.Sidebar.Rect.X).IsEqualTo(cols - ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(screen.ShellChatRect.X).IsEqualTo(ShellChromeConfig.DefaultWidth);
        }

        // Right preset at 108×34: context auto-rail, shell sidebar on right.
        {
            const int cols = 108, rows = 34;
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset("right"), ChatScreenMode.Workspace);
            screen.ApplyShellLayout(cols, rows);
            screen.Tree.Solve(cols, rows);
            await Assert.That(screen.ShellSidebar!.Rect.X).IsEqualTo(cols - 28);
            await Assert.That(screen.Sidebar!.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
            await Assert.That(screen.ShellChatRect.Width).IsEqualTo(75);
        }

        // Right preset at 80×24 folds into the header like Left.
        {
            ChatScreen screen = BuildShell(ShellChromeConfig.Default.WithPreset("right"), ChatScreenMode.Workspace);
            screen.ApplyShellLayout(80, 24);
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
            screen.ApplyShellLayout(140, 40);
            screen.Tree.Solve(140, 40);
            screen.SyncMascotFooter(welcomeActive: false);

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
            await Assert.That(Overlaps(mascotRect, screen.ShellChatRect)).IsFalse();
            await Assert.That(Overlaps(mascotRect, screen.ShellSidebar!.Rect)).IsFalse();
            await Assert.That(screen.Status.FooterMascotEnabled).IsFalse();
            await Assert.That(mascot.CollapseWithSidebar).IsTrue();

            // Expanded context auto-falls back to the rail at 108 L1: the
            // mascot dock hides, the footer fallback turns on, and the rail
            // stays reachable.
            screen.ApplyShellLayout(108, 34);
            screen.Tree.Solve(108, 34);
            screen.SyncMascotFooter(welcomeActive: false);
            await Assert.That(screen.Sidebar.IsVisible).IsTrue();
            await Assert.That(screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
            await Assert.That(screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
            await Assert.That(mascot.IsVisible).IsFalse();
            await Assert.That(screen.Status.FooterMascotEnabled).IsTrue();

            // Collapsed rail is visible but the full mascot dock is parked.
            screen.SetShellConfig(ShellChromeConfig.Default with { ContextCollapsed = true });
            screen.ApplyShellLayout(140, 40);
            screen.Tree.Solve(140, 40);
            screen.SyncMascotFooter(welcomeActive: false);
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
