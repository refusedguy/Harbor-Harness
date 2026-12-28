using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Rendering;
using TUnit.Assertions;
using TUnit.Core;
using Harbor.Ui.App.Palette;

namespace Harbor.App.Cli.Tests;

/// <summary>
/// Ctrl+P -> Keybindings is the grouped shell key reference: sections by task,
/// compact key/action rows, and every shared HelpKeymap key stays represented.
/// </summary>
public class KeybindingsCommandTests
{
    private static readonly string[] ExpectedGroups =
        ["Navigation", "Panels", "Sessions", "Models & Auth", "Settings & App"];

    [Test]
    public async Task Keybindings_IsReachableFromCtrlP_AndGroupedByTask()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "keybindings")).IsTrue();

        await new KeybindingsCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "keybindings"), CancellationToken.None);
        CommandPaletteView palette = rig.Runner._palette;
        await Assert.That(palette.State.Visible).IsTrue();
        await Assert.That(palette.State.CurrentBreadcrumb).IsEqualTo("keybindings");

        IReadOnlyList<CommandItem> results = palette.State.Results;
        await Assert.That(results.Count).IsEqualTo(22);
        var groups = new List<string>();
        foreach (CommandItem item in results)
        {
            await Assert.That(item.Title.Length).IsGreaterThan(0);
            await Assert.That(item.Detail.Length).IsGreaterThan(0);
            await Assert.That(item.Shortcut).IsEqualTo(string.Empty);
            if (groups.Count == 0 || !string.Equals(groups[^1], item.Group, StringComparison.Ordinal))
            {
                groups.Add(item.Group);
            }
        }

        await Assert.That(groups.SequenceEqual(ExpectedGroups)).IsTrue();
        await Assert.That(results.Any(i => i.Title == "Ctrl+P")).IsTrue();
        await Assert.That(results.Any(i => i.Title == "Ctrl+Shift+D")).IsTrue();

        string art = PaletteText(palette);
        foreach (string group in ExpectedGroups)
        {
            await Assert.That((art.Split(group).Length - 1)).IsEqualTo(1)
                .Because($"{group} should be one section header, not repeated per row.");
        }

        await Assert.That(art).Contains("Ctrl+Shift+D");
        await Assert.That(art).Contains("Toggle active panel");
        await Assert.That(art).Contains("Alt+T / Ctrl+`");
        await Assert.That(art).DoesNotContain("Resize focused panel");
        await Assert.That(art).DoesNotContain("Workspace");
    }

    [Test]
    public async Task Keybindings_CoversSharedHelpKeymapKeys()
    {
        using var rig = ReplTestRig.Create();
        await new KeybindingsCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "keybindings"), CancellationToken.None);
        foreach (HelpKeymap.Entry row in HelpKeymap.Rows)
        {
            await Assert.That(rig.Runner._palette.State.Results.Any(
                item => item.Title.Contains(row.Gesture, StringComparison.Ordinal))).IsTrue()
                .Because($"Keybindings should cover {row.Gesture}.");
        }
    }

    [Test]
    public async Task Keybindings_SearchKeepsTaskGroupHeaders_Once()
    {
        using var rig = ReplTestRig.Create();
        await new KeybindingsCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "keybindings"), CancellationToken.None);
        PaletteKeys.Type(rig.Runner._palette, "panel");

        IReadOnlyList<CommandItem> results = rig.Runner._palette.State.Results;
        await Assert.That(results.Count > 0).IsTrue();
        await Assert.That(results.Any(i => i.Group == "Panels")).IsTrue();
        string art = PaletteText(rig.Runner._palette);
        await Assert.That((art.Split("Panels").Length - 1)).IsEqualTo(1);
        await Assert.That(art).Contains("Toggle active panel");
    }

    private static string PaletteText(CommandPaletteView palette)
    {
        var buffer = TestRender.Buffer(120, 60);
        palette.Paint(buffer, new Rect(0, 0, 110, 50));
        return TestRender.Art(buffer);
    }
}
