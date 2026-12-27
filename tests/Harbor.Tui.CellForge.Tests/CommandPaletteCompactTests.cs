using System.Text;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Compact anchored palette presentation: bounded 6-9 row box, query row,
/// focus marker, slash rows without a shortcut column, scrollbar, and direct
/// arrow navigation that is not hijacked by query history.
/// </summary>
// Rendering reads global TerminalColorPalette — serialized vs theme tests.
[NotInParallel("pty")]
public class CommandPaletteCompactTests
{
    private static readonly CommandItem[] SlashItems = BuildSlashItems(30);

    private static CommandItem[] BuildSlashItems(int count)
    {
        var items = new CommandItem[count];
        for (int i = 0; i < count; i++)
        {
            string name = "/cmd" + i.ToString("00");
            items[i] = new CommandItem(name, name, "description " + i, "Ctrl+K", "Slash");
        }

        return items;
    }

    private static CommandPaletteView OpenCompact(IReadOnlyList<CommandItem>? items = null)
    {
        var palette = new CommandPaletteView();
        palette.Controller.PushFrame(new PaletteFrame(
            "Commands",
            "slash",
            items ?? SlashItems,
            PreserveOrder: true,
            Compact: true));
        return palette;
    }

    [Test]
    public async Task CompactFrame_BoundsHeight_AndPaintsSlashRowWithoutShortcutColumn()
    {
        var palette = OpenCompact();
        var buffer = TestRender.Buffer(60, 12);
        palette.Paint(buffer, new Rect(0, 0, 44, 9));
        string art = TestRender.Art(buffer);

        await Assert.That(palette.State.IsCompact).IsTrue();
        await Assert.That(palette.PreferredHeight).IsGreaterThanOrEqualTo(6);
        await Assert.That(palette.PreferredHeight).IsLessThanOrEqualTo(9);
        await Assert.That(palette.PreferredWidth).IsGreaterThan(30);
        await Assert.That(palette.FitWidth(30)).IsEqualTo(30);
        await Assert.That(palette.FitWidth(100)).IsEqualTo(palette.PreferredWidth);
        await Assert.That(art).Contains("> /");
        await Assert.That(art).Contains("/cmd00");
        await Assert.That(art).Contains("description 0");
        await Assert.That(art).Contains("↑↓ move · Enter run · Esc close");
        await Assert.That(art).Contains("█");
        await Assert.That(art.Contains("Ctrl+K", StringComparison.Ordinal)).IsFalse();

        // First flat row is the group header; the selected row carries the
        // focus marker and the slash title starts after the marker column.
        await Assert.That(buffer.Get(1, 3).Rune).IsEqualTo((int)'›');
        await Assert.That(buffer.Get(3, 3).Rune).IsEqualTo((int)'/');
        await Assert.That(buffer.Get(3, 3).Style.Fg).IsEqualTo(ChatPalette.Accent);
    }

    [Test]
    public async Task CompactFrame_TypingFilters_AndArrowsNavigateWithoutHistoryRewrite()
    {
        var items = new CommandItem[]
        {
            new("model", "/model", "switch the active model"),
            new("mode", "/mode", "set interaction mode"),
            new("settings", "/settings", "open terminal UI settings"),
        };
        var palette = OpenCompact(items);
        CommandItem? committed = null;
        palette.Controller.PushFrame(
            new PaletteFrame("Commands", "slash", items, PreserveOrder: true, Compact: true, ActionId: CommandPaletteActions.ExecuteItem),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                palette.Controller.Hide();
                return Task.CompletedTask;
            });

        foreach (char c in "model")
        {
            _ = palette.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = await palette.Controller.ExecutePendingAsync(CancellationToken.None);
        await Assert.That(committed).IsNotNull();
        await Assert.That(committed!.Id).IsEqualTo("model");
        await Assert.That(palette.State.Visible).IsFalse();

        // Reopen compact, type a shared prefix, then move with arrows. The
        // earlier "model" history entry must not replace the typed query.
        palette.Controller.PushFrame(
            new PaletteFrame("Commands", "slash", items, PreserveOrder: true, Compact: true, ActionId: CommandPaletteActions.ExecuteItem),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                palette.Controller.Hide();
                return Task.CompletedTask;
            });
        _ = palette.HandleKey(KeyEvent.Char(new Rune('m')));

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(palette.State.Query).IsEqualTo("m");
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0);

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(palette.State.Query).IsEqualTo("m");
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(1);
        await Assert.That(palette.State.Results.Length).IsGreaterThan(1);
        string expectedId = palette.State.Results[1].Id;

        var buffer = TestRender.Buffer(60, 10);
        palette.Paint(buffer, new Rect(0, 0, 44, 8));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("> /m");
        await Assert.That(buffer.Get(1, 3).Rune).IsEqualTo((int)'›');

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = await palette.Controller.ExecutePendingAsync(CancellationToken.None);
        await Assert.That(committed).IsNotNull();
        await Assert.That(committed!.Id).IsEqualTo(expectedId);
    }

    [Test]
    public async Task CompactFrame_EscapeCloses_AndClearsQuery()
    {
        var palette = OpenCompact();
        _ = palette.HandleKey(KeyEvent.Char(new Rune('s')));
        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Escape));

        await Assert.That(palette.State.Visible).IsFalse();
        await Assert.That(palette.State.IsCompact).IsFalse();
        await Assert.That(palette.State.Query).IsEqualTo(string.Empty);
    }
}
