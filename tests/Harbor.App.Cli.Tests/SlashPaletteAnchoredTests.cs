using System.Text;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Assertions;
using TUnit.Core;
using KeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using KeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;
using KeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;

namespace Harbor.App.Cli.Tests;

/// <summary>
/// Slash commands use the compact anchored picker above the composer (or the
/// welcome input card), not the centered Ctrl+P modal. Typing filters, arrows
/// navigate, Enter runs, Esc closes and returns to the composer, and slash
/// arguments still submit as a raw line.
/// </summary>
public class SlashPaletteAnchoredTests
{
    [Test]
    public async Task SlashPicker_OnWelcome_IsCompactAboveInputCard()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40);
        rig.Runner.EnableWelcomeSplash("model: test/test-model");
        var renderer = new ReplFrameRenderer(rig.Runner);

        await PressAsync(rig, Char('/'));
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.IsCompact).IsTrue();
        await Assert.That(rig.Runner._palette.State.CurrentBreadcrumb).IsEqualTo("slash");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);

        Rect card = WelcomeInputCard.ComputeLayout(new Rect(0, 0, 120, 40), rig.Composer).Card;
        Rect palette = renderer.PaletteRect(120, 40);
        await Assert.That(palette.Width).IsGreaterThan(0);
        await Assert.That(palette.Width).IsLessThanOrEqualTo(card.Width);
        await Assert.That(palette.Height).IsGreaterThanOrEqualTo(6);
        await Assert.That(palette.Height).IsLessThanOrEqualTo(9);
        await Assert.That(palette.X).IsGreaterThanOrEqualTo(card.X);
        await Assert.That(palette.Right).IsLessThanOrEqualTo(card.Right);
        await Assert.That(palette.Y).IsGreaterThanOrEqualTo(0);
        await Assert.That(palette.Bottom).IsLessThanOrEqualTo(card.Y);

        var buffer = TestRender.Buffer(120, 40);
        rig.Runner._palette.Paint(buffer, palette);
        await Assert.That(buffer.Get(palette.X, palette.Y).Rune).IsEqualTo((int)'╭');
        await Assert.That(buffer.Get(palette.Right - 1, palette.Bottom - 1).Rune).IsEqualTo((int)'╯');
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("/model");
        await Assert.That(art).Contains("Session ·");
        await Assert.That(art).Contains("↑↓ move · Enter run · Esc close");
    }

    [Test]
    public async Task SlashPicker_InWorkspace_StaysAboveComposer_WhileCtrlPStaysCentered()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40);
        rig.Bridge.AppendSystemLine("workspace marker");
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);

        await PressAsync(rig, Char('/'));
        await renderer.RenderFrameAsync(CancellationToken.None);
        Rect composer = rig.Screen.Composer.Rect;
        Rect slash = renderer.PaletteRect(120, 40);
        await Assert.That(composer.Width).IsGreaterThan(0);
        await Assert.That(slash.Width).IsGreaterThan(0);
        await Assert.That(slash.Width).IsLessThanOrEqualTo(composer.Width);
        await Assert.That(slash.X).IsGreaterThanOrEqualTo(composer.X);
        await Assert.That(slash.Right).IsLessThanOrEqualTo(composer.Right);
        await Assert.That(slash.Height).IsGreaterThanOrEqualTo(6);
        await Assert.That(slash.Height).IsLessThanOrEqualTo(9);
        await Assert.That(slash.Y).IsGreaterThanOrEqualTo(0);
        await Assert.That(slash.Bottom).IsLessThanOrEqualTo(composer.Y);

        var buffer = rig.ScreenSession.PaintBuffer;
        await Assert.That(buffer.Get(slash.X, slash.Y).Rune).IsEqualTo((int)'╭');
        await Assert.That(buffer.Get(slash.Right - 1, slash.Bottom - 1).Rune).IsEqualTo((int)'╯');

        await PressAsync(rig, Press(KeyCode.Escape));
        await PressAsync(rig, Ctrl('p'));
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.IsCompact).IsFalse();
        await renderer.RenderFrameAsync(CancellationToken.None);

        Rect modal = renderer.PaletteRect(120, 40);
        await Assert.That(modal.X).IsEqualTo((120 - modal.Width) / 2);
        await Assert.That(modal.Y).IsEqualTo((40 - modal.Height) / 3);
        await Assert.That(modal.Height).IsGreaterThan(9);
    }

    [Test]
    public async Task SlashPicker_TypingFilters_AndEnterRunsSelectedCommand()
    {
        using var rig = ReplTestRig.Create();
        await PressAsync(rig, Char('/'));
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.IsCompact).IsTrue();
        await Assert.That(rig.Runner._palette.State.SelectedIndex).IsEqualTo(0);

        await PressAsync(rig, Press(KeyCode.Down));
        await Assert.That(rig.Runner._palette.State.SelectedIndex).IsEqualTo(1);
        await PressAsync(rig, Press(KeyCode.Up));
        await Assert.That(rig.Runner._palette.State.SelectedIndex).IsEqualTo(0);

        await TypeAsync(rig, "context");
        await Assert.That(rig.Runner._palette.State.Query).IsEqualTo("context");
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "context")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.All(i => i.Title.StartsWith('/', StringComparison.Ordinal))).IsTrue();
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);

        await PressAsync(rig, Press(KeyCode.Enter));
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Visible).IsTrue();
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task SlashPicker_Esc_ClosesAndRestoresComposerWithoutLeavingWorkspace()
    {
        using var rig = ReplTestRig.Create();
        rig.Bridge.AppendSystemLine("workspace marker");
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);

        await PressAsync(rig, Char('/'));
        await TypeAsync(rig, "sess");
        await Assert.That(rig.Runner._palette.State.Query).IsEqualTo("sess");

        await PressAsync(rig, Press(KeyCode.Escape));
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner._palette.State.Query).IsEqualTo(string.Empty);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);

        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);

        await PressAsync(rig, Char('z'));
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("z");
    }

    [Test]
    public async Task SlashPicker_WithArgument_SubmitsCompleteSlashLine()
    {
        using var rig = ReplTestRig.Create();

        await PressAsync(rig, Char('/'));
        await TypeAsync(rig, "cost-alert 1.50");
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Query).IsEqualTo("cost-alert 1.50");

        await PressAsync(rig, Press(KeyCode.Enter));
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(TimelineContains(rig, "Cost alert set to $1.50")).IsTrue();
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);
    }

    private static RenderKeyEvent Char(char c) =>
        new(KeyCode.Char, new Rune(c), KeyModifiers.None, KeyEventType.Press, false);

    private static RenderKeyEvent Ctrl(char c) =>
        new(KeyCode.Char, new Rune(c), KeyModifiers.Ctrl, KeyEventType.Press, false);

    private static RenderKeyEvent Press(KeyCode code) =>
        new(code, default, KeyModifiers.None, KeyEventType.Press, false);

    private static async Task PressAsync(ReplTestRig rig, RenderKeyEvent key) =>
        await rig.Runner.Input.HandleKeyAsync(key, CancellationToken.None);

    private static async Task TypeAsync(ReplTestRig rig, string text)
    {
        foreach (char c in text)
        {
            await PressAsync(rig, Char(c));
        }
    }

    private static bool TimelineContains(ReplTestRig rig, string needle)
    {
        for (int i = 0; i < rig.Runner._timeline.Count; i++)
        {
            if (rig.Runner._timeline.BlockAt(i) is SystemBlock block
                && block.RawText().Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
