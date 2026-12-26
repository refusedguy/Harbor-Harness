using System.Text;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Filtered and empty palette behavior: matches stay grouped under one
/// non-selectable section header per category, rows never repeat the category
/// in their detail, non-matching rows disappear, selection resets to the
/// first match, and the shortcut column stays aligned across rows.
/// </summary>
// Rendering reads global TerminalColorPalette — serialized vs theme tests.
[NotInParallel("pty")]
public class CommandPaletteFilteringTests
{
    private static readonly CommandItem[] GroupedItems =
    [
        new("diagnostics", "Diagnostics", "● open", "Space", "Workspace"),
        new("tools", "Tools", "○ closed", "Space", "Workspace"),
        new("settings", "Settings", "open settings", "Ctrl+,", "App"),
        new("theme", "Theme", "cycle theme", "Ctrl+T", "App"),
    ];

    private static CommandPaletteView Open(IReadOnlyList<CommandItem>? items = null)
    {
        var palette = new CommandPaletteView();
        palette.Show(items ?? GroupedItems);
        return palette;
    }

    private static void Type(CommandPaletteView palette, string text)
    {
        foreach (char c in text)
        {
            _ = palette.HandleKey(KeyEvent.Char(new Rune(c)));
        }
    }


    [Test]
    public async Task EmptyQuery_ShowsOneHeaderPerGroup_WithoutRepeatingCategoryPerRow()
    {
        var palette = Open();
        var buffer = TestRender.Buffer(80, 12);
        palette.Paint(buffer, new Rect(0, 0, 80, 10));
        string art = TestRender.Art(buffer);
        string[] rows = art.Split('\n');

        await Assert.That((art.Split("Workspace").Length - 1)).IsEqualTo(1);
        await Assert.That((art.Split("App").Length - 1)).IsEqualTo(1);

        string diagnosticsRow = rows.First(r => r.Contains("Diagnostics", StringComparison.Ordinal));
        string toolsRow = rows.First(r => r.Contains("Tools", StringComparison.Ordinal));
        string settingsRow = rows.First(r => r.Contains("Settings", StringComparison.Ordinal));
        string themeRow = rows.First(r => r.Contains("Theme", StringComparison.Ordinal));
        await Assert.That(diagnosticsRow).DoesNotContain("Workspace");
        await Assert.That(toolsRow).DoesNotContain("Workspace");
        await Assert.That(settingsRow).DoesNotContain("App");
        await Assert.That(themeRow).DoesNotContain("App");

        string header = rows.First(r => r.Contains("Workspace", StringComparison.Ordinal));
        await Assert.That(header).DoesNotContain("Diagnostics");
        await Assert.That(header).DoesNotContain("Tools");
    }

    [Test]
    public async Task NonEmptyQuery_GroupsSingleCategoryUnderOneHeader_AndDoesNotRepeatTag()
    {
        var palette = Open();
        Type(palette, "diag");

        await Assert.That(palette.Results.Count).IsEqualTo(1);
        await Assert.That(palette.Results[0].Id).IsEqualTo("diagnostics");

        var buffer = TestRender.Buffer(80, 12);
        palette.Paint(buffer, new Rect(0, 0, 80, 10));
        string art = TestRender.Art(buffer);
        string[] rows = art.Split('\n');

        int headerIndex = Array.FindIndex(rows, r => r.Contains("Workspace", StringComparison.Ordinal));
        int itemIndex = Array.FindIndex(rows, r => r.Contains("Diagnostics", StringComparison.Ordinal));
        await Assert.That(headerIndex).IsGreaterThan(0);
        await Assert.That(itemIndex).IsEqualTo(headerIndex + 1);
        await Assert.That(rows[itemIndex]).Contains("● open");
        await Assert.That(rows[itemIndex]).Contains("Space");
        await Assert.That(rows[itemIndex]).DoesNotContain("Workspace");
        await Assert.That((art.Split("Workspace").Length - 1)).IsEqualTo(1);
        await Assert.That(art).DoesNotContain("Tools");
        await Assert.That(art).DoesNotContain("Settings");
        await Assert.That(art).DoesNotContain("Theme");
    }

    [Test]
    public async Task FilteredQuery_MatchingMultipleCategories_KeepsOneHeaderPerCategoryInCatalogOrder()
    {
        CommandItem[] mixed =
        [
            new("settings", "Settings", "preferences", "Ctrl+,", "App"),
            new("tools", "Tools", "panel", "Space", "Workspace"),
            new("diagnostics", "Diagnostics", "panel", "Space", "Workspace"),
        ];
        var palette = Open(mixed);
        Type(palette, "p");

        await Assert.That(palette.Results.Count).IsEqualTo(3);
        var buffer = TestRender.Buffer(80, 12);
        palette.Paint(buffer, new Rect(0, 0, 80, 10));
        string art = TestRender.Art(buffer);
        string[] rows = art.Split('\n');

        int appHeader = Array.FindIndex(rows, r => r.Contains("App", StringComparison.Ordinal));
        int workspaceHeader = Array.FindIndex(rows, r => r.Contains("Workspace", StringComparison.Ordinal));
        int settingsRow = Array.FindIndex(rows, r => r.Contains("Settings", StringComparison.Ordinal));
        int toolsRow = Array.FindIndex(rows, r => r.Contains("Tools", StringComparison.Ordinal));
        await Assert.That(appHeader).IsGreaterThan(0);
        await Assert.That(workspaceHeader).IsGreaterThan(appHeader);
        await Assert.That(settingsRow).IsGreaterThan(appHeader);
        await Assert.That(settingsRow).IsLessThan(workspaceHeader);
        await Assert.That(toolsRow).IsGreaterThan(workspaceHeader);
        await Assert.That((art.Split("App").Length - 1)).IsEqualTo(1);
        await Assert.That((art.Split("Workspace").Length - 1)).IsEqualTo(1);
        await Assert.That(rows[settingsRow]).DoesNotContain("App");
        await Assert.That(rows[toolsRow]).DoesNotContain("Workspace");
    }

    [Test]
    public async Task FilteredQuery_RanksMatchingGroupsByBestHit_NotCatalogOrder()
    {
        CommandItem[] mixed =
        [
            new("help", "Help", "panel", "Space", "Panels"),
            new("panels", "Panels", "list panels, toggle visible/hidden", "Space", "Workspace"),
            new("settings", "Settings", "preferences", "Ctrl+,", "App"),
        ];
        var palette = Open(mixed);
        Type(palette, "panels");

        await Assert.That(palette.Results.Count).IsGreaterThan(1);
        await Assert.That(palette.Results[0].Id).IsEqualTo("panels");

        var buffer = TestRender.Buffer(80, 12);
        palette.Paint(buffer, new Rect(0, 0, 80, 10));
        string[] rows = TestRender.Art(buffer).Split('\n');
        int workspaceHeader = Array.FindIndex(rows, r => r.Contains("Workspace", StringComparison.Ordinal));
        int panelsHeader = Array.FindIndex(rows, r => r.Contains("Panels", StringComparison.Ordinal));
        await Assert.That(workspaceHeader).IsGreaterThan(0);
        await Assert.That(panelsHeader).IsGreaterThan(workspaceHeader);
        await Assert.That(rows[workspaceHeader + 1]).Contains("Panels");
    }

    [Test]
    public async Task FilteredQuery_KeepsShortcutColumnAligned_AndNoPerRowCategoryTag()
    {
        CommandItem[] scoped =
        [
            new("lint", "Lint", "ok", "Space", "Workspace"),
            new("run", "Run", "ok", "Space", "Workspace"),
            new("settings", "Settings", "preferences", "Ctrl+,", "App"),
            new("theme", "Theme", "colors", "Ctrl+T", "App"),
        ];
        var palette = Open(scoped);
        Type(palette, "app");

        await Assert.That(palette.Results.Count).IsEqualTo(2);
        await Assert.That(palette.Results.All(r => r.Group == "App")).IsTrue();

        var buffer = TestRender.Buffer(80, 12);
        palette.Paint(buffer, new Rect(0, 0, 80, 10));
        string art = TestRender.Art(buffer);
        string[] rows = art.Split('\n');
        string settingsRow = rows.First(r => r.Contains("Settings", StringComparison.Ordinal));
        string themeRow = rows.First(r => r.Contains("Theme", StringComparison.Ordinal));
        int firstShortcut = settingsRow.IndexOf("Ctrl+,", StringComparison.Ordinal);
        int secondShortcut = themeRow.IndexOf("Ctrl+T", StringComparison.Ordinal);
        await Assert.That(firstShortcut).IsGreaterThan(0);
        await Assert.That(secondShortcut).IsEqualTo(firstShortcut);
        await Assert.That((art.Split("App").Length - 1)).IsEqualTo(1);
        await Assert.That(settingsRow).DoesNotContain("App");
        await Assert.That(themeRow).DoesNotContain("App");
    }

    [Test]
    public async Task Filtering_ResetsSelectionToFirstMatch_AndNoMatchShowsEmptyState()
    {
        var palette = Open();
        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(palette.SelectedIndex).IsEqualTo(2);

        Type(palette, "theme");
        await Assert.That(palette.Results.Count).IsEqualTo(1);
        await Assert.That(palette.SelectedIndex).IsEqualTo(0);
        await Assert.That(palette.Results[0].Id).IsEqualTo("theme");

        var none = new CommandPaletteView();
        none.Show(GroupedItems);
        Type(none, "zzzz");
        await Assert.That(none.Results.Count).IsEqualTo(0);
        await Assert.That(none.SelectedIndex).IsEqualTo(0);

        var buffer = TestRender.Buffer(60, 10);
        none.Paint(buffer, new Rect(0, 0, 60, 8));
        await Assert.That(TestRender.Art(buffer)).Contains("(no matches)");
    }

    [Test]
    public async Task RefreshItems_KeepsQueryAndSelectedItem()
    {
        CommandItem[] initial =
        [
            new("a", "Item A", "first"),
            new("b", "Item B", "second"),
            new("c", "Item C", "third"),
        ];
        var palette = new CommandPaletteView();
        palette.Show(initial);
        Type(palette, "item");
        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        string selectedId = palette.Results[palette.SelectedIndex].Id;
        await Assert.That(selectedId).IsEqualTo("b");

        palette.RefreshItems(
        [
            new("a", "Item A", "first"),
            new("b", "Item B", "updated"),
            new("c", "Item C", "third"),
        ]);

        await Assert.That(palette.Query).IsEqualTo("item");
        await Assert.That(palette.Results[palette.SelectedIndex].Id).IsEqualTo("b");
        await Assert.That(palette.Results.Single(i => i.Id == "b").Detail).IsEqualTo("updated");
    }
}
