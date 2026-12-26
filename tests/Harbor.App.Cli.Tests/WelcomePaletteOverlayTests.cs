using System.Text;
using Harbor.App.Cli.Repl;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Assertions;
using TUnit.Core;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

namespace Harbor.App.Cli.Tests;

/// <summary>
/// Kitty welcome surfaces around modal overlays: the palette hides the bitmap
/// tiles, so the cell fallback must keep animating and the legacy timeline
/// splash must not leave its own Kitty mascot on top of the stage.
/// </summary>
[NotInParallel("process-env")]
public class WelcomePaletteOverlayTests
{
    private static RenderKeyEvent Key(char c, RenderKeyModifiers mods = RenderKeyModifiers.None) =>
        new(RenderKeyCode.Char, new Rune(c), mods, RenderKeyEventType.Press, false);

    private static RenderKeyEvent Press(RenderKeyCode code) =>
        new(code, default, RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    [Test]
    public async Task KittyWelcome_PaletteOverlay_AnimatesCellFallback_AndKeepsLegacyMascotSuppressed()
    {
        string? previous = Environment.GetEnvironmentVariable("HARBOR_INLINE_IMAGE");
        Environment.SetEnvironmentVariable("HARBOR_INLINE_IMAGE", "kitty");
        try
        {
            using var rig = ReplTestRig.Create(cols: 120, rows: 40, shell: ShellChromeConfig.Default);
            rig.ScreenSession.Images.Kind = InlineImageKind.KittyApc;
            rig.Runner.EnableWelcomeSplash("model: test/test-model");
            // Mirror ApplyMascotSettings under Ghostty/Kitty: the legacy splash
            // also has a 3D Kitty mascot wired to the same image sink.
            rig.Screen.Timeline.Welcome.Pack = MascotPack.ForCandidate(MascotCandidateId.Portopus);
            rig.Screen.Timeline.Welcome.Quips = MascotQuips.Disabled;
            rig.Screen.Timeline.Welcome.ColorModeOverride = MascotColorMode.TrueColor;
            rig.Screen.Timeline.Welcome.Images = rig.ScreenSession.Images;
            rig.Screen.Timeline.Welcome.KittyMode = true;
            var renderer = new ReplFrameRenderer(rig.Runner);

            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(rig.Screen.Timeline.Stage.Visible).IsTrue();
            await Assert.That(rig.Screen.Timeline.Welcome.Visible).IsFalse();
            await Assert.That(rig.Screen.Timeline.Stage.KittyAvailable).IsTrue();

            await rig.Runner.Input.HandleKeyAsync(Key('p', RenderKeyModifiers.Ctrl), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsTrue();
            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(rig.Screen.Timeline.Stage.Visible).IsTrue();
            await Assert.That(rig.Screen.Timeline.Stage.KittyAvailable).IsFalse();
            await Assert.That(rig.Screen.Timeline.Welcome.Visible).IsFalse();

            await rig.Runner.Input.HandleKeyAsync(Press(RenderKeyCode.Escape), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsFalse();
            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(rig.Screen.Timeline.Stage.KittyAvailable).IsTrue();
            await Assert.That(rig.Screen.Timeline.Welcome.Visible).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HARBOR_INLINE_IMAGE", previous);
        }
    }
}
