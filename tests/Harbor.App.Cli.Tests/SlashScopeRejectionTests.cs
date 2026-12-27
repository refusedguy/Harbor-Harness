using System.Text;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Assertions;
using TUnit.Core;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Palette;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Palette-only commands typed as slash commands stay inert and point to
///     Ctrl+P; palette panel rows expose live state plus the Space toggle hook.
/// </summary>
public class SlashScopeRejectionTests
{
    [Test]
    public async Task SlashPalette_TypedPaletteOnlyCommand_RedirectsToCtrlP()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenSlashPalette();
        PaletteKeys.Type(rig.Runner._palette, "settings");

        await rig.Runner.Input.HandleKeyAsync(Enter(), CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsFalse();
        await Assert.That(HasSystemLine(rig, "Ctrl+P")).IsTrue();
    }

    [Test]
    public async Task Pipeline_SubmitSlash_PaletteOnly_RedirectsAndDoesNotExecute()
    {
        using var rig = ReplTestRig.Create();

        await rig.Runner.Pipeline.SubmitSlashAsync("/panels", CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(HasSystemLine(rig, "Ctrl+P")).IsTrue();
        await Assert.That(HasSystemLine(rig, "panels")).IsTrue();
    }

    [Test]
    public async Task CommandPalette_PanelRows_ShowState_AndSpaceTogglesSelectedPanel()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Runner.Panels.Registry;
        rig.Runner.Commands.OpenCommandPalette();

        CommandItem diagnostics = rig.Runner._palette.State.Results.Single(i => i.Id == "panel:diagnostics");
        await Assert.That(diagnostics.Detail).Contains("closed");
        await Assert.That(diagnostics.Detail).DoesNotContain("Bottom");
        await Assert.That(diagnostics.Shortcut).IsEqualTo("Alt+6");

        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Tools")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Terminal")).IsTrue();

        int target = -1;
        for (int i = 0; i < rig.Runner._palette.State.Results.Length; i++)
        {
            if (rig.Runner._palette.State.Results[i].Id == "panel:diagnostics")
            {
                target = i;
                break;
            }
        }

        await Assert.That(target).IsGreaterThanOrEqualTo(0);
        for (int i = 0; i < target; i++)
        {
            await rig.Runner.Input.HandleKeyAsync(Down(), CancellationToken.None);
        }

        await Assert.That(rig.Runner._palette.State.SelectedIndex).IsEqualTo(target);

        await rig.Runner.Input.HandleKeyAsync(Space(), CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsNotEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._palette.State.Results.Single(i => i.Id == "panel:diagnostics").Detail)
            .Contains("open");
        await Assert.That(rig.Runner._palette.State.Results[rig.Runner._palette.State.SelectedIndex].Id)
            .IsEqualTo("panel:diagnostics");

        await rig.Runner.Input.HandleKeyAsync(Space(), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._palette.State.Results.Single(i => i.Id == "panel:diagnostics").Detail)
            .Contains("closed");
    }

    [Test]
    public async Task CommandPalette_EnterOnPanelRow_OpensAndFocusesDiagnostics()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Runner.Panels.Registry;
        rig.Runner.Commands.OpenCommandPalette();

        int target = -1;
        for (int i = 0; i < rig.Runner._palette.State.Results.Length; i++)
        {
            if (rig.Runner._palette.State.Results[i].Id == "panel:diagnostics")
            {
                target = i;
                break;
            }
        }

        for (int i = 0; i < target; i++)
        {
            await rig.Runner.Input.HandleKeyAsync(Down(), CancellationToken.None);
        }

        await rig.Runner.Input.HandleKeyAsync(Enter(), CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused);
    }

    [Test]
    [NotInParallel("pty")]
    public async Task CommandPalette_ThemeAndSidebarRows_ExecutePaletteActions()
    {
        using var rig = ReplTestRig.Create();
        string beforeTheme = rig.Runner.SettingsFlow.Controller.Current.Theme;
        rig.Runner.Commands.OpenCommandPalette();
        CommandItem theme = rig.Runner._palette.State.Results.Single(i => i.Id == "theme");
        await rig.Runner.Commands.ExecutePaletteItemAsync(theme, CancellationToken.None);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.Theme).IsNotEqualTo(beforeTheme);

        rig.Runner.Commands.OpenCommandPalette();
        CommandItem sidebar = rig.Runner._palette.State.Results.Single(i => i.Id == "toggle-sidebar");
        await rig.Runner.Commands.ExecutePaletteItemAsync(sidebar, CancellationToken.None);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.Sidebar).IsEqualTo(SidebarMode.Hidden);
    }

    private static RenderKeyEvent Enter() =>
        new(RenderKeyCode.Enter, default, RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    private static RenderKeyEvent Down() =>
        new(RenderKeyCode.Down, default, RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    private static RenderKeyEvent Space() =>
        new(RenderKeyCode.Char, new Rune(' '), RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    private static bool HasSystemLine(ReplTestRig rig, string needle)
    {
        for (int i = rig.Runner._timeline.Count - 1; i >= 0; i--)
        {
            if (rig.Runner._timeline.BlockAt(i) is SystemBlock block
                && block.RawText().Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
