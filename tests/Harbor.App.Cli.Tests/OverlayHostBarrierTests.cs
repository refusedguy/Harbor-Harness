using System.Text;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Input;
using MouseButton = Harbor.Tui.CellForge.Input.MouseButton;
using MouseEvent = Harbor.Tui.CellForge.Input.MouseEvent;
using MouseEventType = Harbor.Tui.CellForge.Input.MouseEventType;
using Harbor.Ui.App.Palette;

namespace Harbor.App.Cli.Tests;

/// <summary>
/// Host-side modal barrier: an open palette or dialog swallows keys (and mouse
/// clicks) that it does not claim, and closing it returns focus to the composer.
/// </summary>
public class OverlayHostBarrierTests
{
    private static KeyEvent Esc() => KeyEvent.Simple(KeyCode.Escape);

    [Test]
    public async Task Palette_Open_SwallowsUnboundHostChords_AndComposerRecoversAfterEscape()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner._palette.Controller.Show([new CommandItem("a", "A")]);

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('c'), KeyModifiers.Ctrl), CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner.AbortGesture.LastIdlePressMs).IsEqualTo(-1)
            .Because("Ctrl+C is not a palette key and must not quit or arm the abort gesture beneath it");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('a')), CancellationToken.None);
        await Assert.That(rig.Runner._palette.State.Query).IsEqualTo("a");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty)
            .Because("typing while the palette is open belongs to the palette query");

        await rig.Runner.Input.HandleKeyAsync(Esc(), CancellationToken.None);
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('z')), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("z");
    }

    [Test]
    public async Task Palette_Open_MouseClicks_DoNotStartSelectionBeneathIt()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner._palette.Controller.Show([new CommandItem("a", "A")]);

        await rig.Runner.Input.HandleInputAsync(
            Harbor.Tui.CellForge.Input.InputEvent.FromMouse(
                new MouseEvent(MouseEventType.Press, MouseButton.Left, 2, 2, Harbor.Tui.CellForge.Input.KeyModifiers.None)),
            CancellationToken.None);
        await rig.Runner.Input.HandleInputAsync(
            Harbor.Tui.CellForge.Input.InputEvent.FromMouse(
                new MouseEvent(MouseEventType.Drag, MouseButton.Left, 6, 2, Harbor.Tui.CellForge.Input.KeyModifiers.None)),
            CancellationToken.None);

        await Assert.That(rig.Runner._selection.IsActive).IsFalse()
            .Because("clicks outside a modal are an explicit no-op");
    }

    [Test]
    public async Task Checklist_Visible_SwallowsUnboundKeys_AndFocusReturnsToComposerAfterDismiss()
    {
        using var rig = ReplTestRig.Create();
        rig.Screen.SetupChecklist.Show();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('a')), CancellationToken.None);
        await Assert.That(rig.Screen.SetupChecklist.Visible).IsTrue();
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty)
            .Because("the centered checklist is a modal barrier; typed keys do not reach the composer");

        await rig.Runner.Input.HandleKeyAsync(Esc(), CancellationToken.None);
        await Assert.That(rig.Screen.SetupChecklist.Visible).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('z')), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("z");
    }

    [Test]
    public async Task ScreenDialog_Visible_SwallowsKeys_AndFocusReturnsToComposerAfterDismiss()
    {
        using var rig = ReplTestRig.Create();
        rig.Screen.Dialog.ShowPrompt("Confirm", "Type here");

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('q')), CancellationToken.None);
        await Assert.That(rig.Screen.Dialog.Input).IsEqualTo("q");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty)
            .Because("a visible dialog is a modal barrier; the key types into the dialog");

        await rig.Runner.Input.HandleKeyAsync(Esc(), CancellationToken.None);
        await Assert.That(rig.Screen.Dialog.Visible).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('x')), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("x");
    }
}
