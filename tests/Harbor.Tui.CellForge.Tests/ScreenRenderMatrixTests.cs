using System.Text;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Core;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Zero-PTY screen render matrix at 80x24, 120x36 and 160x48: first-frame
/// output, clipping, chrome borders, mascot thresholds, scroll bounds and
/// steady-frame allocation. All global render state is pinned per test.
/// </summary>
[NotInParallel]
public class ScreenRenderMatrixTests
{
    private static readonly (int Cols, int Rows)[] Sizes =
    [
        (80, 24),
        (120, 36),
        (160, 48),
    ];

    [After(Test)]
    public void RestoreRenderGlobals()
    {
        ChatPalette.UnpinFrame();
        MascotModeEnv.SetOverrideForTests(null);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private static ChatScreen BuildScreen(
        int cols,
        int rows,
        bool chrome,
        MascotMode mascotMode,
        int blocks = 0,
        bool rich = true,
        bool scrollTop = false)
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("fix the parser|");
        var status = new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Running };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);

        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: true,
            mascotMode: mascotMode,
            timeProvider: new ManualTimeProvider(),
            enableEntranceFx: false,
            fixedTick: 0);
        if (chrome)
        {
            screen.Composer.ShowChrome = true;
            screen.Status.ShowChrome = true;
            screen.Timeline.Timeline.ShowSeparators = true;
        }

        screen.Tree.Solve(cols, rows);
        if (blocks > 0)
        {
            var timeline = screen.Timeline.Timeline;
            timeline.BudgetBytes = Math.Max(timeline.BudgetBytes, 16L << 20);
            for (int i = 0; i < blocks; i++)
            {
                timeline.Append(new UserBlock($"user prompt {i} asking for a parser fix in src/app.cs"));
                if (rich)
                {
                    timeline.Append(new AssistantMarkdownBlock($"## Answer {i}\n- alpha\n- beta\n`code` tail.\n"));
                }
            }

            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
            if (scrollTop)
            {
                timeline.ScrollToTop();
                _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
            }
        }

        return screen;
    }

    private static ScreenBuffer PaintDirect(ChatScreen screen, int cols, int rows, int frames = 1)
    {
        var buffer = TestRender.Buffer(cols, rows);
        ChatPalette.PinFrame();
        try
        {
            for (int i = 0; i < frames; i++)
            {
                screen.Tree.PaintAll(buffer);
            }
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }

        return buffer;
    }

    private static void PaintSessionFrame(ScreenSession session, ChatScreen screen)
    {
        screen.Tree.Solve(session.CurrentCols, session.CurrentRows);
        var timeline = screen.Timeline.Timeline;
        _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        session.BeginFrame();
        screen.Tree.PaintAll(session.PaintBuffer);
        session.FlushFrame();
    }

    private static ScreenSession NewSession(AnsiWriter writer, int cols, int rows) =>
        new(writer, cols, rows, null, ScreenSession.ScreenCapabilities.None);

    private static bool ContainsMascotFrame(string row)
    {
        foreach (MascotMood mood in Enum.GetValues<MascotMood>())
        {
            foreach (string frame in AmbientMascot.FramesOf(mood))
            {
                if (row.Contains(frame, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string StatusRowArt(int cols, int rows, bool chrome, MascotMode mascotMode)
    {
        var screen = BuildScreen(cols, rows, chrome, mascotMode, blocks: 0);
        var buffer = PaintDirect(screen, cols, rows);
        return ScreenFixtures.Row(buffer, screen.Status.Rect.Y, cols);
    }

    [Test]
    public async Task Matrix_FirstFrame_IsNonEmpty_AndIdleSecondFrame_IsSilent()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        foreach ((int cols, int rows) in Sizes)
        {
            var screen = BuildScreen(cols, rows, chrome: true, mascotMode: MascotMode.Footer, blocks: 12);
            var backend = new RecordingBackend();
            var session = NewSession(new AnsiWriter(backend, syncUpdates: true), cols, rows);
            await Assert.That(session.Hyperlinks.Enabled).IsFalse();
            await Assert.That(session.UnderlineColors.Enabled).IsFalse();

            PaintSessionFrame(session, screen);

            await Assert.That(backend.Writes.Count).IsGreaterThanOrEqualTo(1);
            await Assert.That(backend.TotalBytes).IsGreaterThan(0);
            await Assert.That(session.Engine.FrontMatches(session.Back)).IsTrue();

            bool hasVisibleGlyph = false;
            for (int y = 0; y < rows && !hasVisibleGlyph; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    var cell = session.PaintBuffer.Get(x, y);
                    if (cell.Rune >= 0x20 && cell.Rune != ' ')
                    {
                        hasVisibleGlyph = true;
                        break;
                    }
                }
            }

            await Assert.That(hasVisibleGlyph).IsTrue();

            backend.ResetForTests();
            PaintSessionFrame(session, screen);
            await Assert.That(backend.Writes.Count).IsEqualTo(0);
            await Assert.That(session.Engine.FrontMatches(session.Back)).IsTrue();
        }
    }

    [Test]
    public async Task Matrix_LayoutBounds_BorderAlignment_AndPanelClipping()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        foreach ((int cols, int rows) in Sizes)
        {
            var screen = BuildScreen(cols, rows, chrome: true, mascotMode: MascotMode.Footer, blocks: 12);
            var buffer = PaintDirect(screen, cols, rows);

            Rect timeline = screen.Timeline.Rect;
            Rect composer = screen.Composer.Rect;
            Rect status = screen.Status.Rect;

            int mainX = 0;
            int mainWidth = cols - (cols >= SideBarLayout.AutoShowMinWidth ? SideBarLayout.DefaultWidth : 0);

            await Assert.That(timeline.X).IsEqualTo(mainX);
            await Assert.That(timeline.Y).IsEqualTo(0);
            await Assert.That(timeline.Right).IsLessThanOrEqualTo(cols);
            await Assert.That(composer.Y).IsEqualTo(timeline.Bottom);
            await Assert.That(status.Y).IsEqualTo(composer.Bottom);
            await Assert.That(status.Bottom).IsEqualTo(rows);
            await Assert.That(composer.Width).IsEqualTo(mainWidth);
            await Assert.That(status.Width).IsEqualTo(mainWidth);

            if (cols >= SideBarLayout.AutoShowMinWidth)
            {
                await Assert.That(screen.Sidebar).IsNotNull();
                await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(SideBarLayout.DefaultWidth);
                await Assert.That(screen.Sidebar.Rect.X).IsEqualTo(cols - SideBarLayout.DefaultWidth);
                await Assert.That(screen.Sidebar.Rect.Right).IsEqualTo(cols);
                await Assert.That(timeline.Right).IsEqualTo(screen.Sidebar.Rect.X);
                await Assert.That(timeline.Width + screen.Sidebar.Rect.Width).IsEqualTo(cols);
            }
            else
            {
                await Assert.That(screen.Sidebar!.Rect.Width).IsEqualTo(0);
                await Assert.That(timeline.Width).IsEqualTo(cols);
            }

            if (composer.Height >= ComposerCardPainter.MinHeight && composer.Width >= ComposerCardPainter.MinWidth)
            {
                await Assert.That(screen.Composer.UsesCard).IsTrue();
                Rect card = ComposerCardPainter.CardRect(composer);
                Rect content = screen.Composer.ContentRect;
                await Assert.That(content.X).IsGreaterThan(composer.X);
                await Assert.That(content.Right).IsLessThan(composer.Right);
                await Assert.That(content.Y).IsGreaterThan(composer.Y);
                await Assert.That(content.Bottom).IsLessThan(composer.Bottom);
                await Assert.That(buffer.Get(card.X, card.Y).Rune).IsEqualTo((int)'╭');
                await Assert.That(buffer.Get(card.Right - 1, card.Bottom - 1).Rune).IsEqualTo((int)'╯');
                string top = ScreenFixtures.Row(buffer, card.Y, cols);
                await Assert.That(top).Contains("INPUT");
            }
            else
            {
                Rect content = screen.Composer.ContentRect;
                await Assert.That(content.X).IsEqualTo(composer.X);
                await Assert.That(content.Y).IsEqualTo(composer.Y);
                await Assert.That(content.Width).IsEqualTo(composer.Width);
                await Assert.That(content.Height).IsEqualTo(composer.Height);
            }

            bool hasPanelBackground = false;
            for (int x = status.X; x < status.Right; x++)
            {
                hasPanelBackground |= buffer.Get(x, status.Y).Style.Bg == PanelChrome.PanelBackground;
            }

            await Assert.That(hasPanelBackground).IsTrue();

            if (screen.Sidebar!.Rect.Width > 0)
            {
                for (int y = screen.Sidebar.Rect.Y; y < screen.Sidebar.Rect.Bottom; y++)
                {
                    await Assert.That(buffer.Get(screen.Sidebar.Rect.X, y).Rune).IsEqualTo((int)'│');
                }
            }

            var sentinel = Cell.From(new Rune('#'), new CellStyle(PackedColor.Rgb(1, 2, 3)));
            foreach (var panel in screen.Tree.Panels)
            {
                Rect rect = panel.Rect;
                await Assert.That(rect.X).IsGreaterThanOrEqualTo(0);
                await Assert.That(rect.Y).IsGreaterThanOrEqualTo(0);
                await Assert.That(rect.Right).IsLessThanOrEqualTo(cols);
                await Assert.That(rect.Bottom).IsLessThanOrEqualTo(rows);

                var probe = TestRender.Buffer(cols, rows);
                probe.FillAll(sentinel);
                ChatPalette.PinFrame();
                try
                {
                    panel.Paint(probe);
                }
                finally
                {
                    ChatPalette.UnpinFrame();
                }

                bool changedInside = false;
                int outsideMismatches = 0;
                for (int y = 0; y < rows; y++)
                {
                    for (int x = 0; x < cols; x++)
                    {
                        bool inside = x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
                        var cell = probe.Get(x, y);
                        if (!inside)
                        {
                            if (cell != sentinel)
                            {
                                outsideMismatches++;
                            }
                        }
                        else if (cell != sentinel)
                        {
                            changedInside = true;
                        }
                    }
                }

                await Assert.That(outsideMismatches).IsEqualTo(0)
                    .Because($"{panel.Id} painted outside {rect}");
                if (rect.Width > 0 && rect.Height > 0)
                {
                    await Assert.That(changedInside).IsTrue()
                        .Because($"{panel.Id} painted nothing inside {rect}");
                }
            }
        }
    }

    [Test]
    public async Task MascotVisibility_FollowsChromeAndLegacyThresholds()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        // Chrome off: legacy 100-column floor.
        await Assert.That(ContainsMascotFrame(StatusRowArt(80, 24, chrome: false, mascotMode: MascotMode.Footer))).IsFalse();
        await Assert.That(ContainsMascotFrame(StatusRowArt(99, 24, chrome: false, mascotMode: MascotMode.Footer))).IsFalse();
        await Assert.That(ContainsMascotFrame(StatusRowArt(100, 24, chrome: false, mascotMode: MascotMode.Footer))).IsTrue();
        await Assert.That(ContainsMascotFrame(StatusRowArt(120, 36, chrome: false, mascotMode: MascotMode.Footer))).IsFalse();
        await Assert.That(ContainsMascotFrame(StatusRowArt(160, 48, chrome: false, mascotMode: MascotMode.Footer))).IsTrue();

        // Chrome on: live 80-column floor.
        await Assert.That(ContainsMascotFrame(StatusRowArt(79, 24, chrome: true, mascotMode: MascotMode.Footer))).IsFalse();
        await Assert.That(ContainsMascotFrame(StatusRowArt(80, 24, chrome: true, mascotMode: MascotMode.Footer))).IsTrue();
        await Assert.That(ContainsMascotFrame(StatusRowArt(120, 36, chrome: true, mascotMode: MascotMode.Footer))).IsFalse();
        await Assert.That(ContainsMascotFrame(StatusRowArt(160, 48, chrome: true, mascotMode: MascotMode.Footer))).IsTrue();

        var panelScreen = BuildScreen(120, 36, chrome: true, mascotMode: MascotMode.Panel, blocks: 6);
        await Assert.That(panelScreen.Mascot).IsNotNull();
        await Assert.That(panelScreen.Status.FooterMascotEnabled).IsFalse();
        await Assert.That(panelScreen.Mascot!.Rect.Width).IsGreaterThanOrEqualTo(AmbientMascot.PanelMinWidth);
        await Assert.That(panelScreen.Mascot.Rect.Height).IsGreaterThanOrEqualTo(AmbientMascot.PanelRows);
        string panelArt = TestRender.Art(PaintDirect(panelScreen, 120, 36, frames: 3));
        await Assert.That(panelArt).Contains(AmbientMascot.PanelEars(MascotMood.Working)[0]);
        await Assert.That(panelArt).Contains(AmbientMascot.WorkingFrames[0]);
        await Assert.That(panelArt).Contains(AmbientMascot.PanelPaws(MascotMood.Working)[0]);

        var offScreen = BuildScreen(120, 36, chrome: true, mascotMode: MascotMode.Off, blocks: 6);
        await Assert.That(offScreen.Mascot).IsNull();
        await Assert.That(offScreen.Status.FooterMascotEnabled).IsFalse();
        string offRow = ScreenFixtures.Row(PaintDirect(offScreen, 120, 36), offScreen.Status.Rect.Y, 120);
        await Assert.That(ContainsMascotFrame(offRow)).IsFalse();

        // The test override wins over an explicit footer request and blocks panel mode.
        MascotModeEnv.SetOverrideForTests(MascotMode.Off);
        var forcedOff = BuildScreen(120, 36, chrome: true, mascotMode: MascotMode.Footer, blocks: 0);
        string forcedOffRow = ScreenFixtures.Row(PaintDirect(forcedOff, 120, 36), forcedOff.Status.Rect.Y, 120);
        await Assert.That(ContainsMascotFrame(forcedOffRow)).IsFalse();
        var forcedOffPanel = BuildScreen(120, 36, chrome: true, mascotMode: MascotMode.Panel, blocks: 0);
        await Assert.That(forcedOffPanel.Mascot).IsNull();
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
    }

    [Test]
    public async Task ScrollBounds_ClampTopBottom_AndResize()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        for (int i = 0; i < Sizes.Length; i++)
        {
            (int cols, int rows) = Sizes[i];
            var screen = BuildScreen(cols, rows, chrome: true, mascotMode: MascotMode.Footer, blocks: 40);
            var timeline = screen.Timeline.Timeline;
            int viewportH = screen.Timeline.Rect.Height;

            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, viewportH);
            await Assert.That(timeline.TotalHeight).IsGreaterThan(viewportH);
            long max = Math.Max(0, timeline.TotalHeight - viewportH);
            await Assert.That(timeline.FollowTail).IsTrue();
            await Assert.That(timeline.ScrollY).IsEqualTo(max);
            await Assert.That(timeline.Viewport.Offset).IsEqualTo(max);
            await Assert.That(timeline.Viewport.AtBottom).IsTrue();
            await Assert.That(timeline.Viewport.VisibleSlice().LastExclusive).IsLessThanOrEqualTo(timeline.TotalHeight);

            timeline.ScrollToTop();
            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, viewportH);
            await Assert.That(timeline.FollowTail).IsFalse();
            await Assert.That(timeline.ScrollY).IsEqualTo(0L);
            await Assert.That(timeline.Viewport.AtTop).IsTrue();
            await Assert.That(timeline.Viewport.Offset).IsEqualTo(0L);
            await Assert.That(timeline.Viewport.VisibleSlice().First).IsEqualTo(0L);
            await Assert.That(timeline.Viewport.VisibleSlice().LastExclusive).IsLessThanOrEqualTo((long)viewportH);

            timeline.ScrollUp(100_000);
            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, viewportH);
            await Assert.That(timeline.ScrollY).IsEqualTo(0L);

            timeline.ScrollDown(100_000);
            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, viewportH);
            long currentMax = Math.Max(0, timeline.TotalHeight - viewportH);
            await Assert.That(timeline.FollowTail).IsTrue();
            await Assert.That(timeline.ScrollY).IsEqualTo(currentMax);
            await Assert.That(timeline.Viewport.AtBottom).IsTrue();

            // Resize to the next matrix size while pinned to the tail.
            (int nextCols, int nextRows) = Sizes[(i + 1) % Sizes.Length];
            screen.Tree.Solve(nextCols, nextRows);
            Rect nextRect = screen.Timeline.Rect;
            _ = timeline.PrepareFrame(nextRect.Width, nextRect.Height);
            long nextMax = Math.Max(0, timeline.TotalHeight - nextRect.Height);
            await Assert.That(timeline.ScrollY).IsEqualTo(nextMax);
            await Assert.That(timeline.Viewport.Offset).IsEqualTo(nextMax);
            await Assert.That(timeline.Viewport.AtBottom).IsTrue();

            timeline.ScrollToTop();
            _ = timeline.PrepareFrame(nextRect.Width, nextRect.Height);
            await Assert.That(timeline.ScrollY).IsEqualTo(0L);
            timeline.ScrollToEnd(nextRect.Height);
            _ = timeline.PrepareFrame(nextRect.Width, nextRect.Height);
            long endMax = Math.Max(0, timeline.TotalHeight - nextRect.Height);
            await Assert.That(timeline.FollowTail).IsTrue();
            await Assert.That(timeline.ScrollY).IsEqualTo(endMax);
        }
    }

    [Test]
    public async Task SteadyFrame_IsAllocationFree_AtMatrixSizes()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        foreach ((int cols, int rows) in Sizes)
        {
            var screen = BuildScreen(cols, rows, chrome: true, mascotMode: MascotMode.Footer, blocks: 12, rich: false);
            var backend = new CountingBackend();
            var session = NewSession(new AnsiWriter(backend, syncUpdates: true), cols, rows);

            for (int warm = 0; warm < 1_000; warm++)
            {
                PaintSessionFrame(session, screen);
            }

            GC.WaitForPendingFinalizers();
            long before = GC.GetAllocatedBytesForCurrentThread();
            const int frames = 100;
            for (int frame = 0; frame < frames; frame++)
            {
                PaintSessionFrame(session, screen);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(allocated).IsEqualTo(0)
                .Because($"{cols}x{rows} steady frame allocated {allocated} bytes");
            await Assert.That(session.Engine.FrontMatches(session.Back)).IsTrue();
        }
    }

    [Test]
    public async Task RepeatedRun_IsByteIdentical_AtMatrixSizes()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        foreach ((int cols, int rows) in Sizes)
        {
            var first = BuildScreen(cols, rows, chrome: true, mascotMode: MascotMode.Footer, blocks: 12);
            var second = BuildScreen(cols, rows, chrome: true, mascotMode: MascotMode.Footer, blocks: 12);

            var firstBuffer = PaintDirect(first, cols, rows, frames: 2);
            var secondBuffer = PaintDirect(second, cols, rows, frames: 2);

            await Assert.That(TestRender.Art(secondBuffer)).IsEqualTo(TestRender.Art(firstBuffer));
            await Assert.That(GridDump.Cells(secondBuffer)).IsEqualTo(GridDump.Cells(firstBuffer));
            await Assert.That(GridDump.ToSvg(secondBuffer)).IsEqualTo(GridDump.ToSvg(firstBuffer));
        }
    }
}
