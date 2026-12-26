using System.Text;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Filtered palette behavior: non-matching rows disappear, matching rows flatten
/// without group headers and keep the scope tag visible, selection resets to the
/// first match, and the shortcut column stays aligned across filtered rows.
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
    public async Task NonEmptyQuery_FlattensMatches_RemovesNonMatches_AndShowsScopeTag()
    {
        var palette = Open();
        Type(palette, "diag");

        await Assert.That(palette.Results.Count).IsEqualTo(1);
        await Assert.That(palette.Results[0].Id).IsEqualTo("diagnostics");

        var buffer = TestRender.Buffer(80, 12);
        palette.Paint(buffer, new Rect(0, 0, 80, 10));
        string art = TestRender.Art(buffer);
        string[] rows = art.Split('\n');

        // With a query the list is flat: the first visual row under the query
        // is the match itself, not a Workspace group header.
        await Assert.That(rows[2]).Contains("Diagnostics");
        await Assert.That(rows[2]).Contains("Workspace");
        await Assert.That(rows[2]).Contains("Space");
        await Assert.That(art).DoesNotContain("Tools");
        await Assert.That(art).DoesNotContain("Settings");
        await Assert.That(art).DoesNotContain("Theme");
    }

    [Test]
    public async Task FilteredQuery_MatchesScopeTag_AndKeepsShortcutColumnAligned()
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
        string[] rows = TestRender.Art(buffer).Split('\n');
        string settingsRow = rows.First(r => r.Contains("Settings", StringComparison.Ordinal));
        string themeRow = rows.First(r => r.Contains("Theme", StringComparison.Ordinal));
        int firstShortcut = settingsRow.IndexOf("Ctrl+,", StringComparison.Ordinal);
        int secondShortcut = themeRow.IndexOf("Ctrl+T", StringComparison.Ordinal);
        await Assert.That(firstShortcut).IsGreaterThan(0);
        await Assert.That(secondShortcut).IsEqualTo(firstShortcut);
        await Assert.That(settingsRow).Contains("App");
        await Assert.That(themeRow).Contains("App");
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
