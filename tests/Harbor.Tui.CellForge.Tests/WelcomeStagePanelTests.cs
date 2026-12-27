using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Raster.Welcome.Scenes;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.App.Welcome;
using Harbor.Ui.Framework.Rendering.Widgets;
using EngineRect = Harbor.Tui.CellForge.Rendering.Rect;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Welcome stage: six scenes, layer effects under the overlay, fallback and perf.</summary>
[NotInParallel]
public sealed class WelcomeStagePanelTests
{
    [After(Test)]
    public void RestoreGlobals()
    {
        MotionPreference.SetOverrideForTests(false);
        HarborWordmark.SetOverrideForTests(null);
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private sealed class RecordingRenderer : IWelcomeSceneRenderer
    {
        public WelcomeSceneFrame LastFrame { get; private set; }
        public WelcomeSceneId LastId { get; private set; }
        public int RenderCount { get; private set; }

        public IReadOnlyList<WelcomeSceneId> SceneIds { get; } = [WelcomeSceneId.BeaconHeart];

        public IWelcomeScene? GetScene(WelcomeSceneId id) => null;

        public void Render(Canvas canvas, WelcomeSceneId id, WelcomeSceneFrame frame)
        {
            RenderCount++;
            LastId = id;
            LastFrame = frame;
            uint lagoon = frame.ReducedMotion ? 0xFF10_2030u : 0xFF20_4030u;
            Shapes.FillRect(canvas, new EngineRect(0, 0, canvas.Width, canvas.Height), lagoon);
            Shapes.FillRect(
                canvas,
                new EngineRect(0, 0, canvas.Width, Math.Max(1, canvas.Height / 2)),
                0xFF30_5060u);
        }

        public IReadOnlyList<EngineRect> GetOverlayExclusions(WelcomeSceneId id) => [];
    }

    private static ScreenBuffer PaintStage(
        WelcomeStagePanel panel,
        int w,
        int h,
        WelcomeSceneId scene,
        long timeMs,
        bool reduced,
        ComposerController? composer = null,
        CellFallbackMode mode = CellFallbackMode.HalfBlock,
        WelcomeInputProjection? input = null)
    {
        var buffer = TestRender.Buffer(w, h);
        var frame = new WelcomeStageFrame(scene, timeMs, reduced, mode);
        panel.PaintStage(
            buffer,
            new Rect(0, 0, w, h),
            frame,
            composer ?? new ComposerController(),
            input ?? WelcomeInputProjection.Default);
        return buffer;
    }

    private static bool CellsEqual(ScreenBuffer a, ScreenBuffer b, Rect rect)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                Cell ca = a.Get(x, y);
                Cell cb = b.Get(x, y);
                if (ca.Rune != cb.Rune || ca.Fg != cb.Fg || ca.Bg != cb.Bg || ca.Flags != cb.Flags || ca.Width != cb.Width)
                {
                    return false;
                }
            }
        }

        return true;
    }

    [Test]
    public async Task SixScenes_RenderDistinctFrames()
    {
        var arts = new List<string>();
        foreach (WelcomeSceneId scene in Enum.GetValues<WelcomeSceneId>())
        {
            var panel = new WelcomeStagePanel();
            var input = WelcomeInputProjection.Default with { ModelLine = "model-x" };
            ScreenBuffer buffer = PaintStage(panel, 120, 36, scene, 1000, reduced: false, input: input);
            await Assert.That(panel.Visible).IsTrue();
            await Assert.That(panel.LastSceneId).IsEqualTo(scene);
            arts.Add(GridDump.Cells(buffer));
        }

        await Assert.That(arts.Distinct().Count()).IsEqualTo(6);
    }

    [Test]
    public async Task Stage_CenteredCardLogoOnlyNoTagline()
    {
        foreach ((int w, int h) in new[] { (80, 24), (120, 36), (160, 50) })
        {
            var panel = new WelcomeStagePanel();
            var input = WelcomeInputProjection.Default with { ModelLine = "model-x · idle" };
            var composer = new ComposerController();
            composer.Buffer.InsertText("hi");
            ScreenBuffer buffer = PaintStage(panel, w, h, WelcomeSceneId.SealNightTide, 500, reduced: false, composer, input: input);
            WelcomeOverlayLayout layout = panel.LastLayout;
            int left = layout.Card.X;
            int right = w - layout.Card.Right;
            await Assert.That(Math.Abs(left - right) <= 1).IsTrue();
            await Assert.That(layout.Logo.Bottom <= layout.Card.Y).IsTrue();
            string art = TestRender.Art(buffer);
            if (layout.Logo.Width >= HarborWordmark.MinimumWidth
                && layout.Logo.Height >= HarborWordmark.MinimumHeight)
            {
                await Assert.That(art).DoesNotContain("HARBOR");
                Rect logoPaint = panel.InputCard.LastLogoPaint;
                await Assert.That(logoPaint.Width).IsEqualTo(layout.Logo.Width);
                await Assert.That(logoPaint.Height).IsEqualTo(layout.Logo.Height);
                await Assert.That(logoPaint.X >= layout.Logo.X && logoPaint.Right <= layout.Logo.Right).IsTrue();
                await Assert.That(logoPaint.Y >= layout.Logo.Y && logoPaint.Bottom <= layout.Logo.Bottom).IsTrue();
                bool halfBlock = false;
                for (int y = logoPaint.Y; y < logoPaint.Bottom; y++)
                {
                    for (int x = logoPaint.X; x < logoPaint.Right; x++)
                    {
                        int rune = buffer.Get(x, y).Rune;
                        halfBlock |= rune == 0x2588 || rune == 0x2580 || rune == 0x2584;
                    }
                }

                await Assert.That(halfBlock).IsTrue();
            }
            else
            {
                await Assert.That(art).Contains("HARBOR");
            }

            await Assert.That(art).Contains("hi");
            await Assert.That(art).DoesNotContain("Welcome to Harbor");
            await Assert.That(art).DoesNotContain("modular AI");
        }
    }

    [Test]
    public async Task PixelWordmark_LastLogoPaint_StaysInsideLogoExclusion_AndReducedMotionIsStable()
    {
        var composer = new ComposerController();
        var panel = new WelcomeStagePanel();
        ScreenBuffer first = PaintStage(panel, 150, 40, WelcomeSceneId.BeaconHeart, 1000, reduced: true, composer);
        ScreenBuffer second = PaintStage(panel, 150, 40, WelcomeSceneId.BeaconHeart, 9876, reduced: true, composer);
        WelcomeOverlayLayout layout = panel.LastLayout;
        Rect logo = panel.InputCard.LastLogoPaint;
        await Assert.That(logo.Width).IsEqualTo(42);
        await Assert.That(logo.Height).IsEqualTo(4);
        await Assert.That(logo.X >= layout.Logo.X && logo.Right <= layout.Logo.Right).IsTrue();
        await Assert.That(logo.Y >= layout.Logo.Y && logo.Bottom <= layout.Logo.Bottom).IsTrue();
        await Assert.That(CellsEqual(first, second, logo)).IsTrue();

        IReadOnlyList<Rect> exclusions = panel.GetOverlayExclusions(new Rect(0, 0, 150, 40), composer);
        await Assert.That(exclusions[0]).IsEqualTo(layout.Logo);
        await Assert.That(logo.X >= exclusions[0].X && logo.Right <= exclusions[0].Right).IsTrue();
        await Assert.That(logo.Y >= exclusions[0].Y && logo.Bottom <= exclusions[0].Bottom).IsTrue();
    }

    [Test]
    public async Task PostFx_NeverTouchesOverlayCells()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("draft text");

        var clean = new WelcomeStagePanel();
        ScreenBuffer cleanBuffer = PaintStage(clean, 120, 36, WelcomeSceneId.BeaconHeart, 1234, reduced: false, composer);

        var glitched = new WelcomeStagePanel();
        glitched.Layers.SetEnabled(WelcomeLayerId.PostFx, true);
        glitched.Layers.SetIntensity(WelcomeLayerId.PostFx, 1f);
        ScreenBuffer glitchBuffer = PaintStage(glitched, 120, 36, WelcomeSceneId.BeaconHeart, 1234, reduced: false, composer);

        WelcomeOverlayLayout layout = glitched.LastLayout;
        await Assert.That(CellsEqual(cleanBuffer, glitchBuffer, layout.Stack)).IsTrue();
        await Assert.That(CellsEqual(cleanBuffer, glitchBuffer, new Rect(0, 0, 120, 36))).IsFalse();
    }

    [Test]
    public async Task PostFx_NeverTouchesMascotCells()
    {
        var composer = new ComposerController();
        var clean = new WelcomeStagePanel();
        ScreenBuffer cleanBuffer = PaintStage(clean, 150, 40, WelcomeSceneId.BeaconHeart, 1234, reduced: false, composer);

        var glitched = new WelcomeStagePanel();
        glitched.Layers.SetEnabled(WelcomeLayerId.PostFx, true);
        glitched.Layers.SetIntensity(WelcomeLayerId.PostFx, 1f);
        ScreenBuffer glitchBuffer = PaintStage(glitched, 150, 40, WelcomeSceneId.BeaconHeart, 1234, reduced: false, composer);

        EngineRect cells = new BeaconHeartScene().GetMascotCellRect(150, 40);
        var mascot = new Rect(cells.X, cells.Y, cells.Width, cells.Height);
        await Assert.That(CellsEqual(cleanBuffer, glitchBuffer, mascot)).IsTrue();
    }

    [Test]
    public async Task ReducedMotion_HoldsFrameConstantAcrossTime()
    {
        var panel = new WelcomeStagePanel();
        panel.Layers.SetEnabled(WelcomeLayerId.PostFx, true);
        panel.Layers.SetIntensity(WelcomeLayerId.PostFx, 1f);
        var composer = new ComposerController();
        ScreenBuffer a = PaintStage(panel, 120, 36, WelcomeSceneId.HermitSignal, 1000, reduced: true, composer);
        ScreenBuffer b = PaintStage(panel, 120, 36, WelcomeSceneId.HermitSignal, 9876, reduced: true, composer);
        await Assert.That(GridDump.Cells(b)).IsEqualTo(GridDump.Cells(a));
        await Assert.That(panel.Layers.PostFxActive(reducedMotion: true)).IsFalse();
    }

    [Test]
    public async Task LayerZero_RootIdentityAndSceneRootOffPlainCanvas()
    {
        var composer = new ComposerController();
        var zeroed = new WelcomeStagePanel();
        foreach (WelcomeLayerId id in WelcomeLayerStack.PaintOrder)
        {
            if (id is WelcomeLayerId.SceneRoot or WelcomeLayerId.Overlay)
            {
                continue;
            }

            zeroed.Layers.SetIntensity(id, 0f);
        }

        zeroed.Layers.SetEnabled(WelcomeLayerId.Overlay, false);
        ScreenBuffer zeroBuffer = PaintStage(zeroed, 100, 30, WelcomeSceneId.DrownedKeeper, 777, reduced: false, composer);

        var rootOff = new WelcomeStagePanel();
        rootOff.Layers.SetEnabled(WelcomeLayerId.SceneRoot, false);
        rootOff.Layers.SetEnabled(WelcomeLayerId.Overlay, false);
        ScreenBuffer plain = PaintStage(rootOff, 100, 30, WelcomeSceneId.DrownedKeeper, 777, reduced: false, composer);

        await Assert.That(GridDump.Cells(zeroBuffer)).IsNotEqualTo(GridDump.Cells(plain));
        await Assert.That(PackedColor.FromRaw(plain.Get(0, 0).Bg)).IsEqualTo(ChatPalette.Bg);
        bool anyHalfBlock = false;
        for (int y = 0; y < plain.Rows; y++)
        {
            for (int x = 0; x < plain.Cols; x++)
            {
                int rune = plain.Get(x, y).Rune;
                anyHalfBlock |= rune == 0x2580 || rune == 0x2584;
            }
        }

        await Assert.That(anyHalfBlock).IsFalse();
    }

    [Test]
    public async Task CellFallback_HalfBlockAndBraillePaths()
    {
        var half = new WelcomeStagePanel();
        ScreenBuffer halfBuffer = PaintStage(half, 90, 28, WelcomeSceneId.BosunNightWatch, 300, reduced: false, mode: CellFallbackMode.HalfBlock);
        bool sawHalf = false;
        for (int y = 0; y < halfBuffer.Rows; y++)
        {
            for (int x = 0; x < halfBuffer.Cols; x++)
            {
                int rune = halfBuffer.Get(x, y).Rune;
                sawHalf |= rune == 0x2580 || rune == 0x2584;
            }
        }

        await Assert.That(sawHalf).IsTrue();

        var braille = new WelcomeStagePanel();
        ScreenBuffer brailleBuffer = PaintStage(braille, 90, 28, WelcomeSceneId.BosunNightWatch, 300, reduced: false, mode: CellFallbackMode.Braille);
        bool sawBraille = false;
        for (int y = 0; y < brailleBuffer.Rows; y++)
        {
            for (int x = 0; x < brailleBuffer.Cols; x++)
            {
                int rune = brailleBuffer.Get(x, y).Rune;
                sawBraille |= rune is >= 0x2801 and <= 0x28FF;
            }
        }

        await Assert.That(sawBraille).IsTrue();
    }

    [Test]
    public async Task FakeRenderer_ReceivesSceneFrameIntensitiesAndClock()
    {
        var fake = new RecordingRenderer();
        var panel = new WelcomeStagePanel { SceneRenderer = fake };
        panel.Layers.SetIntensity(WelcomeLayerId.LightBeamFog, 0.25f);
        panel.Layers.SetIntensity(WelcomeLayerId.Particles, 0.5f);
        var composer = new ComposerController();
        ScreenBuffer buffer = PaintStage(panel, 80, 24, WelcomeSceneId.Transmission01, 4242, reduced: true, composer);

        await Assert.That(fake.LastId).IsEqualTo(WelcomeSceneId.Transmission01);
        await Assert.That(fake.LastFrame.ReducedMotion).IsTrue();
        await Assert.That(fake.LastFrame.TimeMs).IsEqualTo(0L);
        await Assert.That(fake.LastFrame.Layers.Light).IsEqualTo(0.25f);
        await Assert.That(fake.LastFrame.Layers.Particles).IsEqualTo(0.5f);
        await Assert.That(fake.LastFrame.MascotCandidate).IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(TestRender.Art(buffer)).Contains("HARBOR");
    }

    [Test]
    public async Task OverlayExclusions_MatchLayoutAndAvoidMascotZone()
    {
        var panel = new WelcomeStagePanel();
        var composer = new ComposerController();
        _ = PaintStage(panel, 150, 40, WelcomeSceneId.HermitSignal, 100, reduced: false, composer);
        IReadOnlyList<Rect> exclusions = panel.GetOverlayExclusions(new Rect(0, 0, 150, 40), composer);
        await Assert.That(exclusions.Count).IsEqualTo(4);
        await Assert.That(exclusions[1]).IsEqualTo(panel.LastLayout.Card);

        // Hermit mascot placement in design pixels (747 by 412), scaled to cells.
        var mascot = new Rect(
            (582 * 150) / 747,
            (246 * 40) / 412,
            (140 * 150) / 747,
            (94 * 40) / 412);
        foreach (Rect rect in exclusions)
        {
            bool overlaps = rect.X < mascot.Right && mascot.X < rect.Right
                && rect.Y < mascot.Bottom && mascot.Y < rect.Bottom;
            await Assert.That(overlaps).IsFalse();
        }
    }

    [Test]
    public async Task OverlayExclusions_SmallTerminal_AvoidsHermitAndDrownedProps()
    {
        var composer = new ComposerController();
        var area = new Rect(0, 0, 100, 30);
        IReadOnlyList<Rect> exclusions = new WelcomeStagePanel().GetOverlayExclusions(area, composer);
        await Assert.That(exclusions.Count).IsEqualTo(4);

        IWelcomeScene[] scenes = [new HermitSignalScene(), new DrownedKeeperScene()];
        foreach (IWelcomeScene scene in scenes)
        {
            EngineRect cells = ((IWelcomeMascotProtection)scene).GetMascotCellRect(100, 30);
            var prop = new Rect(cells.X, cells.Y, cells.Width, cells.Height);
            foreach (Rect rect in exclusions)
            {
                bool overlaps = rect.X < prop.Right && prop.X < rect.Right
                    && rect.Y < prop.Bottom && prop.Y < rect.Bottom;
                await Assert.That(overlaps).IsFalse().Because($"{scene.Label} prop {prop} overlaps {rect}");
            }
        }
    }

    [Test]
    public async Task KittyActive_ReusesCachedSceneCellsAcrossTime()
    {
        var fake = new RecordingRenderer();
        var panel = new WelcomeStagePanel { SceneRenderer = fake, KittyAvailable = true };
        var composer = new ComposerController();
        _ = PaintStage(panel, 80, 24, WelcomeSceneId.BeaconHeart, 100, reduced: false, composer);
        _ = PaintStage(panel, 80, 24, WelcomeSceneId.BeaconHeart, 2500, reduced: false, composer);
        await Assert.That(fake.RenderCount).IsEqualTo(1);

        panel.KittyAvailable = false;
        _ = PaintStage(panel, 80, 24, WelcomeSceneId.BeaconHeart, 2600, reduced: false, composer);
        await Assert.That(fake.RenderCount).IsEqualTo(2);
    }

    [Test]
    public async Task KittyDisabledOverlayFallback_RendersSceneCellsOnEachTimeStep()
    {
        var fake = new RecordingRenderer();
        var panel = new WelcomeStagePanel { SceneRenderer = fake, KittyAvailable = true };
        var composer = new ComposerController();
        _ = PaintStage(panel, 80, 24, WelcomeSceneId.BeaconHeart, 100, reduced: false, composer);
        await Assert.That(fake.RenderCount).IsEqualTo(1);

        // An overlay hides the Kitty tiles: the cell fallback is visible and
        // must keep advancing with the clock instead of staying cached.
        panel.KittyAvailable = false;
        _ = PaintStage(panel, 80, 24, WelcomeSceneId.BeaconHeart, 200, reduced: false, composer);
        _ = PaintStage(panel, 80, 24, WelcomeSceneId.BeaconHeart, 300, reduced: false, composer);
        await Assert.That(fake.RenderCount).IsEqualTo(3);
    }

    [Test]
    public async Task SteadyPaint_SameFrame_IsAllocationFree()
    {
        var panel = new WelcomeStagePanel();
        var input = WelcomeInputProjection.Default with { ModelLine = "model-x · idle" };
        var composer = new ComposerController();
        composer.Buffer.InsertText("steady draft");
        var buffer = TestRender.Buffer(120, 36);
        var area = new Rect(0, 0, 120, 36);
        var frame = new WelcomeStageFrame(WelcomeSceneId.SealNightTide, 2000, ReducedMotion: false);
        for (int i = 0; i < 12; i++)
        {
            panel.PaintStage(buffer, area, frame, composer, input);
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++)
        {
            panel.PaintStage(buffer, area, frame, composer, input);
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        await Assert.That(after - before).IsEqualTo(0);
    }
}


