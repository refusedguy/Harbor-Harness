using Harbor.TestKit;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.Settings;

using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Tests;

[NotInParallel("pty")]
public class SideBarComposerLayoutTests
{
    private static ChatScreen Build(int cols, int rows, MascotMode mascot = MascotMode.Panel, ChatScreenMode mode = ChatScreenMode.Workspace)
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Idle, Phase = AgentPhase.Auto };
        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: true,
            mascotMode: mascot,
            timeProvider: new ManualTimeProvider(),
            enableEntranceFx: false,
            fixedTick: 0,
            mode: mode);
        screen.Composer.ShowChrome = true;
        screen.Composer.ShowFeedback = true;
        screen.Status.ShowChrome = true;
        screen.Tree.Solve(cols, rows);
        return screen;
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
        && a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

    [Test]
    public async Task Matrix_SidebarFullHeight_StatusInsideMain_NoOverlap()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        try
        {
            foreach ((int cols, int rows) in new[] { (80, 24), (120, 36), (160, 50) })
            {
                ChatScreen screen = Build(cols, rows);
                Rect timeline = screen.Timeline.Rect;
                Rect composer = screen.Composer.Rect;
                Rect status = screen.Status.Rect;
                Rect sidebar = screen.Sidebar!.Rect;
                Rect mascot = screen.Mascot!.Rect;

                bool sidebarShown = cols >= SideBarLayout.AutoShowMinWidth && rows >= SideBarLayout.AutoShowMinHeight;
                int mainX = 0;
                int mainWidth = cols - (sidebarShown ? SideBarLayout.DefaultWidth : 0);

                await Assert.That(sidebar.Width).IsEqualTo(sidebarShown ? SideBarLayout.DefaultWidth : 0);
                await Assert.That(timeline.X).IsEqualTo(mainX);
                await Assert.That(timeline.Width).IsEqualTo(mainWidth);
                await Assert.That(composer.X).IsEqualTo(mainX);
                await Assert.That(composer.Width).IsEqualTo(mainWidth);
                await Assert.That(status.X).IsEqualTo(mainX);
                await Assert.That(status.Width).IsEqualTo(mainWidth);
                await Assert.That(status.Bottom).IsEqualTo(rows);

                if (sidebarShown)
                {
                    await Assert.That(sidebar.X).IsEqualTo(mainWidth);
                    await Assert.That(mascot.Width).IsEqualTo(SideBarLayout.DefaultWidth);
                    await Assert.That(mascot.Bottom).IsEqualTo(rows);
                    await Assert.That(mascot.Y).IsEqualTo(rows - SideBarLayout.MascotDockRows);
                    await Assert.That(sidebar.Y).IsEqualTo(0);
                    await Assert.That(sidebar.Bottom).IsEqualTo(mascot.Y);
                }
                else
                {
                    await Assert.That(mascot.Height).IsEqualTo(0);
                }

                await Assert.That(Overlaps(sidebar, timeline)).IsFalse();
                await Assert.That(Overlaps(sidebar, composer)).IsFalse();
                await Assert.That(Overlaps(sidebar, status)).IsFalse();
                await Assert.That(Overlaps(mascot, composer)).IsFalse();
                await Assert.That(Overlaps(mascot, status)).IsFalse();
                await Assert.That(Overlaps(timeline, composer)).IsFalse();
                await Assert.That(Overlaps(composer, status)).IsFalse();
            }
        }
        finally
        {
            MascotModeEnv.SetOverrideForTests(null);
        }
    }

    [Test]
    public async Task ComposerCard_IsInset_Distinct_AndKeepsPromptCaret()
    {
        ChatScreen screen = Build(120, 36, MascotMode.Footer);
        screen.Composer.Composer.Buffer.InsertText("hello");
        var buffer = TestRender.Buffer(120, 36);
        ChatPalette.PinFrame();
        try
        {
            screen.Tree.PaintAll(buffer);
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }

        Rect panel = screen.Composer.Rect;
        Rect card = ComposerCardPainter.CardRect(panel);
        Rect content = screen.Composer.ContentRect;
        await Assert.That(screen.Composer.UsesCard).IsTrue();
        await Assert.That(card.X).IsGreaterThan(panel.X);
        await Assert.That(card.Y).IsGreaterThanOrEqualTo(panel.Y);
        await Assert.That(card.Right).IsLessThan(panel.Right);
        await Assert.That(card.Bottom).IsLessThanOrEqualTo(panel.Bottom);
        await Assert.That(content.Y).IsGreaterThan(panel.Y);
        await Assert.That(buffer.Get(card.X, card.Y).Rune).IsEqualTo((int)'╭');
        await Assert.That(buffer.Get(card.Right - 1, card.Y).Rune).IsEqualTo((int)'╮');
        await Assert.That(buffer.Get(card.X, card.Bottom - 1).Rune).IsEqualTo((int)'╰');
        await Assert.That(buffer.Get(card.Right - 1, card.Bottom - 1).Rune).IsEqualTo((int)'╯');

        Cell cardCell = buffer.Get(card.X + 1, card.Y + 1);
        await Assert.That(PackedColor.FromRaw(cardCell.Bg)).IsEqualTo(ChatPalette.Surface);
        await Assert.That(ChatPalette.Surface).IsNotEqualTo(ChatPalette.Bg);
        await Assert.That(ChatPalette.Surface).IsNotEqualTo(ChatPalette.Panel);
        await Assert.That(TestRender.Art(buffer)).Contains("hello");
        await Assert.That(buffer.Get(content.X, content.Y).Rune).IsEqualTo((int)PanelChrome.FocusBarGlyph);
        await Assert.That(PackedColor.FromRaw(buffer.Get(content.X, content.Y).Fg)).IsEqualTo(ChatPalette.Accent);

        bool hasCaret = false;
        for (int x = content.X; x < content.Right; x++)
        {
            Cell cell = buffer.Get(x, content.Y);
            hasCaret |= cell.Style.Attrs.HasFlag(StyleAttr.Reverse);
        }

        await Assert.That(hasCaret).IsTrue();
    }

    [Test]
    public async Task SideBarView_PaintsBackgroundAndBorderToFloor()
    {
        var buffer = TestRender.Buffer(60, 24);
        var rect = new Rect(0, 0, SideBarLayout.DefaultWidth, 24);
        SideBarView.Paint(buffer, rect, new SideBarState(SessionTitle: "t", Model: "m"));

        for (int y = 0; y < 24; y++)
        {
            await Assert.That(buffer.Get(0, y).Rune).IsEqualTo((int)'│');
            await Assert.That(PackedColor.FromRaw(buffer.Get(SideBarLayout.DefaultWidth - 1, y).Bg))
                .IsEqualTo(ChatPalette.Panel);
        }
    }

    [Test]
    public async Task MascotPanel_AnchorsArtToBottomRow()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Panel);
        try
        {
            ChatScreen screen = Build(120, 36);
            MascotPanel mascot = screen.Mascot!;
            mascot.ShowQuipBubble = false;
            var buffer = TestRender.Buffer(120, 36);
            mascot.Paint(buffer);

            Rect rect = mascot.Rect;
            var bottomBuilder = new System.Text.StringBuilder(rect.Width);
            for (int x = rect.X; x < rect.Right; x++)
            {
                var cell = buffer.Get(x, rect.Bottom - 1);
                bottomBuilder.Append(cell.Rune == 0 ? ' ' : (char)cell.Rune);
            }

            string bottom = bottomBuilder.ToString();
            bool hasArt = false;
            foreach (MascotMood mood in Enum.GetValues<MascotMood>())
            {
                foreach (string paws in AmbientMascot.PanelPaws(mood))
                {
                    hasArt |= bottom.Contains(paws, StringComparison.Ordinal);
                }
            }

            await Assert.That(hasArt).IsTrue();
        }
        finally
        {
            MascotModeEnv.SetOverrideForTests(null);
        }
    }

    [Test]
    public async Task WelcomeMode_HidesWorkspaceChrome_AndRestoresOnWorkspace()
    {
        ChatScreen screen = Build(120, 36, MascotMode.Panel, ChatScreenMode.Welcome);
        await Assert.That(screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);
        await Assert.That(screen.Timeline.IsVisible).IsFalse();
        await Assert.That(screen.Composer.IsVisible).IsFalse();
        await Assert.That(screen.Status.IsVisible).IsFalse();
        await Assert.That(screen.Sidebar!.IsVisible).IsFalse();
        await Assert.That(screen.Mascot!.IsVisible).IsFalse();

        screen.Tree.Solve(120, 36);
        await Assert.That(screen.Timeline.Rect.Width).IsEqualTo(0);
        await Assert.That(screen.Status.Rect.Width).IsEqualTo(0);

        screen.Shell.SetMode(ChatScreenMode.Workspace);
        screen.Tree.Solve(120, 36);
        await Assert.That(screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);
        await Assert.That(screen.Timeline.IsVisible).IsTrue();
        await Assert.That(screen.Status.IsVisible).IsTrue();
        await Assert.That(screen.Status.Rect.Width).IsEqualTo(120 - SideBarLayout.DefaultWidth);
    }
}
