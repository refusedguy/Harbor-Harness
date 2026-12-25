using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
/// Slash palette and Ctrl+P command surface stay separate: slash rows are
/// /name + one concise description with no shortcut column, while the command
/// surface groups Suggested/Actions/Settings/Prompt/Skills/Session and keeps
/// shortcut hints in their own column.
/// </summary>
public class PaletteSurfaceTests
{
    [Test]
    public async Task SlashPalette_ShowsOnlySlashCommands_WithSlashNamesAndNoShortcuts()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenSlashPalette();

        await Assert.That(rig.Runner._palette.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Count > 0).IsTrue();
        foreach (CommandItem item in rig.Runner._palette.Results)
        {
            await Assert.That(item.Title.StartsWith('/', StringComparison.Ordinal)).IsTrue();
            await Assert.That(item.Shortcut).IsEqualTo(string.Empty);
            await Assert.That(item.Detail.Contains("alias:", StringComparison.Ordinal)).IsFalse();
        }

        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "cost-alert")).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "settings")).IsTrue();
    }

    [Test]
    public async Task CommandPalette_ShowsSuggestedSurfaceGroups_AndSeparateShortcutColumn()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();

        await Assert.That(rig.Runner._palette.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "model")).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "settings")).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "skills")).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "queue")).IsTrue();

        CommandItem model = rig.Runner._palette.Results.Single(i => i.Id == "model");
        await Assert.That(model.Shortcut).IsEqualTo("Ctrl+X m");
        await Assert.That(model.Detail.Contains("Ctrl+X m", StringComparison.Ordinal)).IsFalse();
        await Assert.That(model.Group).IsEqualTo("Suggested");
        await Assert.That(rig.Runner._palette.Results.Single(i => i.Id == "skills").Group).IsEqualTo("Skills");

        string art = PaletteText(rig.Runner._palette);
        await Assert.That(art).Contains("Suggested");
        await Assert.That(art).Contains("Actions");
        await Assert.That(art).Contains("Settings");
        await Assert.That(art).Contains("Prompt");
        await Assert.That(art).Contains("Skills");
        await Assert.That(art).Contains("Session");
        await Assert.That(art).Contains("Ctrl+X s");
    }

    private static string PaletteText(CommandPaletteView palette)
    {
        var buffer = TestRender.Buffer(120, 60);
        palette.Paint(buffer, new Rect(0, 0, 110, 50));
        return TestRender.Art(buffer);
    }
}
