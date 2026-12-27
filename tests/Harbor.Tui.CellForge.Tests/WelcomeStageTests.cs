using System.Text;
using CSharpFunctionalExtensions;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.Settings;

using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Brand v3 welcome stage: stylized wordmark, selectable backdrop and art
/// style, seamless sidebar surface, and the dark beveled speech card.
/// </summary>
[NotInParallel]
public sealed class WelcomeStageTests
{
    private static readonly PackedColor CardSurface = PackedColor.Rgb(0x0B, 0x10, 0x18);
    private static readonly PackedColor TextBright = PackedColor.Rgb(0xF8, 0xFA, 0xFC);
    private static readonly PackedColor AccentGold = PackedColor.Rgb(0xFB, 0xBF, 0x24);
    private static readonly PackedColor AccentCoral = PackedColor.Rgb(0xFB, 0x71, 0x85);
    private static readonly PackedColor AccentCyan = PackedColor.Rgb(0x38, 0xBD, 0xF8);

    [After(Test)]
    public void RestoreGlobals()
    {
        MotionPreference.SetOverrideForTests(null);
        MascotModeEnv.SetOverrideForTests(null);
        MascotCandidateEnv.SetOverrideForTests(null);
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private static WelcomeSplashPanel NewWelcomePanel(
        WelcomeBackdropMode backdrop,
        MascotArtStyle style,
        long nowMs,
        bool reducedMotion = false,
        MascotPack? pack = null)
    {
        MotionPreference.SetOverrideForTests(reducedMotion);
        return new WelcomeSplashPanel
        {
            Enabled = true,
            Pack = pack ?? MascotPack.BuiltIn,
            Quips = MascotQuips.Disabled,
            ArtStyle = style,
            Backdrop = backdrop,
            ColorModeOverride = MascotColorMode.TrueColor,
            WindowFocused = true,
            NowMs = nowMs,
        };
    }

    private static ScreenBuffer RenderWelcome(WelcomeBackdropMode backdrop, long nowMs)
    {
        WelcomeSplashPanel panel = NewWelcomePanel(backdrop, MascotArtStyle.BalatroArcade, nowMs);
        var buffer = TestRender.Buffer(140, 36);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        return buffer;
    }

    private static (ChatScreen Screen, MascotPanel Panel, ScreenBuffer Buffer) BuildPanelScreen()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        ChatScreen screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: false,
            mascotMode: MascotMode.Panel,
            timeProvider: new ManualTimeProvider(),
            enableEntranceFx: false,
            fixedTick: 0);
        screen.Composer.ShowChrome = true;
        screen.Status.ShowChrome = true;
        MascotPanel panel = screen.Mascot ?? throw new InvalidOperationException("missing mascot panel");
        panel.Pack = MascotPack.ForCandidate(MascotCandidateId.Portopus);
        panel.Candidate = MascotCandidateId.Portopus;
        panel.ColorModeOverride = MascotColorMode.TrueColor;
        panel.NowMs = 1000;
        panel.WindowFocused = true;
        panel.ShowQuipBubble = true;
        screen.Tree.Solve(140, 40);
        return (screen, panel, TestRender.Buffer(140, 40));
    }

    [Test]
    public async Task WelcomeHeader_IsStylizedGradientWordmark_AndFitsTimeline()
    {
        WelcomeSplashPanel panel = NewWelcomePanel(
            WelcomeBackdropMode.Waves,
            MascotArtStyle.HarborCel,
            1000,
            pack: MascotPack.BuiltIn);
        var area = new Rect(0, 0, 140, 36);
        var buffer = TestRender.Buffer(area.Width, area.Height);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        panel.Paint(buffer, area, empty: true);

        await Assert.That(panel.Visible).IsTrue();
        await Assert.That(panel.HeaderRect.Height).IsEqualTo(5);
        await Assert.That(panel.HeaderRect.Width).IsGreaterThanOrEqualTo(40);
        await Assert.That(panel.HeaderRect.X >= area.X && panel.HeaderRect.Right <= area.Right).IsTrue();
        await Assert.That(panel.HeaderRect.Y >= area.Y && panel.HeaderRect.Bottom <= area.Bottom).IsTrue();

        bool stylized = false;
        int cool = 0;
        int warm = 0;
        for (int y = panel.HeaderRect.Y; y < panel.HeaderRect.Bottom; y++)
        {
            for (int x = panel.HeaderRect.X; x < panel.HeaderRect.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == ' ' || cell.Width == Cell.WSkip)
                {
                    continue;
                }

                stylized |= cell.Rune == '▛' || cell.Rune == '▜' || cell.Rune == '▐'
                    || cell.Rune == '▌' || cell.Rune == '▀' || cell.Rune == '▘' || cell.Rune == '▝';
                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                if (!fg.IsRgb)
                {
                    continue;
                }

                (byte r, byte g, byte b) = fg.RgbChannels;
                if (b > r + 20)
                {
                    cool++;
                }
                else if (r > b + 20)
                {
                    warm++;
                }
            }
        }

        await Assert.That(stylized).IsTrue();
        await Assert.That(cool).IsGreaterThan(0);
        await Assert.That(warm).IsGreaterThan(0);
        await Assert.That(TestRender.Art(buffer)).DoesNotContain("█  █  ██");
    }

    [Test]
    public async Task WelcomeBackdrop_ModesDiffer_AndReducedMotionIsStatic()
    {
        ScreenBuffer swirl = RenderWelcome(WelcomeBackdropMode.Swirl, 2000);
        ScreenBuffer waves = RenderWelcome(WelcomeBackdropMode.Waves, 2000);
        ScreenBuffer off = RenderWelcome(WelcomeBackdropMode.Off, 2000);
        string swirlArt = GridDump.Cells(swirl);
        string wavesArt = GridDump.Cells(waves);
        string offArt = GridDump.Cells(off);
        await Assert.That(swirlArt).IsNotEqualTo(wavesArt);
        await Assert.That(wavesArt).IsNotEqualTo(offArt);
        await Assert.That(swirlArt).IsNotEqualTo(offArt);

        Cell swirlCell = swirl.Get(0, 0);
        PackedColor swirlBg = PackedColor.FromRaw(swirlCell.Bg);
        await Assert.That(swirlBg.IsRgb).IsTrue();
        (byte r, byte g, byte b) = swirlBg.RgbChannels;
        int maxChannel = Math.Max(r, Math.Max(g, b));
        await Assert.That(maxChannel).IsLessThanOrEqualTo(40);
        await Assert.That(maxChannel).IsGreaterThanOrEqualTo(18);
        await Assert.That(PackedColor.FromRaw(waves.Get(0, 0).Bg)).IsEqualTo(ChatPalette.Bg);
        await Assert.That(PackedColor.FromRaw(off.Get(0, 0).Bg)).IsEqualTo(ChatPalette.Bg);

        MotionPreference.SetOverrideForTests(true);
        WelcomeSplashPanel staticPanel = NewWelcomePanel(
            WelcomeBackdropMode.Swirl,
            MascotArtStyle.BalatroArcade,
            1000,
            reducedMotion: true);
        var bufferA = TestRender.Buffer(140, 36);
        staticPanel.Paint(bufferA, new Rect(0, 0, 140, 36), empty: true);
        string reducedA = GridDump.Cells(bufferA);
        staticPanel.NowMs = 5000;
        var bufferB = TestRender.Buffer(140, 36);
        staticPanel.Paint(bufferB, new Rect(0, 0, 140, 36), empty: true);
        string reducedB = GridDump.Cells(bufferB);
        await Assert.That(reducedB).IsEqualTo(reducedA);
    }

    [Test]
    public async Task WelcomeBackdropFxModes_AreDistinctAndStaticUnderReducedMotion()
    {
        WelcomeBackdropMode[] fxModes =
        [
            WelcomeBackdropMode.Fireplace,
            WelcomeBackdropMode.DoomFire,
            WelcomeBackdropMode.Matrix,
            WelcomeBackdropMode.Confetti,
        ];
        var arts = new List<string>();
        foreach (WelcomeBackdropMode mode in fxModes)
        {
            ScreenBuffer frame = RenderWelcome(mode, 2000);
            string art = GridDump.Cells(frame);
            arts.Add(art);
            await Assert.That(art).IsNotEqualTo(GridDump.Cells(RenderWelcome(WelcomeBackdropMode.Off, 2000)));
            Cell corner = frame.Get(0, 0);
            await Assert.That(PackedColor.FromRaw(corner.Bg)).IsEqualTo(ChatPalette.Bg);
            await Assert.That(UiSettings.ParseWelcomeBackdrop(UiSettings.ToWire(mode))).IsEqualTo(mode);

            MotionPreference.SetOverrideForTests(true);
            WelcomeSplashPanel staticPanel = NewWelcomePanel(mode, MascotArtStyle.HarborMix, 1000, reducedMotion: true);
            var a = TestRender.Buffer(140, 36);
            var b = TestRender.Buffer(140, 36);
            staticPanel.Paint(a, new Rect(0, 0, 140, 36), empty: true);
            staticPanel.NowMs = 9000;
            staticPanel.Paint(b, new Rect(0, 0, 140, 36), empty: true);
            await Assert.That(GridDump.Cells(b)).IsEqualTo(GridDump.Cells(a));
        }

        await Assert.That(arts.Distinct().Count()).IsEqualTo(fxModes.Length);
        await Assert.That(UiSettings.WelcomeBackdropChoices).Contains("fireplace");
        await Assert.That(UiSettings.WelcomeBackdropChoices).Contains("doom-fire");
        await Assert.That(UiSettings.WelcomeBackdropChoices).Contains("matrix");
        await Assert.That(UiSettings.WelcomeBackdropChoices).Contains("confetti");
    }

    [Test]
    public async Task WelcomeStage_SteadyPaint_IsAllocationFree()
    {
        WelcomeSplashPanel panel = NewWelcomePanel(
            WelcomeBackdropMode.Swirl,
            MascotArtStyle.BalatroArcade,
            1000,
            pack: MascotPack.BuiltIn);
        var buffer = TestRender.Buffer(140, 36);
        var area = new Rect(0, 0, 140, 36);
        // Warm past the tiered-JIT call-count threshold: Paint and its
        // per-frame helpers must cross ~30 calls before measurement, otherwise
        // a tier transition can charge one-off bookkeeping bytes to this thread
        // inside the measured window depending on test order.
        for (int i = 0; i < 120; i++)
        {
            panel.NowMs += 85;
            panel.Paint(buffer, area, empty: true);
        }

        GC.WaitForPendingFinalizers();

        Action paintFrames = () =>
        {
            for (int i = 0; i < 40; i++)
            {
                panel.NowMs += 85;
                panel.Paint(buffer, area, empty: true);
            }
        };

        // Minimum of three windows discards a one-off runtime tiering/GC round
        // while still requiring zero bytes in steady state.
        long allocated = long.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            long roundAllocated = AllocationProbe.MeasureThread(paintFrames);
            if (roundAllocated < allocated)
            {
                allocated = roundAllocated;
            }
        }

        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task MascotStyle_PropagatesToPanelAndWelcomeEngine()
    {
        (ChatScreen screen, MascotPanel panel, ScreenBuffer buffer) = BuildPanelScreen();
        panel.ArtStyle = MascotArtStyle.HarborCel;
        screen.Tree.PaintAll(buffer);
        await Assert.That(panel.Engine).IsNotNull();
        await Assert.That(panel.Engine!.ArtStyle).IsEqualTo(MascotArtStyle.HarborCel);

        panel.ArtStyle = MascotArtStyle.HarborMix;
        panel.NowMs += 85;
        screen.Tree.PaintAll(buffer);
        await Assert.That(panel.Engine!.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);

        WelcomeSplashPanel welcome = screen.Timeline.Welcome;
        welcome.Enabled = true;
        welcome.Pack = MascotPack.ForCandidate(MascotCandidateId.Portopus);
        welcome.Quips = MascotQuips.Disabled;
        welcome.ColorModeOverride = MascotColorMode.TrueColor;
        welcome.NowMs = 1000;
        welcome.ArtStyle = MascotArtStyle.HarborMix;
        welcome.Backdrop = WelcomeBackdropMode.Waves;
        var welcomeBuffer = TestRender.Buffer(140, 40);
        welcome.Paint(welcomeBuffer, new Rect(0, 0, 140, 40), empty: true);
        await Assert.That(welcome.Engine).IsNotNull();
        await Assert.That(welcome.Engine!.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(welcome.Engine.HideWater).IsTrue();
        await Assert.That(welcome.WaterRect.Height).IsEqualTo(3);
    }

    [Test]
    public async Task SidebarAndMascotZone_ShareExactSurfaceColor()
    {
        (ChatScreen screen, MascotPanel panel, ScreenBuffer buffer) = BuildPanelScreen();
        panel.Quips = MascotQuips.Disabled;
        panel.ArtStyle = MascotArtStyle.BalatroArcade;
        screen.Sidebar!.State = new SideBarState(SessionTitle: "t", Model: "m");
        ChatPalette.PinFrame();
        try
        {
            screen.Tree.PaintAll(buffer);
            screen.Tree.PaintAll(buffer);
            Rect sidebar = screen.Sidebar.Rect;
            Rect mascot = panel.Rect;
            await Assert.That(sidebar.Width).IsGreaterThan(0);
            await Assert.That(mascot.Height).IsGreaterThan(0);

            bool sidebarUniform = true;
            for (int y = sidebar.Y; y < sidebar.Bottom; y++)
            {
                for (int x = sidebar.X; x < sidebar.Right; x++)
                {
                    sidebarUniform &= PackedColor.FromRaw(buffer.Get(x, y).Bg) == ChatPalette.Panel;
                }
            }

            await Assert.That(sidebarUniform).IsTrue();

            bool mascotBlankUniform = true;
            for (int y = mascot.Y; y < mascot.Bottom; y++)
            {
                for (int x = mascot.X; x < mascot.Right; x++)
                {
                    Cell cell = buffer.Get(x, y);
                    if (cell.Rune == ' ' && cell.Width != Cell.WSkip)
                    {
                        mascotBlankUniform &= PackedColor.FromRaw(cell.Bg) == ChatPalette.Panel;
                    }
                }
            }

            await Assert.That(mascotBlankUniform).IsTrue();
            await Assert.That(PackedColor.FromRaw(buffer.Get(mascot.X + 1, mascot.Bottom - 1).Bg))
                .IsEqualTo(ChatPalette.Panel);
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }
    }

    [Test]
    public async Task SpeechBubble_IsDarkTooltip_WithBrightTextAccentsAndStableGeometry()
    {
        var bubble = new SpeechBubble();
        const string text = "Cache 92%: run `bash` with 5 помощников";
        bubble.Set(text, 80);
        var buffer = TestRender.Buffer(100, 12);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        var rect = new Rect(1, 1, 80, 4);
        bubble.Paint(buffer, rect);

        await Assert.That(bubble.LastRect).IsEqualTo(rect);
        bool sawBright = false;
        bool sawGold = false;
        bool sawCoral = false;
        bool sawCyan = false;
        bool darkCardOnly = true;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                darkCardOnly &= PackedColor.FromRaw(cell.Bg) == CardSurface;
                if (y <= rect.Y || y >= rect.Bottom - 1 || x <= rect.X || x >= rect.Right - 1)
                {
                    continue;
                }

                if (cell.Rune == ' ' || cell.Width == Cell.WSkip)
                {
                    continue;
                }

                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                sawBright |= fg == TextBright;
                sawGold |= fg == AccentGold;
                sawCoral |= fg == AccentCoral;
                sawCyan |= fg == AccentCyan;
            }
        }

        await Assert.That(darkCardOnly).IsTrue();
        await Assert.That(sawBright).IsTrue();
        await Assert.That(sawGold).IsTrue();
        await Assert.That(sawCoral).IsTrue();
        await Assert.That(sawCyan).IsTrue();

        bubble.Set("short", 80);
        bubble.Paint(buffer, rect);
        Rect shortRect = bubble.LastRect;
        bubble.Set("a much longer line that still wraps inside the same card width", 80);
        bubble.Paint(buffer, rect);
        await Assert.That(bubble.LastRect.Width).IsEqualTo(shortRect.Width);
        await Assert.That(bubble.LastRect.Height).IsEqualTo(shortRect.Height);
    }

    [Test]
    public async Task SpeechBubble_RendersPluralCountPhrasesWithCyanAccent()
    {
        string[] phrases = ["1 помощник", "2 помощника", "5 помощников"];
        foreach (string phrase in phrases)
        {
            var bubble = new SpeechBubble();
            bubble.Set(phrase, 40);
            var buffer = TestRender.Buffer(50, 8);
            bubble.Paint(buffer, new Rect(1, 1, 40, 4));
            await Assert.That(TestRender.Art(buffer)).Contains(phrase);
            bool sawCyan = false;
            for (int y = 2; y < 4; y++)
            {
                for (int x = 2; x < 40; x++)
                {
                    Cell cell = buffer.Get(x, y);
                    if (cell.Rune == ' ' || cell.Width == Cell.WSkip)
                    {
                        continue;
                    }

                    sawCyan |= PackedColor.FromRaw(cell.Fg) == AccentCyan;
                }
            }

            await Assert.That(sawCyan).IsTrue();
        }
    }

    [Test]
    public async Task MascotPanel_BubbleTextStaysBrightAcrossStates_AndGeometryIsStable()
    {
        (ChatScreen screen, MascotPanel panel, ScreenBuffer buffer) = BuildPanelScreen();
        var quips = new MascotQuips(MascotQuipMode.En, "en", panel.Pack);
        _ = quips.OnWelcome();
        panel.Quips = quips;
        screen.Tree.PaintAll(buffer);
        screen.Tree.PaintAll(buffer);

        MascotEngine engine = panel.Engine ?? throw new InvalidOperationException("missing engine");
        Rect bubble = panel.LastBubbleRect;
        Rect mascotRect = panel.Mascot3DRect;
        int cols = engine.Cols;
        int rows = engine.Rows;
        await Assert.That(bubble.Width).IsGreaterThan(0);
        await Assert.That(bubble.Height).IsGreaterThan(0);

        MascotVisualState[] states =
        [
            MascotVisualState.Approval,
            MascotVisualState.CacheJackpot,
            MascotVisualState.Compacting,
            MascotVisualState.Subagents,
            MascotVisualState.Abort,
        ];
        foreach (MascotVisualState state in states)
        {
            panel.StateOverride = state;
            panel.NowMs += 85;
            screen.Tree.PaintAll(buffer);
            await Assert.That(panel.LastBubbleRect).IsEqualTo(bubble);
            await Assert.That(panel.Mascot3DRect).IsEqualTo(mascotRect);
            await Assert.That(engine.Cols).IsEqualTo(cols);
            await Assert.That(engine.Rows).IsEqualTo(rows);
            AssertBubbleInteriorOnlyBrightOrAccented(buffer, bubble);
        }

        var longQuips = new MascotQuips(MascotQuipMode.En, "en", panel.Pack);
        _ = longQuips.OnSubagents(5);
        panel.Quips = longQuips;
        panel.StateOverride = MascotVisualState.Subagents;
        panel.NowMs += 85;
        screen.Tree.PaintAll(buffer);
        await Assert.That(panel.LastBubbleRect).IsEqualTo(bubble);
        await Assert.That(panel.Mascot3DRect).IsEqualTo(mascotRect);
        await Assert.That(engine.Cols).IsEqualTo(cols);
        await Assert.That(engine.Rows).IsEqualTo(rows);

        panel.Quips = MascotQuips.Disabled;
        panel.NowMs += 85;
        screen.Tree.PaintAll(buffer);
        await Assert.That(panel.Mascot3DRect).IsEqualTo(mascotRect);
        await Assert.That(engine.Cols).IsEqualTo(cols);
        await Assert.That(engine.Rows).IsEqualTo(rows);
    }

    private static void AssertBubbleInteriorOnlyBrightOrAccented(ScreenBuffer buffer, Rect bubble)
    {
        bool sawBright = false;
        for (int y = bubble.Y + 1; y < bubble.Bottom - 1; y++)
        {
            for (int x = bubble.X + 1; x < bubble.Right - 1; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == ' ' || cell.Width == Cell.WSkip)
                {
                    continue;
                }

                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                bool allowed = fg == TextBright || fg == AccentGold || fg == AccentCoral || fg == AccentCyan;
                if (!allowed)
                {
                    throw new InvalidOperationException(
                        $"bubble text cell at ({x},{y}) has unexpected color {fg}");
                }

                sawBright |= fg == TextBright;
            }
        }

        if (!sawBright)
        {
            throw new InvalidOperationException("bubble interior has no near-white text cell");
        }
    }

    [Test]
    public async Task LegacyWelcomeSplash_SuppressedWhileStageOwnsSurface_PlacesNoKittyMascot()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Kitty);
        MotionPreference.SetOverrideForTests(false);
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        ChatScreen screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: false,
            mascotMode: MascotMode.Kitty,
            timeProvider: new ManualTimeProvider(),
            enableEntranceFx: false,
            fixedTick: 0,
            shell: ShellChromeConfig.Default);
        screen.Timeline.Welcome.Enabled = true;
        screen.Timeline.Welcome.Pack = MascotPack.ForCandidate(MascotCandidateId.Portopus);
        screen.Timeline.Welcome.Quips = MascotQuips.Disabled;
        screen.Timeline.Welcome.ColorModeOverride = MascotColorMode.TrueColor;
        screen.Timeline.Welcome.WindowFocused = true;
        screen.Timeline.Welcome.NowMs = 1000;
        screen.Timeline.Welcome.KittyMode = true;
        var images = new InlineImageLayer
        {
            Kind = InlineImageKind.KittyApc,
            FrameBounds = new Rect(0, 0, 140, 40),
        };
        screen.Timeline.Welcome.Images = images;
        screen.Shell.SetMode(ChatScreenMode.Welcome);
        screen.Tree.Solve(140, 40);
        var buffer = TestRender.Buffer(140, 40);

        screen.Timeline.SuppressWelcomeSplash = true;
        images.BeginFrame();
        screen.Tree.PaintPanels(buffer);
        await Assert.That(screen.Timeline.Welcome.Visible).IsFalse();
        await Assert.That(images.Count).IsEqualTo(0);

        screen.Timeline.SuppressWelcomeSplash = false;
        images.BeginFrame();
        screen.Tree.PaintPanels(buffer);
        await Assert.That(screen.Timeline.Welcome.Visible).IsTrue();
        await Assert.That(images.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task WelcomeStage_HidesSidebarAndMascotUntilFirstPrompt()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        MotionPreference.SetOverrideForTests(false);
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        ChatScreen screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: false,
            mascotMode: MascotMode.Panel);
        screen.Timeline.Welcome.Enabled = true;

        bool welcomeEmpty = screen.Timeline.Timeline.Count == 0 && screen.Timeline.Welcome.Enabled;
        screen.Shell.SetWelcomeSidebarHidden(welcomeEmpty);
        screen.Tree.Solve(140, 40);
        await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
        await Assert.That(screen.Mascot!.IsVisible).IsFalse();

        screen.Timeline.Timeline.Append(new UserBlock("first"));
        welcomeEmpty = screen.Timeline.Timeline.Count == 0 && screen.Timeline.Welcome.Enabled;
        screen.Shell.SetWelcomeSidebarHidden(welcomeEmpty);
        screen.Tree.Solve(140, 40);
        await Assert.That(screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(screen.Mascot.IsVisible).IsTrue();
    }

    [Test]
    public async Task SettingsWindow_ExposesMascotStyleAndWelcomeBackdrop()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, viewport);
        Rect box = window.ComputeBox(viewport);
        int contentX = box.X + 2;
        int contentY = box.Y + 1;
        await Assert.That(window.TryHandleMouse(contentX + 2, contentY + 2)).IsTrue();
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");
        window.Paint(buffer, viewport);
        box = window.ComputeBox(viewport);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Mascot style");
        await Assert.That(art).Contains("Welcome scene");

        int rightX = box.X + 2 + 19 + 2;
        // Appearance rows: Mascot header 11, mascot 12, candidate 13, pack 14,
        // style 15; Welcome backdrop is below the fold until selected.
        await Assert.That(window.TryHandleMouse(rightX + 1, box.Y + 3 + 15)).IsTrue();
        await Assert.That(controller.Current.MascotStyle).IsEqualTo("balatro");
        await Assert.That(store.Value.MascotStyle).IsEqualTo("balatro");
        for (int i = 0; i < 4; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // quips -> locale -> scene -> backdrop
        }

        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Welcome backdrop");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // swirl -> waves
        await Assert.That(controller.Current.WelcomeBackdrop).IsEqualTo(WelcomeBackdropMode.Waves);
        await Assert.That(store.Value.WelcomeBackdrop).IsEqualTo(WelcomeBackdropMode.Waves);
        await Assert.That(UiSettings.ToWire(controller.Current.MascotStyle)).IsEqualTo("balatro");
        await Assert.That(UiSettings.ToWire(controller.Current.WelcomeBackdrop)).IsEqualTo("waves");
    }

    [Test]
    public async Task UiDebugScenario_AcceptsMascotStyleAndWelcomeBackdrop_WithSettingsDefaults()
    {
        Result<UiDebugScenario> parsed = UiDebugScenarioParser.Parse(
            """{"cols":120,"rows":36,"welcome":true,"mascot":"3d","mascotStyle":"cel","welcomeBackdrop":"waves","steps":[{"op":"frame"}]}""");
        await Assert.That(parsed.IsSuccess).IsTrue();
        UiDebugScenario scenario = parsed.Value;
        await Assert.That(scenario.MascotStyle).IsEqualTo("cel");
        await Assert.That(scenario.WelcomeBackdrop).IsEqualTo("waves");

        using var session = new UiDebugSession(scenario);
        Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
        await Assert.That(result.IsSuccess).IsTrue();
        UiDebugWelcome welcome = result.Value[0].Welcome ?? throw new InvalidOperationException("missing welcome snapshot");
        await Assert.That(welcome.ArtStyle).IsEqualTo("cel");
        await Assert.That(welcome.Backdrop).IsEqualTo("waves");

        Result<UiDebugScenario> defaults = UiDebugScenarioParser.Parse(
            """{"steps":[{"op":"frame"}]}""");
        await Assert.That(defaults.IsSuccess).IsTrue();
        await Assert.That(defaults.Value.MascotStyle).IsEqualTo("mix");
        await Assert.That(defaults.Value.WelcomeBackdrop).IsEqualTo("swirl");
    }

    private sealed class MemorySettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            Value = settings;
            return Result.Success();
        }
    }
}
