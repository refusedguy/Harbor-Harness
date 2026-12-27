using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Exact content-width clamping and wide/Cyrillic cleanup across markdown
/// blocks, the timeline, the composer and border chrome.
/// </summary>
public class MarkdownClipTests
{
    private static ScreenBuffer Sentinel(int cols, int rows, char marker = '#')
    {
        var buffer = TestRender.Buffer(cols, rows);
        var cell = Cell.From(new Rune(marker), CellStyle.Plain);
        buffer.FillAll(in cell);
        return buffer;
    }

    private static async Task AssertUntouchedOutside(ScreenBuffer buffer, Rect rect, char marker = '#')
    {
        var strays = new List<string>();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                bool inside = x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
                if (!inside && buffer.Get(x, y).Rune != marker)
                {
                    strays.Add($"({x},{y})");
                }
            }
        }

        await Assert.That(string.Join(" ", strays)).IsEqualTo(string.Empty);
    }

    private static async Task AssertNoOrphanWideTails(ScreenBuffer buffer)
    {
        var orphans = new List<string>();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                var cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip && (x == 0 || buffer.Get(x - 1, y).Width != Cell.Wide))
                {
                    orphans.Add($"({x},{y})");
                }
            }
        }

        await Assert.That(string.Join(" ", orphans)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task AssistantMarkdownBlock_LongUrl_ClampsToContentWidth()
    {
        const string url = "https://example.com/releases/very-long-unbreakable-path/file.tar.gz";
        var block = new AssistantMarkdownBlock(url);
        int height = block.Measure(10).MinLines;
        var buffer = Sentinel(30, height + 4);
        var rect = new Rect(2, 1, 10, height);

        block.Paint(TestRender.Ctx(buffer, rect.X, rect.Y, rect.Width, rect.Height));

        await AssertUntouchedOutside(buffer, rect);
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                await Assert.That(buffer.Get(x, y).Rune).IsNotEqualTo('#');
            }
        }
    }

    [Test]
    public async Task StreamingMarkdownBlock_LongUrl_ClampsToContentWidth()
    {
        const string url = "https://example.com/releases/very-long-unbreakable-path/file.tar.gz";
        var block = new StreamingMarkdownBlock();
        block.Push(url);
        int height = block.Measure(10).MinLines;
        var buffer = Sentinel(30, height + 4);
        var rect = new Rect(3, 1, 10, height);

        block.Paint(TestRender.Ctx(buffer, rect.X, rect.Y, rect.Width, rect.Height));

        await AssertUntouchedOutside(buffer, rect);
    }

    [Test]
    public async Task VirtualizedChatTimeline_WideGlyph_OverwriteCleansOldGlyphsAndTails()
    {
        var buffer = TestRender.Buffer(24, 6);
        var tl = new VirtualizedChatTimeline();
        tl.Append(new AssistantMarkdownBlock("中中中中\n"));
        _ = tl.PrepareFrame(24, 6);
        tl.Paint(buffer, new Rect(0, 0, 24, 6));
        await Assert.That(TestRender.Art(buffer)).Contains("中");

        tl.ReplaceLast(new AssistantMarkdownBlock("привет мир\n"));
        _ = tl.PrepareFrame(24, 6);
        tl.Paint(buffer, new Rect(0, 0, 24, 6));

        string art = TestRender.Art(buffer);
        await Assert.That(art).DoesNotContain("中");
        await Assert.That(art).Contains("привет");
        await AssertNoOrphanWideTails(buffer);
    }

    [Test]
    public async Task VirtualizedChatTimeline_EmojiOverwrite_LeavesNoOrphanTails()
    {
        var buffer = TestRender.Buffer(20, 5);
        var tl = new VirtualizedChatTimeline();
        tl.Append(new AssistantMarkdownBlock("😀😀😀\n"));
        _ = tl.PrepareFrame(20, 5);
        tl.Paint(buffer, new Rect(0, 0, 20, 5));

        tl.ReplaceLast(new AssistantMarkdownBlock("ok\n"));
        _ = tl.PrepareFrame(20, 5);
        tl.Paint(buffer, new Rect(0, 0, 20, 5));

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("ok");
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                await Assert.That(buffer.Get(x, y).Rune).IsNotEqualTo(0x1F600);
            }
        }

        await AssertNoOrphanWideTails(buffer);
    }

    [Test]
    public async Task ComposerPanel_WideCyrillic_CaretUsesDisplayCells()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("привет中");
        var panel = new ComposerPanel("c", composer, 10, 4) { ShowChrome = true, ShowFeedback = true };
        var buffer = TestRender.Buffer(14, 4);
        panel.Rect = new Rect(0, 0, 14, 4);

        panel.Paint(buffer);

        // textX = content.X(0) + pad(2) + gutter(2) = 4; "привет中" is 8 cells
        // (7 UTF-16 units), so the end caret sits at column 12.
        await Assert.That(buffer.Get(12, 1).Style.Attrs.HasFlag(StyleAttr.Reverse)).IsTrue();
        await Assert.That(buffer.Get(11, 1).Style.Attrs.HasFlag(StyleAttr.Reverse)).IsFalse();
    }

    [Test]
    public async Task ComposerPanel_EmojiAfterAscii_TruncatesByCellsNotUtf16Units()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("abcdefg😀");
        var panel = new ComposerPanel("c", composer, 10, 4) { ShowChrome = true, ShowFeedback = true };
        var buffer = Sentinel(16, 6);
        var rect = new Rect(0, 0, 12, 4);
        panel.Rect = rect;

        panel.Paint(buffer);

        // Content width 12 - pad 2 - gutter 2 = 8 cells: "abcdefg" fits, the
        // 2-cell emoji does not (old char slicing cut the surrogate pair).
        for (int i = 0; i < 7; i++)
        {
            await Assert.That(buffer.Get(4 + i, 1).Rune).IsEqualTo((int)('a' + i));
        }

        await Assert.That(buffer.Get(11, 1).Rune).IsNotEqualTo((int)'\uFFFD');
        await AssertUntouchedOutside(buffer, rect);
    }

    [Test]
    public async Task ComposerPanel_WideTextOverwrite_ClearsOldTails()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("中文中文");
        var panel = new ComposerPanel("c", composer, 10, 4) { ShowChrome = true, ShowFeedback = true };
        var buffer = TestRender.Buffer(14, 4);
        panel.Rect = new Rect(0, 0, 14, 4);
        panel.Paint(buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("中文中文");

        composer.Buffer.Clear();
        composer.Buffer.InsertText("ab");
        panel.Paint(buffer);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("ab");
        await Assert.That(art).DoesNotContain("中");
        await AssertNoOrphanWideTails(buffer);
    }

    [Test]
    public async Task PanelChrome_WideTitleRow_KeepsRuleAlignment()
    {
        var buffer = TestRender.Buffer(12, 1);

        PanelChrome.PaintTitleRow(buffer, 0, 0, 12, "中文标题");

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("中文标题");
        await Assert.That(buffer.Get(11, 0).Rune).IsEqualTo((int)PanelChrome.RuleGlyph);
        await Assert.That(buffer.Get(10, 0).Rune).IsEqualTo((int)' ');
    }

    [Test]
    public async Task BorderPanel_WideTitle_DoesNotOverwriteCornerOrOverflowRect()
    {
        var panel = new BorderPanel("p", 4, 2, title: "中中中") { Rect = new Rect(0, 0, 7, 3) };
        var buffer = Sentinel(12, 5);

        panel.Paint(buffer);

        Rect rect = panel.Rect;
        await Assert.That(buffer.Get(6, 0).Rune).IsEqualTo((int)'┐');
        await Assert.That(buffer.Get(0, 0).Rune).IsEqualTo((int)'┌');
        await AssertUntouchedOutside(buffer, rect, '#');
    }

    [Test]
    public async Task SideBarView_TinyGlideRect_ClearsStaleCells()
    {
        var buffer = Sentinel(16, 10);
        var rect = new Rect(0, 0, 5, 3);

        SideBarView.Paint(buffer, rect, SideBarState.Empty);

        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 5; x++)
            {
                await Assert.That(buffer.Get(x, y).Rune).IsNotEqualTo('#');
            }
        }
    }

    [Test]
    public async Task StatusPanel_ChromeOn_FillsEveryRowOfItsRect()
    {
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var panel = new StatusPanel("s", status, 10, 1) { ShowChrome = true };
        var buffer = Sentinel(20, 3);
        panel.Rect = new Rect(0, 0, 20, 3);

        panel.Paint(buffer);

        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                await Assert.That(buffer.Get(x, y).Style.Bg).IsEqualTo(ChatPalette.Panel);
            }
        }
    }

    [Test]
    public async Task ComposerPanel_Paint_ClearsEveryCellOfItsRect()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("hi");
        var panel = new ComposerPanel("c", composer, 10, 4) { ShowChrome = true };
        var buffer = Sentinel(16, 6);
        var rect = new Rect(0, 0, 16, 4);
        panel.Rect = rect;

        panel.Paint(buffer);

        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                await Assert.That(buffer.Get(x, y).Rune).IsNotEqualTo('#');
            }
        }

        await AssertUntouchedOutside(buffer, rect, '#');
    }

    [Test]
    public async Task Timeline_Paint_BlanksGapRowsBetweenContentAndInput()
    {
        var tl = new VirtualizedChatTimeline { ShowSeparators = true };
        tl.Append(new AssistantMarkdownBlock("short\n"));
        _ = tl.PrepareFrame(24, 10);
        var buffer = Sentinel(24, 10);
        var rect = new Rect(0, 0, 24, 10);

        tl.Paint(buffer, rect);

        for (int y = 0; y < 10; y++)
        {
            for (int x = 0; x < 24; x++)
            {
                await Assert.That(buffer.Get(x, y).Rune).IsNotEqualTo('#');
            }
        }
    }
}
