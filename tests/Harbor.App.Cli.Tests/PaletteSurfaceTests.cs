using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Ui.App.Commands;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using TUnit.Assertions;
using TUnit.Core;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Palette;

namespace Harbor.App.Cli.Tests;

/// <summary>
/// The slash surface and the Ctrl+P palette are strictly disjoint: slash owns
/// Prompt/Session commands with scope + description and no shortcut column,
/// while the palette owns Workspace/App commands plus panel rows grouped under
/// Panels/Workspace/App section headers, with shortcut hints and live status.
/// </summary>
public class PaletteSurfaceTests
{
    [Test]
    public async Task SlashPalette_ShowsOnlySlashScopedCommands_WithScopeAndNoShortcuts()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenSlashPalette();

        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Length > 0).IsTrue();
        foreach (CommandItem item in rig.Runner._palette.State.Results)
        {
            await Assert.That(item.Title.StartsWith('/', StringComparison.Ordinal)).IsTrue();
            await Assert.That(item.Shortcut).IsEqualTo(string.Empty);
            await Assert.That(item.Detail.Contains(" · ", StringComparison.Ordinal)).IsTrue();
            SlashCommandDefinition? descriptor = SlashCommandCatalog.Find(item.Id);
            await Assert.That(descriptor).IsNotNull();
            await Assert.That(descriptor!.Allows(CommandSurface.Slash)).IsTrue();
            await Assert.That(descriptor.Scope is CommandScope.Prompt or CommandScope.Session).IsTrue();
        }

        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "model")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "providers")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "sessions")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "agent")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "new")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "cost-alert")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "cd")).IsTrue();

        foreach (string paletteOnly in new[] { "settings", "panels", "help", "config", "theme", "exit" })
        {
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == paletteOnly)).IsFalse()
                .Because($"/{paletteOnly} belongs to the Ctrl+P palette, not the slash surface.");
        }
    }

    [Test]
    public async Task CommandPalette_ShowsWorkspaceAndAppGroups_AndSeparateShortcutColumn()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();

        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "settings")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "help")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "theme")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "keybindings")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "toggle-sidebar")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "panels")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "exit")).IsTrue();

        foreach (string slashOnly in new[] { "model", "providers", "sessions", "agent", "skills", "queue", "undo", "clear" })
        {
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == slashOnly)).IsFalse()
                .Because($"/{slashOnly} is slash-only and must not be duplicated in the palette.");
        }

        CommandItem settings = rig.Runner._palette.State.Results.Single(i => i.Id == "settings");
        await Assert.That(settings.Shortcut).IsEqualTo(SettingsWindowShortcut);
        await Assert.That(settings.Group).IsEqualTo("App");
        await Assert.That(settings.Detail).IsEqualTo("open terminal UI settings");
        await Assert.That(settings.Detail.Contains(SettingsWindowShortcut, StringComparison.Ordinal)).IsFalse();

        CommandItem toggle = rig.Runner._palette.State.Results.Single(i => i.Id == "toggle-sidebar");
        await Assert.That(toggle.Shortcut).IsEqualTo("Ctrl+B");
        await Assert.That(toggle.Group).IsEqualTo("Workspace");
        await Assert.That(toggle.Detail).IsEqualTo("show or hide the sidebar");

        foreach (string panelTitle in new[] { "Diagnostics", "Tools", "Terminal" })
        {
            CommandItem panel = rig.Runner._palette.State.Results.Single(i => i.Title == panelTitle);
            await Assert.That(panel.Id.StartsWith(ReplCommandHost.PanelItemPrefix, StringComparison.Ordinal)).IsTrue();
            await Assert.That(panel.Group).IsEqualTo("Panels");
            await Assert.That(panel.Shortcut).IsEqualTo(
                Harbor.Ui.App.Settings.PanelShortcuts.DefaultFor(panel.Id[ReplCommandHost.PanelItemPrefix.Length..]));
            await Assert.That(panel.Detail).Contains("closed");
            await Assert.That(panel.Detail.Contains("Workspace", StringComparison.Ordinal)).IsFalse();
            await Assert.That(panel.Detail.Contains("open", StringComparison.Ordinal)
                || panel.Detail.Contains("closed", StringComparison.Ordinal)).IsTrue();
        }

        foreach (CommandItem item in rig.Runner._palette.State.Results)
        {
            await Assert.That(item.Detail.StartsWith("Workspace ·", StringComparison.Ordinal)).IsFalse();
            await Assert.That(item.Detail.StartsWith("App ·", StringComparison.Ordinal)).IsFalse();
        }

        string art = PaletteText(rig.Runner._palette);
        await Assert.That((art.Split("Workspace").Length - 1)).IsEqualTo(1);
        await Assert.That((art.Split("App").Length - 1)).IsEqualTo(1);
        await Assert.That(art).Contains("Ctrl+,");
        await Assert.That(art).Contains("Ctrl+B");
        await Assert.That(art).Contains("Diagnostics");
        await Assert.That(art).Contains("Tools");
        await Assert.That(art).Contains("Terminal");

        int panelsIndex = art.IndexOf("Panels", StringComparison.Ordinal);
        int workspaceIndex = art.IndexOf("Workspace", StringComparison.Ordinal);
        int appIndex = art.IndexOf("App", StringComparison.Ordinal);
        await Assert.That(panelsIndex).IsGreaterThan(0);
        await Assert.That(workspaceIndex).IsGreaterThan(panelsIndex);
        await Assert.That(appIndex).IsGreaterThan(workspaceIndex);
    }

    [Test]
    public async Task CommandPalette_SearchGroupsMatchesOncePerCategory_WithoutPerRowLabels()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();
        PaletteKeys.Type(rig.Runner._palette, "toggle");

        IReadOnlyList<CommandItem> results = rig.Runner._palette.State.Results;
        await Assert.That(results.Any(i => i.Id == "toggle-sidebar")).IsTrue();
        await Assert.That(results.Any(i => i.Id == "vim")).IsTrue();
        foreach (CommandItem item in results)
        {
            await Assert.That(item.Detail.StartsWith("Workspace ·", StringComparison.Ordinal)).IsFalse();
            await Assert.That(item.Detail.StartsWith("App ·", StringComparison.Ordinal)).IsFalse();
        }

        string art = PaletteText(rig.Runner._palette);
        await Assert.That((art.Split("Workspace").Length - 1)).IsEqualTo(1);
        await Assert.That((art.Split("App").Length - 1)).IsEqualTo(1);
        await Assert.That(art).Contains("Toggle sidebar");
        await Assert.That(art).Contains("Toggle vim mode");
    }

    private const string SettingsWindowShortcut = Harbor.Tui.CellForge.Widgets.SettingsWindow.Shortcut;

    private static string PaletteText(CommandPaletteView palette)
    {
        var buffer = TestRender.Buffer(120, 60);
        palette.Paint(buffer, new Rect(0, 0, 110, 50));
        return TestRender.Art(buffer);
    }
}
