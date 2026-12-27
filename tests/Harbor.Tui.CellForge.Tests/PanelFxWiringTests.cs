using Harbor.Ui.App.State;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Entrance-motion wiring (HDS v1): timeline slide+fade, approval warn-glow
/// pulse, and the status-bar mode crossfade. All assertions run against
/// deterministic ticks — no wall clock anywhere.
/// </summary>
public class PanelFxWiringTests
{
    private static ScreenBuffer PaintTimeline(VirtualizedChatTimeline tl, int width, int height, long tick)
    {
        tl.CurrentTick = tick;
        _ = tl.PrepareFrame(width, height);
        var buffer = TestRender.Buffer(width, height);
        tl.Paint(buffer, new Rect(0, 0, width, height));
        return buffer;
    }

    [Test]
    public async Task FirstPaintOfInitialPopulate_IsSettled()
    {
        var tl = new VirtualizedChatTimeline();
        tl.EnableEntranceFx();
        tl.Append(new UserBlock("hello"));

        var buffer = PaintTimeline(tl, 40, 4, tick: 0);

        await Assert.That(TestRender.Art(buffer)).Contains("hello");
        // v2 YOU header sits at col 0 with the accent — no blending on cold screens.
        await Assert.That(buffer.Get(0, 0).Style.Fg).IsEqualTo(ChatPalette.Accent);
    }

    [Test]
    public async Task MidstreamAppend_Animates_ThenMatchesSettledBaseline()
    {
        var tl = new VirtualizedChatTimeline();
        tl.EnableEntranceFx();

        _ = PaintTimeline(tl, 40, 6, tick: 0);   // first frame → hasPaintedFrame
        tl.Append(new UserBlock("late arrival"));
        tl.ScrollToEnd(6);

        ScreenBuffer animating = PaintTimeline(tl, 40, 6, tick: 5);
        ScreenBuffer settled = PaintTimeline(tl, 40, 6, tick: 99);

        // Mid-slide tick: SlideMaxRows=2 over SlideFrames=18 — tick 5 gives
        // offset 1, so the v2 block (YOU header + body + gap) still shows its
        // body while shifted (motion visible, alpha < 1). Tick 1 would clip
        // everything but the header (offset 2 of 3 rows).
        string animArt = TestRender.Art(animating);
        string settledArt = TestRender.Art(settled);

        await Assert.That(animArt).Contains("late arrival");
        await Assert.That(settledArt).Contains("late arrival");
        await Assert.That(animArt).IsNotEqualTo(settledArt); // motion is visible mid-flight

        // Settled grid must equal a no-FX timeline rendered from the same content.
        var plainTl = new VirtualizedChatTimeline();
        _ = PaintTimeline(plainTl, 40, 6, tick: 0);
        plainTl.Append(new UserBlock("late arrival"));
        plainTl.ScrollToEnd(6);
        ScreenBuffer baseline = PaintTimeline(plainTl, 40, 6, tick: 99);

        await Assert.That(TestRender.Art(baseline)).IsEqualTo(settledArt);
    }

    [Test]
    public async Task RunningEntranceFade_DoesNotPaintPanelBackgroundRectangles()
    {
        var tl = new VirtualizedChatTimeline();
        tl.EnableEntranceFx();
        _ = PaintTimeline(tl, 40, 6, tick: 0);
        tl.Append(new UserBlock("late arrival"));
        tl.ScrollToEnd(6);

        ScreenBuffer animating = PaintTimeline(tl, 40, 6, tick: 1);
        bool sawCanvas = false;
        var wrongBackgrounds = new List<string>();
        for (int y = 0; y < animating.Rows; y++)
        {
            for (int x = 0; x < animating.Cols; x++)
            {
                var bg = animating.Get(x, y).Style.Bg;
                if (bg.IsDefault)
                {
                    continue;
                }

                if (bg == ChatPalette.Bg)
                {
                    sawCanvas = true;
                    continue;
                }

                wrongBackgrounds.Add($"({x},{y})={bg}");
            }
        }

        await Assert.That(sawCanvas).IsTrue();
        await Assert.That(string.Join(" ", wrongBackgrounds)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Replace_DropsOldEntranceTracking()
    {
        // #1110 pool-leak row: _entranceStarts is keyed by block reference, so
        // a Replace that never removes the old key pins the dead block and
        // grows without bound (one entry per streamed retry/replace).
        var tl = new VirtualizedChatTimeline();
        tl.EnableEntranceFx();

        _ = PaintTimeline(tl, 40, 6, tick: 0);   // first frame → hasPaintedFrame
        var live = new UserBlock("streaming...");
        tl.Append(live);
        await Assert.That(tl.EntranceTrackedCountForTests).IsEqualTo(1);

        tl.Replace(live, new UserBlock("done"));
        await Assert.That(tl.EntranceTrackedCountForTests).IsEqualTo(0);
    }

    [Test]
    public async Task ReplaceLast_DropsOldEntranceTracking()
    {
        // Same leak through the tail-swap path StreamCoalescer uses to commit
        // the live slot (StartStream retry swap / FinishStreamNow).
        var tl = new VirtualizedChatTimeline();
        tl.EnableEntranceFx();

        _ = PaintTimeline(tl, 40, 6, tick: 0);   // first frame → hasPaintedFrame
        tl.Append(new UserBlock("streaming..."));
        await Assert.That(tl.EntranceTrackedCountForTests).IsEqualTo(1);

        tl.ReplaceLast(new UserBlock("done"));
        await Assert.That(tl.EntranceTrackedCountForTests).IsEqualTo(0);
    }

    [Test]
    public async Task WarnPulse_OscillatesHeaderTone_AndClearsOnDecision()
    {
        var gate = new ApprovalGateView("bash", "ls -la /tmp");

        CellStyle HeaderAt(long tick)
        {
            var buffer = TestRender.Buffer(30, 4);
            gate.Paint(TestRender.Ctx(buffer, tick));
            return buffer.Get(0, 0).Style;
        }

        var plainWarning = new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold);
        gate.BeginWarnPulse(birthTick: 100);

        await Assert.That(HeaderAt(100 + (PanelFx.PulseFrames / 4)) == plainWarning).IsTrue(); // sine peak ≈ full glow
        await Assert.That(HeaderAt(100 + (PanelFx.PulseFrames / 2) - 1).Fg != ChatPalette.Warning).IsTrue(); // trough dims

        _ = gate.TryDecide(ApprovalChoice.Approve);
        await Assert.That(HeaderAt(100 + PanelFx.PulseFrames) == ChatPalette.Dim).IsTrue(); // stamped → dim, glow off
    }

    [Test]
    public async Task StatusBar_Crossfades_OnModeFlip_AndSettles()
    {
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Running };
        status.SetContext(1000, 10_000);

        var screen = ChatScreen.Build(new ComposerController(), status);
        var buffer = TestRender.Buffer(60, 20);
        screen.Tree.Solve(60, 20);

        Frame(screen, buffer);
        status.Mode = StatusBarMode.AwaitingApproval;   // flip mid-stream
        Frame(screen, buffer);                          // crossfade frame 1
        string duringCrossfade = TestRender.Art(buffer);

        for (int i = 0; i < PanelFx.FadeFrames + 2; i++)
        {
            Frame(screen, buffer);
        }

        await Assert.That(duringCrossfade.Length > 0).IsTrue();
        await Assert.That(TestRender.Art(buffer)).Contains("awaiting approval");
    }

    private static void Frame(ChatScreen screen, ScreenBuffer buffer)
    {
        foreach (var p in screen.Tree.Panels)
        {
            p.Paint(buffer);
        }
    }
}
