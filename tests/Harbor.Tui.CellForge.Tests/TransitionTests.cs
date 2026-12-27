using System.Text;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Engine = Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Welcome-to-workspace reveal: timing, choreography, reuse, damage and Kitty handoff.</summary>
[NotInParallel]
public sealed class TransitionTests
{
    [After(Test)]
    public void RestoreGlobals()
    {
        MotionPreference.SetOverrideForTests(null);
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private sealed class FakeSceneRenderer : IWelcomeSceneRenderer
    {
        public IReadOnlyList<WelcomeSceneId> SceneIds { get; } = [WelcomeSceneId.BeaconHeart];

        public IWelcomeScene? GetScene(WelcomeSceneId id) => null;

        public void Render(Canvas canvas, WelcomeSceneId id, WelcomeSceneFrame frame)
        {
            Shapes.FillRect(canvas, new Engine.Rect(0, 0, canvas.Width, canvas.Height), 0xFF20_4030u);
            Shapes.FillRect(canvas, new Engine.Rect(0, 0, canvas.Width, Math.Max(1, canvas.Height / 2)), 0xFF30_5060u);
        }

        public IReadOnlyList<Engine.Rect> GetOverlayExclusions(WelcomeSceneId id) => [];
    }

    private static ScreenSession NewSession(int cols, int rows, out RecordingBackend backend)
    {
        backend = new RecordingBackend();
        return new ScreenSession(new AnsiWriter(backend, syncUpdates: true), cols, rows);
    }

    private static Engine.ScreenBuffer Solid(int cols, int rows, int rune, uint fg)
    {
        var buffer = new Engine.ScreenBuffer(cols, rows);
        Engine.Cell cell = Engine.Cell.FromRaw(rune, fg, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(new Engine.Rect(0, 0, cols, rows), in cell);
        return buffer;
    }

    private static void FillPaint(ScreenBuffer paint, char rune, PackedColor fg, PackedColor bg)
    {
        paint.FillAll(Cell.From(new Rune(rune), new CellStyle(fg, bg)));
    }

    private static WelcomeTransitionLayout Layout(int cols, int rows) => new(
        new Rect(cols / 3, 2, cols / 3, 2),
        new Rect(cols / 3, 5, cols / 3, 4),
        new Rect(cols / 3, rows - 5, cols / 3, 3),
        new Rect(0, 0, cols / 4, rows - 3),
        new Rect(cols / 3, rows - 2, cols / 3, 1),
        new Rect(0, rows - 3, cols / 4, 3));

    private static WelcomeTransitionPlan Plan(
        bool reducedMotion,
        float? durationMs = null,
        WelcomeTransitionStyle style = WelcomeTransitionStyle.Defocus) =>
        WelcomeTransitionTiming.Plan(style, reducedMotion, enabled: true, requestedMs: durationMs);

    private static string Dump(Engine.ScreenBuffer buffer)
    {
        var sb = new StringBuilder(buffer.Cols * buffer.Rows * 2);
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                Engine.Cell cell = buffer.Get(x, y);
                if (cell.Width == Engine.Cell.WSkip)
                {
                    continue;
                }

                sb.Append(cell.Rune is >= 0x20 and <= 0x7E ? (char)cell.Rune : '?');
                sb.Append(cell.Fg).Append('/').Append(cell.Bg).Append(',');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    [Test]
    public async Task Duration_IsBoundedBetween600And900Milliseconds()
    {
        var controller = new WelcomeTransitionController();
        ScreenSession session = NewSession(40, 12, out _);
        Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
        WelcomeTransitionLayout layout = Layout(40, 12);

        await Assert.That(WelcomeTransitionTiming.ClampDuration(100f)).IsEqualTo(600f);
        await Assert.That(WelcomeTransitionTiming.ClampDuration(5000f)).IsEqualTo(900f);
        await Assert.That(controller.Begin(session, welcome, layout, Plan(reducedMotion: false, durationMs: 100f))).IsTrue();
        await Assert.That(controller.DurationMs).IsEqualTo(600f);
        controller.Cancel(session);
        await Assert.That(controller.Begin(session, welcome, layout, Plan(reducedMotion: false, durationMs: 5000f))).IsTrue();
        await Assert.That(controller.DurationMs).IsEqualTo(900f);
        controller.Cancel(session);
        await Assert.That(controller.Begin(session, welcome, layout, Plan(reducedMotion: false))).IsTrue();
        await Assert.That(controller.DurationMs >= WelcomeTransitionTiming.MinDurationMs).IsTrue();
        await Assert.That(controller.DurationMs <= WelcomeTransitionTiming.MaxDurationMs).IsTrue();
    }

    [Test]
    public async Task IntermediateFramesChange_AndSettleToWorkspace()
    {
        ScreenSession session = NewSession(40, 12, out _);
        FillPaint(
            session.PaintBuffer,
            'W',
            PackedColor.Rgb(200, 200, 200),
            PackedColor.Rgb(20, 25, 35));
        Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
        WelcomeTransitionLayout layout = Layout(40, 12);
        var controller = new WelcomeTransitionController();
        long now = 1000;
        session.SetDeltaClock(() => now);
        await Assert.That(controller.Begin(session, welcome, layout, Plan(reducedMotion: false, durationMs: 600f))).IsTrue();

        var frames = new List<string>();
        for (int i = 0; i < 8; i++)
        {
            session.BeginFrame();
            session.FlushFrame();
            frames.Add(Dump(session.Back));
            if (!controller.IsActive)
            {
                break;
            }

            now += 150;
        }

        await Assert.That(frames.Count).IsGreaterThanOrEqualTo(3);
        await Assert.That(frames[0]).IsNotEqualTo(frames[1]);
        await Assert.That(frames[1]).IsNotEqualTo(frames[2]);
        await Assert.That(controller.IsActive).IsFalse();
        await Assert.That(controller.Completed).IsTrue();
        await Assert.That(session.PreDiffEffects.ActiveCount).IsEqualTo(0);

        session.BeginFrame();
        session.FlushFrame();
        await Assert.That(Dump(session.Back)).IsEqualTo(Dump(expectedBuffer(session)));
        await Assert.That(session.LastEffectState.Active).IsFalse();
        await Assert.That(session.LastEffectState.Settled).IsTrue();
        await Assert.That(session.Engine.FrontMatches(session.Back)).IsTrue();
    }

    private static Engine.ScreenBuffer expectedBuffer(ScreenSession session)
    {
        var expected = new Engine.ScreenBuffer(session.CurrentCols, session.CurrentRows);
        for (int y = 0; y < session.CurrentRows; y++)
        {
            for (int x = 0; x < session.CurrentCols; x++)
            {
                Cell c = session.PaintBuffer.Get(x, y);
                expected.At(x, y) = Engine.Cell.FromRaw(c.Rune, c.Fg, c.Bg, c.Flags, c.Width);
            }
        }

        return expected;
    }

    [Test]
    public async Task AllTransitionStyles_StartAndSettleToWorkspace()
    {
        foreach (WelcomeTransitionStyle style in Enum.GetValues<WelcomeTransitionStyle>())
        {
            ScreenSession session = NewSession(40, 12, out _);
            FillPaint(session.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
            Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
            var controller = new WelcomeTransitionController();
            long now = 1000;
            session.SetDeltaClock(() => now);
            await Assert.That(controller.Begin(session, welcome, Layout(40, 12), Plan(reducedMotion: false, durationMs: 600f, style: style))).IsTrue().Because(style.ToString());
            for (int i = 0; i < 8 && controller.IsActive; i++)
            {
                session.BeginFrame();
                session.FlushFrame();
                now += 150;
            }

            await Assert.That(controller.IsActive).IsFalse().Because(style.ToString());
            await Assert.That(controller.Completed).IsTrue().Because(style.ToString());
            session.BeginFrame();
            session.FlushFrame();
            string settled = Dump(session.Back);
            await Assert.That(settled).Contains("W").Because(style.ToString());
        }
    }

    [Test]
    public async Task NamedStyles_ProduceDistinctMidFrames()
    {
        WelcomeTransitionStyle[] styles = [.. Enum.GetValues<WelcomeTransitionStyle>()];
        var mids = new HashSet<string>();
        foreach (WelcomeTransitionStyle style in styles)
        {
            ScreenSession session = NewSession(40, 12, out _);
            FillPaint(session.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
            Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
            var controller = new WelcomeTransitionController();
            long now = 1000;
            session.SetDeltaClock(() => now);
            await Assert.That(controller.Begin(session, welcome, Layout(40, 12), Plan(reducedMotion: false, durationMs: 600f, style: style))).IsTrue().Because(style.ToString());
            session.BeginFrame();
            session.FlushFrame();
            now += 284;
            session.BeginFrame();
            session.FlushFrame();
            string mid = Dump(session.Back);
            await Assert.That(mid).IsNotEqualTo(Dump(welcome)).Because(style.ToString());
            mids.Add(mid);
        }

        await Assert.That(mids.Count).IsEqualTo(styles.Length);
    }

    [Test]
    public async Task ReducedMotion_IsImmediateStaticSwap()
    {
        ScreenSession session = NewSession(40, 12, out _);
        FillPaint(session.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
        Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
        var controller = new WelcomeTransitionController();
        bool started = controller.Begin(session, welcome, Layout(40, 12), Plan(reducedMotion: true));

        await Assert.That(started).IsFalse();
        await Assert.That(controller.IsActive).IsFalse();
        await Assert.That(controller.Completed).IsTrue();
        await Assert.That(controller.LastWasReducedMotion).IsTrue();
        await Assert.That(controller.DurationMs).IsEqualTo(0f);
        await Assert.That(session.PreDiffEffects.ActiveCount).IsEqualTo(0);

        session.BeginFrame();
        session.FlushFrame();
        await Assert.That(Dump(session.Back)).IsEqualTo(Dump(expectedBuffer(session)));
        await Assert.That(session.Back.Get(0, 0).Rune).IsEqualTo((int)'W');
    }

    [Test]
    public async Task Layout_NoOverlap_AndMascotRemainsVisibleInDock()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        try
        {
            var composer = new ComposerController();
            var status = new StatusViewModel { Model = "m/m", Mode = StatusBarMode.Idle };
            ChatScreen screen = ChatScreen.Build(
                composer,
                status,
                includeSidebar: true,
                includeTabStrip: false,
                mascotMode: MascotMode.Panel,
                timeProvider: new ManualTimeProvider(),
                enableEntranceFx: false,
                fixedTick: 0);
            screen.Tree.Solve(140, 40);
            var area = new Rect(0, 0, 140, 40);
            WelcomeOverlayLayout welcome = WelcomeInputCard.ComputeLayout(area, composer);
            WelcomeTransitionLayout layout = WelcomeTransitionLayout.From(screen, welcome);

            await Assert.That(layout.HasMascot).IsTrue();
            await Assert.That(layout.Mascot.Bottom).IsEqualTo(40);
            await Assert.That(layout.Mascot.Width).IsEqualTo(SideBarLayout.DefaultWidth);
            await Assert.That(Overlaps(layout.Sidebar, layout.WorkspaceComposer)).IsFalse();
            await Assert.That(Overlaps(layout.Sidebar, layout.Status)).IsFalse();
            await Assert.That(Overlaps(layout.Mascot, layout.WorkspaceComposer)).IsFalse();
            await Assert.That(Overlaps(layout.Mascot, layout.Status)).IsFalse();
            await Assert.That(Overlaps(layout.Mascot, layout.Sidebar)).IsFalse();
            await Assert.That(Overlaps(layout.WorkspaceComposer, layout.Status)).IsFalse();

            ScreenSession session = NewSession(140, 40, out _);
            FillPaint(session.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
            FillRect(session.PaintBuffer, layout.Mascot, 'M', PackedColor.Rgb(80, 220, 140));
            Engine.ScreenBuffer welcomeSnap = Solid(140, 40, 'S', Engine.PackedColor.Rgb(40, 20, 10).Value);
            var controller = new WelcomeTransitionController();
            long now = 1000;
            session.SetDeltaClock(() => now);
            controller.Begin(session, welcomeSnap, layout, Plan(reducedMotion: false, durationMs: 750f));
            session.BeginFrame();
            session.FlushFrame();
            now += 250;
            session.BeginFrame();
            session.FlushFrame();
            now += 250;
            session.BeginFrame();
            session.FlushFrame();

            int visible = 0;
            for (int y = layout.Mascot.Y; y < layout.Mascot.Bottom; y++)
            {
                for (int x = layout.Mascot.X; x < layout.Mascot.Right; x++)
                {
                    if (session.Back.Get(x, y).Rune == 'M')
                    {
                        visible++;
                    }
                }
            }

            await Assert.That(visible).IsGreaterThan(0);
        }
        finally
        {
            MascotModeEnv.SetOverrideForTests(null);
        }
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
        && a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

    private static void FillRect(ScreenBuffer buffer, Rect rect, char rune, PackedColor fg)
    {
        var style = new CellStyle(fg, PackedColor.Rgb(20, 25, 35));
        buffer.Fill(rect, Cell.From(new Rune(rune), style));
    }

    [Test]
    public async Task SnapshotBuffer_IsReusedAcrossTransitions()
    {
        ScreenSession session = NewSession(40, 12, out _);
        Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
        WelcomeTransitionLayout layout = Layout(40, 12);
        var controller = new WelcomeTransitionController();

        controller.Begin(session, welcome, layout, Plan(reducedMotion: false, durationMs: 600f));
        Engine.ScreenBuffer snapshot = controller.Snapshot;
        Engine.Cell[] cells = snapshot.CellsForTests;
        controller.Cancel(session);

        controller.Begin(session, welcome, layout, Plan(reducedMotion: false, durationMs: 700f));
        await Assert.That(ReferenceEquals(controller.Snapshot, snapshot)).IsTrue();
        await Assert.That(ReferenceEquals(controller.Snapshot.CellsForTests, cells)).IsTrue();
        await Assert.That(controller.DurationMs).IsEqualTo(700f);
        await Assert.That(controller.Progress).IsEqualTo(0f);
    }

    [Test]
    public async Task ResizeCancel_RevertsToPlainWorkspace()
    {
        ScreenSession session = NewSession(40, 12, out _);
        FillPaint(session.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
        Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
        var controller = new WelcomeTransitionController();
        controller.Begin(session, welcome, Layout(40, 12), Plan(reducedMotion: false, durationMs: 600f));
        session.SetDeltaClock(() => 1000);
        session.BeginFrame();
        session.FlushFrame();
        session.Resize(50, 15);
        controller.Cancel(session);
        FillPaint(session.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
        session.BeginFrame();
        session.FlushFrame();

        await Assert.That(controller.IsActive).IsFalse();
        await Assert.That(session.PreDiffEffects.ActiveCount).IsEqualTo(0);
        await Assert.That(session.Back.Get(0, 0).Rune).IsEqualTo((int)'W');
    }

    [Test]
    public async Task ActiveEffect_InvalidatesDamageHints_AndSettleFrameFullRepaint()
    {
        RecordingBackend backendA = new();
        RecordingBackend backendB = new();
        var sessionA = new ScreenSession(new AnsiWriter(backendA, syncUpdates: true), 40, 12);
        var sessionB = new ScreenSession(new AnsiWriter(backendB, syncUpdates: true), 40, 12);
        FillPaint(sessionA.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
        FillPaint(sessionB.PaintBuffer, 'W', PackedColor.Rgb(200, 200, 200), PackedColor.Rgb(20, 25, 35));
        Engine.ScreenBuffer welcome = Solid(40, 12, 'A', Engine.PackedColor.Rgb(10, 20, 30).Value);
        WelcomeTransitionLayout layout = Layout(40, 12);
        long now = 1000;
        sessionA.SetDeltaClock(() => now);
        sessionB.SetDeltaClock(() => now);
        var controllerA = new WelcomeTransitionController();
        var controllerB = new WelcomeTransitionController();
        controllerA.Begin(sessionA, welcome, layout, Plan(reducedMotion: false, durationMs: 600f));
        controllerB.Begin(sessionB, welcome, layout, Plan(reducedMotion: false, durationMs: 600f));
        sessionA.Damage(new Rect(0, 0, 1, 1));

        sessionA.BeginFrame();
        sessionA.FlushFrame();
        sessionB.BeginFrame();
        sessionB.FlushFrame();
        await Assert.That(sessionA.LastEffectState.Active).IsTrue();
        await Assert.That(backendA.Text).IsEqualTo(backendB.Text);

        for (int i = 0; i < 6; i++)
        {
            now += 150;
            sessionA.BeginFrame();
            sessionA.FlushFrame();
            sessionB.BeginFrame();
            sessionB.FlushFrame();
            if (!controllerA.IsActive)
            {
                break;
            }
        }

        await Assert.That(controllerA.IsActive).IsFalse();
        sessionA.Damage(new Rect(0, 0, 1, 1));
        sessionA.BeginFrame();
        sessionA.FlushFrame();
        sessionB.BeginFrame();
        sessionB.FlushFrame();
        await Assert.That(sessionA.LastEffectState.Active).IsFalse();
        await Assert.That(sessionA.LastEffectState.Settled).IsTrue();
        await Assert.That(backendA.Text).IsEqualTo(backendB.Text);
        await Assert.That(sessionA.Engine.FrontMatches(sessionA.Back)).IsTrue();
    }

    [Test]
    public async Task KittyTiles_AvoidOverlays_AndAreDeletedOnHandoff()
    {
        ScreenSession session = NewSession(60, 20, out RecordingBackend backend);
        session.Images.Kind = InlineImageKind.KittyApc;
        session.Images.FrameBounds = new Rect(0, 0, 60, 20);
        var composer = new ComposerController();
        var stage = new WelcomeStagePanel
        {
            SceneRenderer = new FakeSceneRenderer(),
            KittyAvailable = true,
        };
        var input = WelcomeInputProjection.Default with { ModelLine = "model: test" };
        var area = new Rect(0, 0, 60, 20);
        var frame = new WelcomeStageFrame(WelcomeSceneId.BeaconHeart, 0, ReducedMotion: true);
        session.BeginFrame();
        stage.PaintStage(session.PaintBuffer, area, frame, composer, input);
        var tiles = new WelcomeStageKittyTiles();
        tiles.Paint(session.Images, stage, frame, area, kittyEnabled: true);

        await Assert.That(tiles.LastFramePlaced).IsTrue();
        await Assert.That(tiles.TileCount).IsGreaterThanOrEqualTo(1);
        await Assert.That(tiles.TileCount).IsLessThanOrEqualTo(16);
        await Assert.That(session.Images.Count).IsEqualTo(tiles.TileCount);
        Rect[] exclusions =
        [
            stage.InputCard.LastLogoPaint,
            stage.LastLayout.Card,
            stage.InputCard.LastModelPaint,
            stage.InputCard.LastHintsPaint,
        ];
        for (int i = 0; i < session.Images.Count; i++)
        {
            Rect tile = session.Images.PlacementAt(i).Cells;
            foreach (Rect overlay in exclusions)
            {
                if (overlay.Width > 0 && overlay.Height > 0)
                {
                    await Assert.That(Overlaps(tile, overlay)).IsFalse();
                }
            }

            for (int j = i + 1; j < session.Images.Count; j++)
            {
                await Assert.That(Overlaps(tile, session.Images.PlacementAt(j).Cells)).IsFalse();
            }
        }

        session.FlushFrame();
        await Assert.That(backend.Text).Contains("\u001B_Gf=100");
        backend.ResetForTests();

        tiles.Reset();
        stage.KittyAvailable = false;
        FillPaint(session.PaintBuffer, 'X', PackedColor.Rgb(210, 210, 210), PackedColor.Rgb(20, 25, 35));
        session.BeginFrame();
        session.FlushFrame();
        string handoff = Encoding.UTF8.GetString(backend.Writes[^1]);
        await Assert.That(handoff).Contains("\u001B_Ga=d,d=I");
        await Assert.That(session.Engine.FrontMatches(session.Back)).IsTrue();

        // Cell fallback path: no Kitty placement, scene cells still painted.
        var fallbackStage = new WelcomeStagePanel { SceneRenderer = new FakeSceneRenderer() };
        var fallbackBuffer = TestRender.Buffer(60, 20);
        fallbackStage.PaintStage(fallbackBuffer, area, frame, composer, input);
        var fallbackTiles = new WelcomeStageKittyTiles();
        fallbackTiles.Paint(session.Images, fallbackStage, frame, area, kittyEnabled: false);
        await Assert.That(fallbackTiles.TileCount).IsEqualTo(0);
        await Assert.That(TestRender.Art(fallbackBuffer)).Contains("▀");
    }

    private sealed class CornerPixelSceneRenderer : IWelcomeSceneRenderer
    {
        public IReadOnlyList<WelcomeSceneId> SceneIds { get; } = [WelcomeSceneId.BeaconHeart];

        public IWelcomeScene? GetScene(WelcomeSceneId id) => null;

        public void Render(Canvas canvas, WelcomeSceneId id, WelcomeSceneFrame frame)
        {
            Shapes.FillRect(canvas, new Engine.Rect(0, 0, canvas.Width, canvas.Height), 0xFF20_4030u);
            uint pixel = 0xFF00_0000u | (uint)(frame.TimeMs & 0xFF);
            Shapes.FillRect(canvas, new Engine.Rect(0, 0, 4, 4), pixel);
        }

        public IReadOnlyList<Engine.Rect> GetOverlayExclusions(WelcomeSceneId id) => [];
    }

    [Test]
    public async Task KittyTiles_ReuseCachedPayloads_ForUnchangedCanvasAndTiles()
    {
        ScreenSession session = NewSession(60, 20, out _);
        session.Images.Kind = InlineImageKind.KittyApc;
        session.Images.FrameBounds = new Rect(0, 0, 60, 20);
        var composer = new ComposerController();
        var stage = new WelcomeStagePanel
        {
            SceneRenderer = new CornerPixelSceneRenderer(),
            KittyAvailable = true,
        };
        var input = WelcomeInputProjection.Default with { ModelLine = "model: test" };
        var area = new Rect(0, 0, 60, 20);
        var tiles = new WelcomeStageKittyTiles();

        var frame0 = new WelcomeStageFrame(WelcomeSceneId.BeaconHeart, 0, ReducedMotion: false);
        session.BeginFrame();
        stage.PaintStage(session.PaintBuffer, area, frame0, composer, input);
        tiles.Paint(session.Images, stage, frame0, area, kittyEnabled: true);
        session.FlushFrame();
        int tileCount = tiles.TileCount;
        await Assert.That(tileCount).IsGreaterThan(1);
        await Assert.That(tiles.EncodedTileCount).IsEqualTo(tileCount);
        await Assert.That(tiles.ReusedTileCount).IsEqualTo(0);

        // Same 33 ms scene bucket: the canvas did not change, so every tile is reused.
        var frameSameBucket = frame0 with { TimeMs = 10 };
        session.BeginFrame();
        stage.PaintStage(session.PaintBuffer, area, frameSameBucket, composer, input);
        tiles.Paint(session.Images, stage, frameSameBucket, area, kittyEnabled: true);
        session.FlushFrame();
        await Assert.That(tiles.EncodedTileCount).IsEqualTo(0);
        await Assert.That(tiles.ReusedTileCount).IsEqualTo(tileCount);
        await Assert.That(tiles.TileCount).IsEqualTo(tileCount);

        // A new bucket changes only the 4x4 corner pixel; tiles not covering it reuse payloads.
        var frameChanged = frame0 with { TimeMs = 100 };
        session.BeginFrame();
        stage.PaintStage(session.PaintBuffer, area, frameChanged, composer, input);
        tiles.Paint(session.Images, stage, frameChanged, area, kittyEnabled: true);
        session.FlushFrame();
        await Assert.That(tiles.EncodedTileCount).IsGreaterThan(0);
        await Assert.That(tiles.EncodedTileCount).IsLessThan(tileCount);
        await Assert.That(tiles.ReusedTileCount).IsGreaterThan(0);
    }
}
