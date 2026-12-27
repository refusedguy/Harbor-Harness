using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Overlays;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Narrow-width overlay contract: frames stay intact, text wraps on word
/// boundaries or truncates with an ellipsis, hints hide instead of clipping,
/// and nothing paints outside the viewport the overlay was given.
/// </summary>
[NotInParallel("pty")]
public sealed class OverlayNarrowWidthTests
{
    private static ScreenBuffer SentinelBuffer(int cols, int rows)
    {
        var buffer = TestRender.Buffer(cols, rows);
        var cell = Cell.From(new Rune('#'), CellStyle.Plain);
        buffer.Fill(new Rect(0, 0, cols, rows), in cell);
        return buffer;
    }

    private static async Task AssertOutsideIsSentinel(ScreenBuffer buffer, Rect inside)
    {
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                if (inside.Contains(x, y))
                {
                    continue;
                }

                await Assert.That(buffer.Get(x, y).Rune).IsEqualTo((int)'#')
                    .Because($"cell ({x},{y}) lies outside the overlay viewport and must stay untouched");
            }
        }
    }

    private static async Task AssertFrameIntact(string[] rows, Rect box)
    {
        for (int y = box.Y; y < box.Bottom; y++)
        {
            string row = rows[y];
            await Assert.That(row[box.X] is '│' or '╭' or '╰' or '┌' or '└').IsTrue()
                .Because($"left border row {y} was overwritten");
            await Assert.That(row[box.Right - 1] is '│' or '╮' or '╯' or '┐' or '┘').IsTrue()
                .Because($"right border row {y} was overwritten");
        }
    }

    private static SetupChecklistModel PartialChecklist()
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var ids = SetupTaskIds.All;
        for (int i = 0; i < ids.Count; i++)
        {
            map[ids[i]] = i < 3;
        }

        return SetupChecklistModel.Empty.WithCompletion(map);
    }

    [Test]
    public async Task Dialog_NarrowWidths_WrapWords_TruncateButtons_AndKeepTheFrameIntact()
    {
        foreach (int cols in new[] { 40, 60 })
        {
            var viewport = new Rect(2, 1, cols, 14);
            var buffer = SentinelBuffer(cols + 4, 16);
            var dialog = new DialogOverlay();
            dialog.ShowPrompt(
                "Подтвердите действие — permission required for a long operation",
                "Подтвердите операцию permission required before continuing supercalifragilisticexpialidocious-and-more-characters-to-force-the-cut",
                "draft",
                "Применить изменения сейчас",
                "Отмена");
            dialog.Paint(buffer, viewport);

            await AssertOutsideIsSentinel(buffer, viewport);
            Rect box = dialog.ComputeBox(viewport);
            await Assert.That(box.X >= viewport.X && box.Right <= viewport.Right).IsTrue();
            await Assert.That(box.Y >= viewport.Y && box.Bottom <= viewport.Bottom).IsTrue();

            string art = TestRender.Art(buffer);
            string[] rows = art.Split('\n');
            await AssertFrameIntact(rows, box);
            await Assert.That(art).Contains("Подтвердите");
            await Assert.That(art).Contains("permission");
            await Assert.That(art).Contains("…");

            var longWordRows = rows.Where(r => r.Contains("supercalifrag", StringComparison.Ordinal)).ToList();
            await Assert.That(longWordRows.Count).IsEqualTo(1);
            await Assert.That(longWordRows[0]).Contains("…");
        }
    }

    [Test]
    public async Task CommandPalette_NarrowWidths_TruncateLongTitlesAndQuery_AndShowHintsOnlyWhenTheyFit()
    {
        foreach (int cols in new[] { 40, 60 })
        {
            var rect = new Rect(1, 1, cols - 2, 10);
            var buffer = SentinelBuffer(cols, 12);
            var palette = new CommandPaletteView();
            palette.Controller.Show([
                new CommandItem("model", "Переключить модель и провайдера очень длинное название", "long detail"),
                new CommandItem("agent", "Long English command title that overflows the narrow palette width", "detail"),
            ]);
            foreach (char c in "модель")
            {
                _ = palette.HandleKey(KeyEvent.Char(new Rune(c)));
            }

            palette.Paint(buffer, rect);

            await AssertOutsideIsSentinel(buffer, rect);
            string art = TestRender.Art(buffer);
            await AssertFrameIntact(art.Split('\n'), rect);
            await Assert.That(art).Contains("…");
            await Assert.That(art).Contains("esc close");
            await Assert.That(art.TrimEnd('\n').Split('\n').All(line => line.Length == cols)).IsTrue();
        }
    }

    [Test]
    public async Task FilePicker_NarrowWidths_TruncateLongPathsAndPreview_WithoutOverflow()
    {
        foreach (int cols in new[] { 40, 60 })
        {
            var rect = new Rect(1, 1, cols - 2, 10);
            var buffer = SentinelBuffer(cols, 12);
            var picker = new FilePickerView();
            picker.Show([
                new FilePickerItem("src/Очень/длинный/путь/к/файлу/Config.cs", "описание файла", PreviewLines: ["строка предпросмотра очень длинная"]),
                new FilePickerItem("README.md", "docs"),
            ]);

            picker.Paint(buffer, rect);

            await AssertOutsideIsSentinel(buffer, rect);
            string art = TestRender.Art(buffer);
            await AssertFrameIntact(art.Split('\n'), rect);
            await Assert.That(art).Contains("…");
            await Assert.That(art).Contains("esc close");
            await Assert.That(art.TrimEnd('\n').Split('\n').All(line => line.Length == cols)).IsTrue();
        }
    }

    [Test]
    public async Task WhichKey_NarrowWidths_TruncateLongContextRows_AndStayInsideTheBox()
    {
        foreach (int cols in new[] { 40, 60 })
        {
            var viewport = new Rect(1, 1, cols - 2, 18);
            var buffer = SentinelBuffer(cols, 20);
            var overlay = new WhichKeyHelpOverlay();
            overlay.Show(new WhichKeyContext(
                "панель-с-очень-длинным-именем-и-контекстом",
                "overlay-with-a-very-long-name-that-must-truncate"));
            overlay.Paint(buffer, viewport);

            await AssertOutsideIsSentinel(buffer, viewport);
            Rect box = overlay.ComputeBox(viewport);
            await Assert.That(box.X >= viewport.X && box.Right <= viewport.Right).IsTrue();
            await Assert.That(box.Y >= viewport.Y && box.Bottom <= viewport.Bottom).IsTrue();
            string art = TestRender.Art(buffer);
            await Assert.That(art).Contains("Which-key");
            await Assert.That(art).Contains("…");
            await Assert.That(art.TrimEnd('\n').Split('\n').All(line => line.Length == cols)).IsTrue();
        }
    }

    [Test]
    public async Task SetupChecklist_NarrowWidths_KeepTitleTasksAndFooterInsideTheFrame()
    {
        foreach (int cols in new[] { 40, 60 })
        {
            var viewport = new Rect(1, 1, cols - 2, 14);
            var buffer = SentinelBuffer(cols, 16);
            var overlay = new SetupChecklistOverlay();
            overlay.Show(PartialChecklist());
            overlay.Paint(buffer, viewport);

            await AssertOutsideIsSentinel(buffer, viewport);
            Rect box = overlay.ComputeBox(viewport);
            await Assert.That(box.X >= viewport.X && box.Right <= viewport.Right).IsTrue();
            await Assert.That(box.Y >= viewport.Y && box.Bottom <= viewport.Bottom).IsTrue();
            string art = TestRender.Art(buffer);
            await AssertFrameIntact(art.Split('\n'), box);
            await Assert.That(art).Contains("Setup guide");
            await Assert.That(art).Contains("Esc to close");
        }
    }

    [Test]
    public async Task ImageViewerAndMarkup_NarrowWidths_TruncateHeaders_AndKeepFullscreenFrames()
    {
        foreach (int cols in new[] { 40, 60 })
        {
            var viewport = new Rect(0, 0, cols, 12);
            var imageBuffer = SentinelBuffer(cols, 12);
            var viewer = new ImageViewerOverlay();
            viewer.Show(new ImageBlock(
                "ОченьДлинноеИмяСкриншота_very-long-screenshot-name.png",
                "image/png",
                2048,
                new byte[] { 1, 2, 3 }), null);
            viewer.Paint(imageBuffer, viewport);

            Rect imageBox = viewer.ComputeBox(viewport);
            string imageArt = TestRender.Art(imageBuffer);
            await AssertFrameIntact(imageArt.Split('\n'), imageBox);
            await Assert.That(imageArt).Contains("…");

            var markupBuffer = SentinelBuffer(cols, 12);
            var markup = new MarkupOverlay();
            markup.Sync(MarkupOverlayState.Open(
                "/tmp/ОченьДлинноеИмяСкриншота.png",
                "ОченьДлинноеИмяСкриншота_very-long-screenshot-name.png",
                800,
                600,
                0));
            markup.Paint(markupBuffer, viewport);
            Rect markupBox = markup.ComputeBox(viewport);
            string markupArt = TestRender.Art(markupBuffer);
            await AssertFrameIntact(markupArt.Split('\n'), markupBox);
            await Assert.That(markupArt).Contains("…");
        }
    }
}
