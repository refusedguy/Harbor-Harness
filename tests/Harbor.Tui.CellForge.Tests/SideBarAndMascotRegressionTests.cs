using Harbor.TestKit;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Tests;

[NotInParallel("pty")]
public class SideBarAndMascotRegressionTests
{
    private static ScreenBuffer SidebarBuffer(SideBarState state, out Rect rect, int cols = 80, int rows = 36)
    {
        var buffer = TestRender.Buffer(cols, rows);
        rect = new Rect(cols - SideBarLayout.DefaultWidth, 0, SideBarLayout.DefaultWidth, rows - 1);
        SideBarView.Paint(buffer, rect, state);
        return buffer;
    }

    [Test]
    public async Task SideBar_ContextBar_IsFractionalAndGradedCyanAmberCoral()
    {
        var cyanBuffer = SidebarBuffer(new SideBarState(Model: "m", TokensIn: 800, ContextTokens: 800, ContextWindow: 10_000), out Rect rect);
        string cyan = TestRender.Art(cyanBuffer);
        await Assert.That(cyan).Contains("ctx 8%");
        await Assert.That(cyan).Contains("▌");

        var amberBuffer = SidebarBuffer(new SideBarState(Model: "m", TokensIn: 6000, ContextTokens: 6000, ContextWindow: 10_000), out rect);
        string amber = TestRender.Art(amberBuffer);
        await Assert.That(amber).Contains("ctx 60%");
        int amberX = -1;
        int amberY = -1;
        for (int y = 0; y < amberBuffer.Rows && amberX < 0; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                if (amberBuffer.Get(x, y).Style.Fg == ChatPalette.Warning)
                {
                    amberX = x;
                    amberY = y;
                    break;
                }
            }
        }

        await Assert.That(amberX).IsGreaterThanOrEqualTo(0);
        await Assert.That(amberBuffer.Get(amberX, amberY).Style.Fg).IsEqualTo(ChatPalette.Warning);

        var coralBuffer = SidebarBuffer(new SideBarState(Model: "m", TokensIn: 9000, ContextTokens: 9000, ContextWindow: 10_000), out rect);
        bool sawCoral = false;
        for (int y = 0; y < coralBuffer.Rows; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                sawCoral |= coralBuffer.Get(x, y).Style.Fg == ChatPalette.Error;
            }
        }

        await Assert.That(sawCoral).IsTrue();
    }

    [Test]
    public async Task SideBar_DetailedTokenMode_ShowsBreakdownLines()
    {
        var state = new SideBarState(
            Model: "m",
            TokensIn: 12_345,
            TokensOut: 678,
            CostUsd: 0.0123,
            ContextTokens: 10_000,
            ContextWindow: 10_000,
            TokensCacheRead: 500,
            TokensCacheWrite: 250,
            TokenDetail: TokenDetailMode.Detailed);
        var buffer = SidebarBuffer(state, out _, cols: 80, rows: 40);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("in 12.3k");
        await Assert.That(art).Contains("out 678");
        await Assert.That(art).Contains("cache read 500");
        await Assert.That(art).Contains("cache write 250");
        await Assert.That(art).Contains("cache hit 4%");
        await Assert.That(art).Contains("ctx 100%");
        await Assert.That(art).Contains("$0.0123");
    }

    [Test]
    public async Task SideBar_DirectorySection_TailTruncatesCwd()
    {
        var state = new SideBarState(Model: "m", Directory: "/very/long/path/to/projects/harbor-harness");
        var buffer = SidebarBuffer(state, out _, cols: 60, rows: 24);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("● DIRECTORY");
        await Assert.That(art).Contains("…");
        await Assert.That(art).Contains("harbor-harness");
        await Assert.That(art).DoesNotContain("/very/long/path");
    }

    [Test]
    public async Task SideBar_ContextPercent_ComesFromCurrentOccupancy_NotCumulativeInput()
    {
        var state = new SideBarState(
            Model: "m",
            TokensIn: 90_000,
            TokensOut: 5_000,
            ContextTokens: 4_300,
            ContextWindow: 10_000);
        var buffer = SidebarBuffer(state, out _, cols: 80, rows: 30);
        string art = TestRender.Art(buffer);
        await Assert.That(state.ContextPercent).IsEqualTo(43);
        await Assert.That(art).Contains("90k↑");
        await Assert.That(art).Contains("ctx 43%");
    }

    [Test]
    public async Task Mascot_RunningProjectedSnapshot_NeverSleepsAfterInactivity()
    {
        var clock = new ManualTimeProvider();
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(composer, status, includeSidebar: false, timeProvider: clock);
        screen.Tree.Solve(120, 8);
        var buffer = TestRender.Buffer(120, 8);

        // Far beyond the 60s sleep threshold while the projected snapshot says Running.
        clock.AdvanceMs(StatusPanel.MascotSleepAfterMs + 5_000);
        screen.Status.ProjectedState = new HarborUiState
        {
            Chat = ChatDomainState.Empty with { Status = "running", Model = "m" },
        };
        string art = ScreenFixtures.PaintLastFrame(screen, buffer, 2);

        foreach (string frame in AmbientMascot.SleepingFrames)
        {
            await Assert.That(art.Contains(frame)).IsFalse()
                .Because("Running must never fall to Sleeping regardless of inactivity");
        }

        await Assert.That(AmbientMascot.WorkingFrames.Any(art.Contains)).IsTrue();
    }

    [Test]
    public async Task MascotDirector_ExplicitRunningMode_NeverSleeps()
    {
        var clock = new ManualTimeProvider();
        var director = new MascotDirector(timeProvider: clock);
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        clock.AdvanceMs(StatusPanel.MascotSleepAfterMs + 1_000);

        MascotMood mood = director.Advance(status, StatusBarMode.Running, tick: 1);
        await Assert.That(mood).IsEqualTo(MascotMood.Working);
    }
}
