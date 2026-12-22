using CSharpFunctionalExtensions;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public sealed class MascotBrandIntegrationTests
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

    private static ChatScreen BuildPanel(MascotCandidateId candidate, int cols = 140, int rows = 40)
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
        panel.Pack = MascotPack.ForCandidate(candidate);
        panel.Candidate = candidate;
        panel.ColorModeOverride = MascotColorMode.TrueColor;
        panel.NowMs = 1000;
        panel.WindowFocused = true;
        screen.Tree.Solve(cols, rows);
        return screen;
    }

    [Test]
    public async Task CandidateEnvironment_ResolvesSealDefaultAndAllThreeCandidates()
    {
        await Assert.That(MascotEnvironment.ResolveCandidate(_ => null)).IsEqualTo(MascotCandidateId.HarborSeal);
        await Assert.That(MascotEnvironment.ResolveCandidate(k => k == MascotEnvironment.CandidateVariable ? "portopus" : null))
            .IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotEnvironment.ResolveCandidate(k => k == MascotEnvironment.CandidateVariable ? "beacon-buoy" : null))
            .IsEqualTo(MascotCandidateId.BeaconBuoy);
        await Assert.That(MascotEnvironment.ResolveCandidate(k => k == MascotEnvironment.CandidateVariable ? "unknown" : null))
            .IsEqualTo(MascotCandidateId.HarborSeal);
        await Assert.That(MascotCandidates.TryParse("seal", out MascotCandidateId seal)).IsTrue();
        await Assert.That(seal).IsEqualTo(MascotCandidateId.HarborSeal);
        await Assert.That(MascotCandidates.TryParse("nope", out _)).IsFalse();
        await Assert.That(MascotPack.BuiltIn.IsThreeD).IsFalse();
        await Assert.That(MascotPack.Seal.IsThreeD).IsTrue();
        await Assert.That(MascotPack.Portopus.ThreeDCandidate).IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotPack.BeaconBuoy.ThreeDCandidate).IsEqualTo(MascotCandidateId.BeaconBuoy);
    }

    [Test]
    public async Task Panel3D_RendersHalfBlocksForEachCandidate_AndStateChangesFrameHash()
    {
        var hashes = new List<ulong>();
        for (int i = 0; i < MascotCandidates.Count; i++)
        {
            var candidate = (MascotCandidateId)i;
            ChatScreen screen = BuildPanel(candidate);
            MascotPanel panel = screen.Mascot!;
            var buffer = TestRender.Buffer(140, 40);
            screen.Tree.PaintAll(buffer);
            screen.Tree.PaintAll(buffer);

            await Assert.That(panel.IsThreeD).IsTrue();
            await Assert.That(panel.VisualState).IsEqualTo(MascotVisualState.Idle);
            MascotEngine engine = panel.Engine ?? throw new InvalidOperationException("missing engine");
            ulong idleHash = engine.FrameHash;
            hashes.Add(idleHash);
            bool hasBlock = false;
            for (int y = panel.Mascot3DRect.Y; y < panel.Mascot3DRect.Bottom; y++)
            {
                for (int x = panel.Mascot3DRect.X; x < panel.Mascot3DRect.Right; x++)
                {
                    Cell cell = buffer.Get(x, y);
                    hasBlock |= cell.Rune is MascotCell.UpperHalfBlock or MascotCell.LowerHalfBlock or MascotCell.FullBlock;
                }
            }

            await Assert.That(hasBlock).IsTrue();

            panel.StateOverride = MascotVisualState.Approval;
            panel.NowMs += 85;
            screen.Tree.PaintAll(buffer);
            await Assert.That(panel.VisualState).IsEqualTo(MascotVisualState.Approval);
            await Assert.That(engine.FrameHash).IsNotEqualTo(idleHash);

            panel.StateOverride = MascotVisualState.Error;
            panel.NowMs += 85;
            screen.Tree.PaintAll(buffer);
            await Assert.That(panel.VisualState).IsEqualTo(MascotVisualState.Error);
            await Assert.That(panel.ActiveState).IsEqualTo("error");
        }

        await Assert.That(hashes.Distinct().Count()).IsEqualTo(MascotCandidates.Count);
    }

    [Test]
    public async Task Panel3D_MapsSignalsAndBoopDealWithIt()
    {
        ChatScreen screen = BuildPanel(MascotCandidateId.HarborSeal);
        MascotPanel panel = screen.Mascot!;
        var buffer = TestRender.Buffer(140, 40);
        screen.Tree.PaintAll(buffer);
        screen.Tree.PaintAll(buffer);

        panel.Reconnecting = true;
        panel.NowMs += 85;
        screen.Tree.PaintAll(buffer);
        await Assert.That(panel.VisualState).IsEqualTo(MascotVisualState.Reconnecting);
        panel.Reconnecting = false;

        MascotEngine engine = panel.Engine ?? throw new InvalidOperationException("missing engine");
        panel.ActiveSubagents = 2;
        panel.NowMs += 85;
        screen.Tree.PaintAll(buffer);
        await Assert.That(panel.VisualState).IsEqualTo(MascotVisualState.Subagents);
        await Assert.That(engine.OrbiterCount).IsEqualTo(2);
        panel.ActiveSubagents = 0;

        Rect rect = panel.Mascot3DRect;
        int cx = rect.X + (rect.Width / 2);
        int cy = rect.Y + (rect.Height / 2);
        panel.NowMs = 2000;
        panel.BoopCommand();
        await Assert.That(panel.DealWithItActive).IsTrue();
        panel.NowMs = 2000 + MascotEngine.DealWithItDurationMs - 1;
        await Assert.That(panel.DealWithItActive).IsTrue();
        panel.NowMs = 2000 + MascotEngine.DealWithItDurationMs;
        await Assert.That(panel.DealWithItActive).IsFalse();

        for (int click = 0; click < MascotEngine.FastClickCount; click++)
        {
            panel.NowMs = 5000 + (click * 100L);
            await Assert.That(panel.BoopAt(cx, cy)).IsTrue();
        }

        panel.NowMs = 5500;
        await Assert.That(panel.DealWithItActive).IsTrue();
    }

    [Test]
    public async Task Panel3D_PausesOffFocusAndReducedMotion_RendersStaticFrame()
    {
        ChatScreen screen = BuildPanel(MascotCandidateId.Portopus);
        MascotPanel panel = screen.Mascot!;
        var buffer = TestRender.Buffer(140, 40);
        for (int i = 0; i < 80; i++)
        {
            screen.Tree.PaintAll(buffer);
        }

        MascotEngine engine = panel.Engine ?? throw new InvalidOperationException("missing engine");
        panel.WindowFocused = false;
        string pausedBefore = GridDump.Cells(buffer);
        panel.NowMs += 5000;
        screen.Tree.PaintAll(buffer);
        await Assert.That(GridDump.Cells(buffer)).IsEqualTo(pausedBefore);
        await Assert.That(engine.Paused).IsTrue();

        MotionPreference.SetOverrideForTests(true);
        panel.WindowFocused = true;
        panel.NowMs += 85;
        screen.Tree.PaintAll(buffer);
        string reducedBefore = GridDump.Cells(buffer);
        panel.NowMs += 5000;
        screen.Tree.PaintAll(buffer);
        await Assert.That(GridDump.Cells(buffer)).IsEqualTo(reducedBefore);
        await Assert.That(engine.ReducedMotion).IsTrue();
    }

    [Test]
    public async Task Panel3D_SteadyPaint_IsAllocationFree()
    {
        ChatScreen screen = BuildPanel(MascotCandidateId.HarborSeal);
        MascotPanel panel = screen.Mascot!;
        var buffer = TestRender.Buffer(140, 40);
        for (int i = 0; i < 80; i++)
        {
            panel.NowMs += 85;
            panel.Paint(buffer);
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++)
        {
            panel.NowMs += 85;
            panel.Paint(buffer);
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        await Assert.That(after - before).IsEqualTo(0);
    }

    [Test]
    public async Task WelcomeSplash3D_RendersEachCandidateInsideTimelineRects()
    {
        var hashes = new HashSet<ulong>();
        for (int i = 0; i < MascotCandidates.Count; i++)
        {
            var candidate = (MascotCandidateId)i;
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
            var quips = new MascotQuips(MascotQuipMode.En, "en", MascotPack.ForCandidate(candidate));
            screen.Mascot!.Pack = MascotPack.ForCandidate(candidate);
            screen.Mascot.Quips = quips;
            WelcomeSplashPanel welcome = screen.Timeline.Welcome;
            welcome.Enabled = true;
            welcome.Pack = MascotPack.ForCandidate(candidate);
            welcome.Quips = quips;
            welcome.ColorModeOverride = MascotColorMode.TrueColor;
            welcome.WindowFocused = true;
            _ = quips.OnWelcome();
            screen.Tree.Solve(140, 40);
            var buffer = TestRender.Buffer(140, 40);
            screen.Tree.PaintAll(buffer);

            Rect timeline = screen.Timeline.Rect;
            await Assert.That(welcome.Visible).IsTrue();
            await Assert.That(welcome.IsThreeD).IsTrue();
            await Assert.That(welcome.FrameHash).IsNotNull();
            Rect[] rects = [welcome.HeaderRect, welcome.MascotRect, welcome.BubbleRect, welcome.CheatSheetRect];
            foreach (Rect rect in rects)
            {
                await Assert.That(rect.Width > 0 && rect.Height > 0).IsTrue();
                await Assert.That(rect.X >= timeline.X && rect.Right <= timeline.Right).IsTrue();
                await Assert.That(rect.Y >= timeline.Y && rect.Bottom <= timeline.Bottom).IsTrue();
            }

            for (int a = 0; a < rects.Length; a++)
            {
                for (int b = a + 1; b < rects.Length; b++)
                {
                    bool overlap = rects[a].X < rects[b].Right && rects[a].Right > rects[b].X
                        && rects[a].Y < rects[b].Bottom && rects[a].Bottom > rects[b].Y;
                    await Assert.That(overlap).IsFalse();
                }
            }

            _ = hashes.Add(welcome.FrameHash!.Value);
        }

        await Assert.That(hashes.Count).IsEqualTo(MascotCandidates.Count);
    }

    [Test]
    public async Task UiDebug_BrandFieldsPinCandidateStateColorTickAndBoop()
    {
        var scenario = new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            IncludeTabStrip: false,
            Mascot: "3d",
            Welcome: true,
            Quips: "en",
            QuipLocale: "en",
            Provider: "kilocode",
            Model: "test/model",
            MascotCandidate: "portopus",
            MascotState: "approval",
            MascotColor: "truecolor",
            MascotTick: 1000,
            Steps:
            [
                new UiDebugStep("frame"),
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "hello", "u1"),
                    new UiDebugMessage("assistant", "world", "a1"),
                ]),
                new UiDebugStep("tick", Ms: 300),
                new UiDebugStep("frame"),
            ]);
        using var session = new UiDebugSession(scenario);
        Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
        await Assert.That(result.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = result.Value;
        await Assert.That(frames.Count).IsEqualTo(2);
        UiDebugMascot splashMascot = frames[0].Status.Mascot ?? throw new InvalidOperationException("missing mascot");
        await Assert.That(splashMascot.Present).IsTrue();
        await Assert.That(splashMascot.Candidate).IsEqualTo("Portopus");
        await Assert.That(splashMascot.VisualState).IsEqualTo("Approval");
        await Assert.That(splashMascot.FrameHash).IsNotNull();
        await Assert.That(frames[0].Welcome?.Visible).IsTrue();
        await Assert.That(frames[0].Quip?.Visible).IsTrue();
        AssertNoOverlapWithChrome(frames[0]);
        await Assert.That(frames[1].Welcome?.Visible).IsFalse();
        await Assert.That(frames[1].Status.Mascot?.FrameHash).IsNotNull();
        AssertNoOverlapWithChrome(frames[1]);

        Result<Maybe<UiDebugSnapshot>> boopResult = session.Apply(new UiDebugStep("mascotstate", Name: ""));
        await Assert.That(boopResult.IsSuccess).IsTrue();
        boopResult = session.Apply(new UiDebugStep("boop"));
        await Assert.That(boopResult.IsSuccess).IsTrue();
        boopResult = session.Apply(new UiDebugStep("tick", Ms: 300));
        await Assert.That(boopResult.IsSuccess).IsTrue();
        boopResult = session.Apply(new UiDebugStep("frame"));
        await Assert.That(boopResult.IsSuccess).IsTrue();
        UiDebugMascot boopMascot = boopResult.Value.Value.Status.Mascot ?? throw new InvalidOperationException("missing mascot");
        await Assert.That(boopMascot.VisualState).IsEqualTo("Boop");
        await Assert.That(boopMascot.FrameHash).IsNotNull();
    }

    private static void AssertNoOverlapWithChrome(UiDebugSnapshot snapshot)
    {
        UiDebugQuip? quip = snapshot.Quip;
        if (quip is null || !quip.Visible)
        {
            return;
        }

        foreach (UiDebugPanel panel in snapshot.Panels)
        {
            if (!panel.Visible || panel.Kind is not ("sidebar" or "composer" or "status"))
            {
                continue;
            }

            bool overlap = quip.BubbleRect.X < panel.Rect.X + panel.Rect.Width
                && quip.BubbleRect.X + quip.BubbleRect.Width > panel.Rect.X
                && quip.BubbleRect.Y < panel.Rect.Y + panel.Rect.Height
                && quip.BubbleRect.Y + quip.BubbleRect.Height > panel.Rect.Y;
            if (overlap)
            {
                throw new InvalidOperationException($"quip bubble overlaps {panel.Kind}");
            }
        }
    }
}
