using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Palette row layout: adaptive content width, a reserved shortcut column,
/// and detail clipping with an ellipsis before that column. No row may paint
/// detail underneath a shortcut hint.
/// </summary>
// Rendering reads global TerminalColorPalette — serialized vs theme tests.
[NotInParallel("pty")]
public class CommandPaletteLayoutTests
{
    [Test]
    public async Task Paint_ReservesShortcutColumn_AndTruncatesDetailBeforeShortcut()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show(
        [
            new("cost-alert", "Cost Alert", "warn when session spend exceeds a threshold", "Ctrl+X z"),
            new("model", "Model", "switch active LLM model", "Ctrl+X m"),
        ]);
        var buffer = TestRender.Buffer(40, 8);
        palette.Paint(buffer, new Rect(0, 0, 40, 8));
        string[] rows = TestRender.Art(buffer).Split('\n');

        string costRow = rows.First(r => r.Contains("Cost Alert", StringComparison.Ordinal));
        await Assert.That(costRow).Contains("…");
        await Assert.That(costRow).Contains("Ctrl+X z");
        int shortcutStart = costRow.IndexOf("Ctrl+X z", StringComparison.Ordinal);
        await Assert.That(shortcutStart > 1).IsTrue();
        await Assert.That(costRow[shortcutStart - 1]).IsEqualTo(' ');
        await Assert.That(costRow[shortcutStart - 2]).IsEqualTo(' ');
        await Assert.That(costRow.Contains("…Ctrl+X z", StringComparison.Ordinal)).IsFalse();

        string modelRow = rows.First(r => r.Contains("Model", StringComparison.Ordinal));
        await Assert.That(modelRow).Contains("switch");
        await Assert.That(modelRow).Contains("Ctrl+X m");
    }

    [Test]
    public async Task Paint_RowWithoutShortcut_StillStopsBeforeReservedShortcutColumn()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show(
        [
            new("a", "Alpha", new string('d', 60), "Ctrl+K"),
            new("b", "Beta", new string('e', 60)),
        ]);
        var buffer = TestRender.Buffer(44, 8);
        palette.Paint(buffer, new Rect(0, 0, 44, 8));
        string[] rows = TestRender.Art(buffer).Split('\n');

        string betaRow = rows.First(r => r.Contains("Beta", StringComparison.Ordinal));
        int ellipsis = betaRow.LastIndexOf('…');
        await Assert.That(ellipsis > 0).IsTrue();
        // innerW 42 − shortcut column (6 + 2) = 34 content cells starting at x=1,
        // so the clipped detail must end by index 34, before the shortcut column.
        await Assert.That(ellipsis <= 34).IsTrue();
    }

    [Test]
    public async Task PreferredWidth_AdaptsToContent_AndFitWidthCapsToAvailable()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show([new("q", "Quit")]);
        int compact = palette.PreferredWidth;
        palette.Controller.Show([new("long", "Long command", new string('d', 80), "Ctrl+X l")]);
        int wide = palette.PreferredWidth;

        await Assert.That(compact < 56).IsTrue();
        await Assert.That(wide > compact).IsTrue();
        await Assert.That(palette.FitWidth(wide + 5)).IsEqualTo(wide);
        await Assert.That(palette.FitWidth(30)).IsEqualTo(30);
        await Assert.That(palette.FitWidth(0)).IsEqualTo(0);
    }
}
