using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel("pty")]
public class AssistantMarkdownTableTests
{
    private const string ThreeColumnTable = """
        Intro

        | name | значение | count |
        | :--- | :---: | ---: |
        | alpha | привет | 1 |
        | beta | мир | 22 |
        """;

    private static (AssistantMarkdownBlock Block, ScreenBuffer Buffer, string Art) Render(string source, int width = 48)
    {
        var block = new AssistantMarkdownBlock(source);
        int height = block.Measure(width).MinLines;
        var buffer = TestRender.Buffer(width, height);
        block.Paint(TestRender.Ctx(buffer, width, height));
        return (block, buffer, TestRender.Art(buffer));
    }

    [Test]
    public async Task GfmTable_RendersThroughTableBlock_WithBordersAlignmentAndCyrillic()
    {
        var (_, _, art) = Render(ThreeColumnTable, 60);
        await Assert.That(art).Contains("┌");
        await Assert.That(art).Contains("┬");
        await Assert.That(art).Contains("┼");
        await Assert.That(art).Contains("┴");
        await Assert.That(art).Contains("┐");
        await Assert.That(art).Contains("│ alpha");
        await Assert.That(art).Contains("привет");
        await Assert.That(art).Contains("мир");
        await Assert.That(art).Contains("22");
        await Assert.That(art).DoesNotContain("| name |");

        string[] lines = art.Split('\n');
        string countRow = lines.First(l => l.Contains("22", StringComparison.Ordinal));
        string header = lines.First(l => l.Contains("count", StringComparison.Ordinal));
        await Assert.That(countRow.IndexOf("22", StringComparison.Ordinal) + 2)
            .IsEqualTo(header.IndexOf("count", StringComparison.Ordinal) + "count".Length);
    }

    [Test]
    public async Task Golden_ThreeColumnTable_AlignedBoxDrawing()
    {
        const string doc = """
            | id | name | сумма |
            | --- | :---: | ---: |
            | 1 | ada | 10 |
            | 2 | боб | 200 |
            """;
        var (_, _, art) = Render(doc, 40);
        string[] rows = art.Split('\n').Select(l => l.TrimEnd()).ToArray();
        await Assert.That(rows[0]).IsEqualTo("┌─────┬──────┬───────┐");
        await Assert.That(rows[1]).IsEqualTo("│ id  │ name │ сумма │");
        await Assert.That(rows[2]).IsEqualTo("├─────┼──────┼───────┤");
        await Assert.That(rows[3]).IsEqualTo("│ 1   │ ada  │    10 │");
        await Assert.That(rows[4]).IsEqualTo("│ 2   │ боб  │   200 │");
        await Assert.That(rows[5]).IsEqualTo("└─────┴──────┴───────┘");
    }

    [Test]
    public async Task LongTable_InsideAssistantBlock_CollapsesAndExpands()
    {
        string rows = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"| r{i:00} | {i} | v{i} |"));
        string source = "| a | b | c |\n| --- | --- | --- |\n" + rows;
        var block = new AssistantMarkdownBlock(source);
        int collapsed = block.Measure(60).MinLines;
        var buffer = TestRender.Buffer(60, collapsed);
        block.Paint(TestRender.Ctx(buffer, 60, collapsed));
        string collapsedArt = TestRender.Art(buffer);
        await Assert.That(collapsedArt).Contains("… ещё");
        await Assert.That(collapsedArt).DoesNotContain("r12");

        block.SetExpanded(true);
        int expanded = block.Measure(60).MinLines;
        await Assert.That(expanded).IsGreaterThan(collapsed);
        var expandedBuffer = TestRender.Buffer(60, expanded);
        block.Paint(TestRender.Ctx(expandedBuffer, 60, expanded));
        string expandedArt = TestRender.Art(expandedBuffer);
        await Assert.That(expandedArt).Contains("r12");
        await Assert.That(expandedArt).Contains("└");
    }

    [Test]
    public async Task CodeFence_CopyButton_CopiesSnippetViaOsc52AndRaisesToast()
    {
        const string source = "```csharp\nvar x = 1;\nConsole.WriteLine(x);\n```\n";
        var block = new AssistantMarkdownBlock(source);
        int height = block.Measure(60).MinLines;
        var buffer = TestRender.Buffer(60, height);
        block.Paint(TestRender.Ctx(buffer, 60, height));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("[copy]");

        int row = -1;
        int col = -1;
        for (int y = 0; y < buffer.Rows && row < 0; y++)
        {
            for (int x = 0; x <= buffer.Cols - 6; x++)
            {
                if (buffer.Get(x, y).Rune == '[' && buffer.Get(x + 1, y).Rune == 'c'
                    && buffer.Get(x + 5, y).Rune == ']')
                {
                    col = x;
                    row = y;
                    break;
                }
            }
        }

        await Assert.That(row).IsGreaterThanOrEqualTo(0);
        await Assert.That(block.TryHitCodeCopy(col, row, out string snippet)).IsTrue();
        await Assert.That(snippet).IsEqualTo("var x = 1;\nConsole.WriteLine(x);");

        var timeline = new VirtualizedChatTimeline();
        var copyBlock = new AssistantMarkdownBlock(source);
        timeline.Append(copyBlock);
        _ = timeline.PrepareFrame(60, 10);
        var timelineBuffer = TestRender.Buffer(60, 10);
        timeline.Paint(timelineBuffer, new Rect(0, 0, 60, 10));
        string written = string.Empty;
        var toasts = new ToastOverlay();
        bool copied = CodeBlockCopy.TryHandle(timeline, col, row, toasts, seq => written = seq);
        await Assert.That(copied).IsTrue();
        await Assert.That(written).IsEqualTo(Osc52Clipboard.Encode("var x = 1;\nConsole.WriteLine(x);"));
        await Assert.That(toasts.Count).IsEqualTo(1);
    }
}
