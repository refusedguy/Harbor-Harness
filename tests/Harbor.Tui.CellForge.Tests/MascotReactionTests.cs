using Harbor.Abstractions.Events;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;
using Harbor.TestKit;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Event reactions (mascot-brand T3): error blink, success bounce, approval
/// wiggle — short overlay sequences that override the mood frames, tinted by
/// event accent, played exactly once per signal. Deterministic ticks only.
/// <para>
/// The tint asserts end in an exact <c>buffer.Get(x, y).Style ==
/// ChatPalette.ToolError</c>: the left side is a cell painted at one instant,
/// the right side is read from a process-wide static catalog that
/// <c>TerminalColorPalette.Apply</c> re-publishes. Two things keep that
/// comparison honest, and this header used to name only the first — the one that
/// did nothing.
/// </para>
/// <para>
/// 1. <b>The catalog is pinned</b> (<c>ChatPalette.PinFrame</c>) across each
/// paint-and-read, so both sides of the equality resolve against a single
/// projection even when a theme is published mid-test. This is the class's own
/// protection; it does not depend on what a neighbour happens to be doing.
/// See <c>BlinkTint_IgnoresAThemePublishedMidTest</c> for the reproduction.
/// </para>
/// <para>
/// 2. <b>Every palette mutator is keyless.</b> <see cref="TerminalColorPalette" />
/// writers carry bare <c>[NotInParallel]</c> — the only form that is a global
/// lock — so they exclude every other test, keyed or not.
/// </para>
/// <para>
/// The <c>"pty"</c> key this class used to carry belonged to neither. The
/// deleted sentence claimed it serialized the class "under the same key as the
/// theme tests"; the theme tests have not carried <c>"pty"</c> since #703, and
/// a named key is a mutex over same-key peers only, so it could not have kept a
/// theme swap off this class even when they did. The key is gone; the honest
/// description of the arrangement is above. Semantics of the attribute forms:
/// docs/TEST_PATTERNS.md.
/// </para>
/// </summary>
// #891: bare [NotInParallel] = one test at a time GLOBALLY, replacing the
// ("pty") key this class used to carry. The key could not do the job the header
// claimed for it — a named key is a mutex over same-key peers only, and no
// palette mutator in this assembly has carried ("pty") since #703 — but that
// was harmless while the class only READ the catalog. It no longer only reads:
// BlinkTint_IgnoresAThemePublishedMidTest calls TerminalColorPalette.Apply
// itself, so the class is a process-global writer and must take the one form
// that is a global lock. A keyed writer is exactly the #720 defect #820 undid.
[NotInParallel]
public class MascotReactionTests
{
    /// <summary>Restores the two process-wide things this class now touches.
    /// The palette pin is <c>[ThreadStatic]</c> and TUnit reuses threads, so a
    /// test that ever ended up holding one would hand it to whichever test lands
    /// on that thread next. Both are released in a <c>finally</c> as well; this
    /// is the belt to the braces, matching ThemeSwitchTests and HotSwapTests.
    /// </summary>
    [After(Test)]
    public void RestoreDefaultTheme()
    {
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private static (ChatScreen Screen, ScreenBuffer Buffer) BuildFooterScreen(int cols = 120, int rows = 8)
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(composer, status, includeSidebar: false);
        var buffer = TestRender.Buffer(cols, rows);
        screen.Tree.Solve(cols, rows);
        return (screen, buffer);
    }

    [Test]
    public async Task ErrorBlink_PlaysThreeFrames_ThenMoodResumes()
    {
        var (screen, buffer) = BuildFooterScreen();
        var status = screen.Status.Vm;

        _ = ScreenFixtures.PaintLastFrame(screen, buffer, 1); // settle, tick 1

        status.SignalMascot(MascotReaction.ErrorBlink);
        string f0 = ScreenFixtures.PaintLastFrame(screen, buffer, 1); // notify tick — frame 0
        await Assert.That(f0).Contains(AmbientMascot.ErrorBlinkFrames[0]);

        string f1 = ScreenFixtures.PaintLastFrame(screen, buffer, MascotDirector.ReactionFrameTicks);
        await Assert.That(f1).Contains(AmbientMascot.ErrorBlinkFrames[1]);

        string f2 = ScreenFixtures.PaintLastFrame(screen, buffer, MascotDirector.ReactionFrameTicks);
        await Assert.That(f2).Contains(AmbientMascot.ErrorBlinkFrames[2]);

        string after = ScreenFixtures.PaintLastFrame(screen, buffer, MascotDirector.ReactionFrameTicks); // expiry tick (11)
        await Assert.That(after).DoesNotContain(AmbientMascot.ErrorBlinkFrames[0]);
        await Assert.That(after).DoesNotContain(AmbientMascot.ErrorBlinkFrames[2]);
        await Assert.That(after).Contains(AmbientMascot.IdleFrames[11 % AmbientMascot.IdleFrames.Length]);
    }

    [Test]
    public async Task Blink_TintsMascot_WithEventAccent()
    {
        var (screen, buffer) = BuildFooterScreen();
        var status = screen.Status.Vm;

        // #891: pin the catalog across the paint AND the read, so both sides of
        // the equality below resolve against one projection. Unpinned, this
        // compares a buffer cell painted under one catalog against a global
        // that a concurrent TerminalColorPalette.Apply may already have
        // replaced — the flake #703 recorded on four unrelated PRs.
        ChatPalette.PinFrame();
        try
        {
            _ = ScreenFixtures.PaintLastFrame(screen, buffer, 1);
            status.SignalMascot(MascotReaction.ErrorBlink);
            _ = ScreenFixtures.PaintLastFrame(screen, buffer, 1); // notify paint — settled tint

            // The '(' of the blink face sits at the trailing edge of the status row.
            int x = screen.Status.Rect.Right - AmbientMascot.Width(AmbientMascot.ErrorBlinkFrames[0]);
            int y = screen.Status.Rect.Y;
            await Assert.That(buffer.Get(x, y).Style.Fg == ChatPalette.ToolError.Fg
                && buffer.Get(x, y).Style.Attrs == ChatPalette.ToolError.Attrs).IsTrue();
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }
    }

    [Test]
    public async Task SuccessBounce_PlaysThreeFrames_ThenMoodResumes()
    {
        var (screen, buffer) = BuildFooterScreen();
        var status = screen.Status.Vm;

        _ = ScreenFixtures.PaintLastFrame(screen, buffer, 1);
        status.SignalMascot(MascotReaction.SuccessBounce);

        string f0 = ScreenFixtures.PaintLastFrame(screen, buffer, 1);
        await Assert.That(f0).Contains(AmbientMascot.SuccessBounceFrames[0]);

        string f1 = ScreenFixtures.PaintLastFrame(screen, buffer, MascotDirector.ReactionFrameTicks);
        await Assert.That(f1).Contains(AmbientMascot.SuccessBounceFrames[1]);

        string after = ScreenFixtures.PaintLastFrame(screen, buffer, 2 * MascotDirector.ReactionFrameTicks);
        await Assert.That(after).DoesNotContain(AmbientMascot.SuccessBounceFrames[1]);
    }

    [Test]
    public async Task ApprovalWiggle_PlaysThreeFrames_ThenMoodResumes()
    {
        var (screen, buffer) = BuildFooterScreen();
        var status = screen.Status.Vm;

        _ = ScreenFixtures.PaintLastFrame(screen, buffer, 1);
        status.SignalMascot(MascotReaction.ApprovalWiggle);

        string f0 = ScreenFixtures.PaintLastFrame(screen, buffer, 1);
        await Assert.That(f0).Contains(AmbientMascot.ApprovalWiggleFrames[0]);

        string f1 = ScreenFixtures.PaintLastFrame(screen, buffer, MascotDirector.ReactionFrameTicks);
        await Assert.That(f1).Contains(AmbientMascot.ApprovalWiggleFrames[1]);

        string after = ScreenFixtures.PaintLastFrame(screen, buffer, 2 * MascotDirector.ReactionFrameTicks);
        await Assert.That(after).DoesNotContain(AmbientMascot.ApprovalWiggleFrames[0]);
    }

    [Test]
    public async Task ReactionBanks_AreEightCells_AndAsciiOnly()
    {
        foreach (var reaction in new[]
                 {
                     MascotReaction.ErrorBlink,
                     MascotReaction.SuccessBounce,
                     MascotReaction.ApprovalWiggle,
                 })
        {
            string[] faces = AmbientMascot.ReactionFramesOf(reaction);
            string[] ears = AmbientMascot.ReactionEars(reaction);
            string[] paws = AmbientMascot.ReactionPaws(reaction);

            await Assert.That(faces.Length).IsEqualTo(MascotDirector.ReactionFrames);
            await Assert.That(ears.Length).IsEqualTo(MascotDirector.ReactionFrames);
            await Assert.That(paws.Length).IsEqualTo(MascotDirector.ReactionFrames);

            for (int i = 0; i < faces.Length; i++)
            {
                await Assert.That(faces[i].Length).IsEqualTo(8);
                await Assert.That(ears[i].Length).IsEqualTo(8);
                await Assert.That(paws[i].Length).IsEqualTo(8);
                await Assert.That(faces[i].All(c => c < 128)).IsTrue();
                await Assert.That(ears[i].All(c => c < 128)).IsTrue();
                await Assert.That(paws[i].All(c => c < 128)).IsTrue();
            }
        }
    }

    [Test]
    public async Task Signal_IsConsumedExactlyOnce_ByTheRenderingPanel()
    {
        var (screen, buffer) = BuildFooterScreen();
        var status = screen.Status.Vm;

        status.SignalMascot(MascotReaction.ErrorBlink);
        _ = ScreenFixtures.PaintLastFrame(screen, buffer, 1); // panel consumed it

        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.None);
    }

    // #891: the non-vacuity proof for the pin added above, and a reproduction
    // of the flake it exists to prevent. Frame 0 is painted on the DARK
    // catalog; a theme is then published before the style is read back. Under
    // a pin both sides of `Style == ChatPalette.ToolError` resolve against ONE
    // projection and this holds. Delete the `PinFrame` call and it goes red:
    // the cell keeps DARK ink (Error #FF6B6B) while the right-hand side
    // resolves to the LIGHT catalog (Error #DC2626). No clock, no sleep, no
    // thread race — the swap is published by this test on purpose.
    [Test]
    public async Task BlinkTint_IgnoresAThemePublishedMidTest()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(composer, status, includeSidebar: false, mascotMode: MascotMode.Panel);
        var buffer = TestRender.Buffer(120, 24);
        screen.Tree.Solve(120, 24);
        var mascot = screen.Mascot!;

        bool errorTint;
        ChatPalette.PinFrame();
        try
        {
            mascot.Paint(buffer); // settle
            status.SignalMascot(MascotReaction.ErrorBlink);
            mascot.Paint(buffer); // frame 0, painted on the pinned DARK catalog

            // Publish mid-test. Harmless to a pinned reader, fatal to an
            // unpinned one — which is what these asserts used to be.
            TerminalColorPalette.Apply(HarborTheme.HarborLight);

            int x = mascot.Rect.X + 3;
            int y = mascot.Rect.Y + 1; // face row
            errorTint = buffer.Get(x, y).Style.Fg == ChatPalette.ToolError.Fg
                && buffer.Get(x, y).Style.Attrs == ChatPalette.ToolError.Attrs;
        }
        finally
        {
            ChatPalette.UnpinFrame();
            TerminalColorPalette.Apply(HarborTheme.HarborDark);
        }

        await Assert.That(errorTint).IsTrue();
    }

    [Test]
    public async Task PanelMode_Blink_ShowsFlatEars_AndTint()
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(composer, status, includeSidebar: false, mascotMode: MascotMode.Panel);
        var buffer = TestRender.Buffer(120, 24);
        screen.Tree.Solve(120, 24);
        var mascot = screen.Mascot!;

        // #891: same pin as Blink_TintsMascot_WithEventAccent — the style
        // equality at the end compares a painted cell against the global
        // catalog, so both sides must come from one projection.
        string art;
        bool errorTint;
        ChatPalette.PinFrame();
        try
        {
            mascot.Paint(buffer); // settle

            status.SignalMascot(MascotReaction.ErrorBlink);
            mascot.Paint(buffer); // notify paint — frame 0, settled tint

            art = TestRender.Art(buffer);
            int fx = mascot.Rect.X + 3;
            int fy = mascot.Rect.Y + 1; // face row
            errorTint = buffer.Get(fx, fy).Style.Fg == ChatPalette.ToolError.Fg
                && buffer.Get(fx, fy).Style.Attrs == ChatPalette.ToolError.Attrs;
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }

        await Assert.That(art).Contains(AmbientMascot.ErrorBlinkFrames[0]);
        await Assert.That(art).Contains(AmbientMascot.ReactionEars(MascotReaction.ErrorBlink)[0]);
        await Assert.That(errorTint).IsTrue();
    }

    [Test]
    public async Task Bridge_Events_ArmTheMatchingReactions()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        var status = new StatusViewModel();
        using var bridge = new ChatScreenBridge(bus, panel, status);

        await bus.PublishAsync(TestEvents.AgentStart());
        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.None);

        await bus.PublishAsync(TestEvents.AgentError());
        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.ErrorBlink);
        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.None);

        await bus.PublishAsync(TestEvents.AgentEnd()); // errored run — no bounce
        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.None);

        await bus.PublishAsync(TestEvents.AgentStart());
        await bus.PublishAsync(TestEvents.AgentEnd()); // clean run — bounce
        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.SuccessBounce);

        _ = bridge.BeginApprovalGate("bash", "ls -la /tmp");
        await Assert.That(status.ConsumeMascotSignal()).IsEqualTo(MascotReaction.ApprovalWiggle);
    }

    [Test]
    public async Task ReactionPaint_IsAllocationFree()
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(composer, status, includeSidebar: false, mascotMode: MascotMode.Panel);
        var buffer = TestRender.Buffer(120, 24);
        screen.Tree.Solve(120, 24);
        var mascot = screen.Mascot!;

        // Warmup: every reaction sequence (notify frame, held frames, blend
        // frames, expiry) plus mood blends — one-time tiered-JIT allocations
        // must stay out of the measured window.
        mascot.Paint(buffer);
        foreach (var reaction in new[]
                 {
                     MascotReaction.ErrorBlink,
                     MascotReaction.SuccessBounce,
                     MascotReaction.ApprovalWiggle,
                 })
        {
            status.SignalMascot(reaction);
            for (int i = 0; i < MascotDirector.ReactionFrames * MascotDirector.ReactionFrameTicks + 2; i++)
            {
                mascot.Paint(buffer);
            }
        }

        status.Phase = AgentPhase.Errored;
        for (int i = 0; i < 12; i++)
        {
            mascot.Paint(buffer);
        }

        status.Phase = AgentPhase.Auto;
        for (int i = 0; i < PanelFx.FadeFrames + 2; i++)
        {
            mascot.Paint(buffer);
        }

        GC.WaitForPendingFinalizers();

        // Declared before the measurement window — the array literal itself
        // would otherwise be counted against the zero-alloc budget.
        var reactions = new[]
        {
            MascotReaction.ErrorBlink,
            MascotReaction.SuccessBounce,
            MascotReaction.ApprovalWiggle,
        };

        var before = GC.GetAllocatedBytesForCurrentThread();
        const int iterations = 150;
        for (int i = 0; i < iterations; i++)
        {
            if (i % 15 == 0)
            {
                status.SignalMascot(reactions[(i / 15) % reactions.Length]);
            }

            mascot.Paint(buffer);
        }

        var after = GC.GetAllocatedBytesForCurrentThread();

        await Assert.That(after - before).IsEqualTo(0);
    }
}
