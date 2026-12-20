using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

public class VirtualizedChatTimelineTests
{
    private sealed class FixedBlock : IChatBlock
    {
        public FixedBlock(string text, int lines) => Text = text;
        public string Text { get; }
        public int MeasuredWidth { get; private set; } = -1;
        public Rect PaintedRect { get; private set; }
        public string Kind => "fixed";
        public bool IsStreamContinuation => false;
        public int BudgetBytes => 64;
        public BlockMeasure Measure(int width)
        {
            MeasuredWidth = width;
            return BlockMeasure.Exact(1);
        }

        public int CheapEstimate(int width) => 1;

        public void Paint(in BlockPaintContext ctx)
        {
            PaintedRect = ctx.Rect;
            ctx.Buffer.SetText(ctx.Rect.X, ctx.Rect.Y, Text, CellStyle.Plain);
        }

        public string RawText() => Text;
    }

    [Test]
    public async Task FollowTail_SticksToBottomOnAppend()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 30; i++)
        {
            tl.Append(new UserBlock($"m{i}"));
            _ = tl.PrepareFrame(width: 40, viewportH: 10);
        }

        await Assert.That(tl.FollowTail).IsTrue();
        await Assert.That(tl.ScrollY).IsEqualTo(tl.TotalHeight - 10);
        await Assert.That(tl.BlockAt(29).RawText()).Contains("m29");
    }

    [Test]
    public async Task ScrollUp_Unpins_AppendKeepsViewport_ScrollToEndRepins()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 20; i++)
        {
            tl.Append(new SystemBlock($"line {i}"));
        }

        _ = tl.PrepareFrame(40, 5);

        tl.ScrollUp(7);
        long pinnedY = tl.ScrollY;
        await Assert.That(tl.FollowTail).IsFalse();

        tl.Append(new SystemBlock("new arrival"));
        _ = tl.PrepareFrame(40, 5);
        await Assert.That(tl.ScrollY).IsEqualTo(0); // view resets on append when not following tail

        tl.ScrollToEnd(viewportHeight: 5);
        _ = tl.PrepareFrame(40, 5);
        await Assert.That(tl.FollowTail).IsTrue();
        await Assert.That(tl.BlockAt(tl.Count - 1).RawText()).IsEqualTo("new arrival");
    }

    [Test]
    public async Task Paint_TouchesOnlyViewportRect()
    {
        var buffer = TestRender.Buffer(40, 12);
        buffer.FillAll(Cell.From(new Rune('.'), CellStyle.Plain));

        var tl = new VirtualizedChatTimeline();
        tl.Append(new FixedBlock("TOP", 1));
        for (int i = 0; i < 10; i++)
        {
            tl.Append(new FixedBlock($"mid{i}", 1));
        }
        tl.Append(new FixedBlock("BOTTOM", 1));
        _ = tl.PrepareFrame(40, 4); // viewport = last 4 rows

        // Rect is the bottom slice of a taller screen: rows 8..11, cols 2..31.
        // Viewport shows the last 4 blocks: mid7..mid9 + BOTTOM.
        var rect = new Rect(2, 8, 30, 4);
        tl.Paint(buffer, rect);

        string art = TestRender.Art(buffer);
        var rows = art.Split('\n');

        // Rows above the rect stay untouched filler.
        await Assert.That(rows[0].Contains("TOP")).IsFalse();
        await Assert.That(rows[7].Contains("mid")).IsFalse();
        // First visible row paints inside the rect columns.
        await Assert.That(rows[8]).DoesNotStartWith("mid");   // col 0-1 untouched
        await Assert.That(rows[8].Contains("mid7")).IsTrue();
        await Assert.That(rows[11].Contains("BOTTOM")).IsTrue();
        // Nothing painted beyond the rect's right edge.
        await Assert.That(rows[11].Substring(32)).IsEqualTo("........");
    }

    [Test]
    public async Task Clear_ThenPaint_BlanksTheTimelineRect()
    {
        var buffer = TestRender.Buffer(40, 8);
        buffer.FillAll(Cell.From(new Rune('.'), CellStyle.Plain));

        var tl = new VirtualizedChatTimeline();
        tl.Append(new FixedBlock("hello", 1));
        _ = tl.PrepareFrame(40, 4);
        var rect = new Rect(2, 1, 30, 4);
        tl.Paint(buffer, rect);
        await Assert.That(TestRender.Art(buffer)).Contains("hello");

        tl.Clear();
        _ = tl.PrepareFrame(40, 4);
        tl.Paint(buffer, rect);

        string art = TestRender.Art(buffer);
        await Assert.That(art).DoesNotContain("hello");
        await Assert.That(art.Split('\n')[1].Substring(2, 30)).IsEqualTo(new string(' ', 30));
    }

    [Test]
    public async Task Clear_ThenPaint_WithoutPrepareFrame_BlanksTheTimelineRect()
    {
        var buffer = TestRender.Buffer(40, 8);
        buffer.FillAll(Cell.From(new Rune('.'), CellStyle.Plain));

        var tl = new VirtualizedChatTimeline();
        tl.Append(new FixedBlock("hello", 1));
        _ = tl.PrepareFrame(40, 4);
        var rect = new Rect(2, 1, 30, 4);
        tl.Paint(buffer, rect);
        await Assert.That(TestRender.Art(buffer)).Contains("hello");

        tl.Clear();
        tl.Paint(buffer, rect);

        string art = TestRender.Art(buffer);
        await Assert.That(art).DoesNotContain("hello");
        await Assert.That(art.Split('\n')[1].Substring(2, 30)).IsEqualTo(new string(' ', 30));
    }

    [Test]
    public async Task EmptyTimeline_PaintWithoutPrepare_BlanksRect()
    {
        var buffer = TestRender.Buffer(24, 5);
        buffer.FillAll(Cell.From(new Rune('.'), CellStyle.Plain));
        var tl = new VirtualizedChatTimeline();
        var rect = new Rect(1, 1, 20, 3);

        tl.Paint(buffer, rect);

        string[] rows = TestRender.Art(buffer).Split('\n');
        for (int y = 1; y <= 3; y++)
        {
            await Assert.That(rows[y].Substring(1, 20)).IsEqualTo(new string(' ', 20));
        }
    }

    [Test]
    public async Task AppendBeforePaint_WithoutPrepare_PaintsTheNewBlock()
    {
        var buffer = TestRender.Buffer(40, 6);
        var tl = new VirtualizedChatTimeline();
        tl.Append(new FixedBlock("first", 1));
        _ = tl.PrepareFrame(40, 4);
        var rect = new Rect(0, 0, 40, 4);
        tl.Paint(buffer, rect);

        tl.Append(new FixedBlock("second", 1));
        tl.Paint(buffer, rect);

        await Assert.That(TestRender.Art(buffer)).Contains("second");
    }

    [Test]
    public async Task WidthChange_KeepsAnchorBlockStable()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 40; i++)
        {
            tl.Append(new AssistantMarkdownBlock($"block number {i} with some words to wrap"));
        }

        tl.ScrollUp(1000); // unpin & go somewhere mid-history
        _ = tl.PrepareFrame(60, 8);
        int topBefore = tl.VisibleRange(8).First;
        var anchorText = tl.BlockAt(topBefore).RawText();

        _ = tl.PrepareFrame(25, 8);          // width change
        int topAfter = tl.VisibleRange(8).First;
        var afterText = tl.BlockAt(topAfter).RawText();

        await Assert.That(afterText).IsEqualTo(anchorText);
    }

    [Test]
    public async Task Budget_EvictsOldestButNeverTheNewest()
    {
        var tl = new VirtualizedChatTimeline { BudgetBytes = 200 };
        for (int i = 0; i < 50; i++)
        {
            tl.Append(new UserBlock(new string('x', 60)));
        }

        await Assert.That(tl.Count).IsLessThan(50);
        await Assert.That(tl.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(tl.PrepareFrame(40, 6)).IsNotEqualTo(LayoutOutcome.Unchanged);
    }

    [Test]
    public async Task ReplaceLast_CommitsStreamPlaceholder()
    {
        var tl = new VirtualizedChatTimeline();
        var stream = new StreamingMarkdownBlock();
        stream.Push("# streaming ");
        stream.Push("answer");
        tl.Append(stream);
        _ = tl.PrepareFrame(40, 6);

        tl.ReplaceLast(new AssistantMarkdownBlock("# done\n"));
        _ = tl.PrepareFrame(40, 6);

        await Assert.That(tl.Count).IsEqualTo(1);
        // v2 assistant block: dim model header + content line.
        await Assert.That(tl.TotalHeight).IsEqualTo(2);
        await Assert.That(tl.BlockAt(0).Kind).IsEqualTo("assistant");
    }

    [Test]
    public async Task MaxLines_EvictsOldestKeepsNewest()
    {
        var tl = new VirtualizedChatTimeline { MaxLines = 5 };
        for (int i = 0; i < 12; i++)
        {
            tl.Append(new SystemBlock($"line {i}"));
        }

        await Assert.That(tl.Count).IsEqualTo(5);
        await Assert.That(tl.BlockAt(0).RawText()).IsEqualTo("line 7");
        await Assert.That(tl.BlockAt(tl.Count - 1).RawText()).IsEqualTo("line 11");
    }

    [Test]
    public async Task Append_ScrollEndTrue_YanksUnpinnedView()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 20; i++)
        {
            tl.Append(new SystemBlock($"line {i}"));
        }

        _ = tl.PrepareFrame(40, 5);
        tl.ScrollUp(7);
        await Assert.That(tl.FollowTail).IsFalse();

        tl.Append(new SystemBlock("explicit yank"), scrollEnd: true);
        _ = tl.PrepareFrame(40, 5);
        await Assert.That(tl.FollowTail).IsTrue();
        await Assert.That(tl.ScrollY).IsEqualTo(tl.TotalHeight - 5);
    }

    [Test]
    public async Task Append_ScrollEndFalse_KeepsPinnedViewUnpinned()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 20; i++)
        {
            tl.Append(new SystemBlock($"line {i}"));
        }

        _ = tl.PrepareFrame(40, 5);
        await Assert.That(tl.FollowTail).IsTrue();

        tl.Append(new SystemBlock("background arrival"), scrollEnd: false);
        await Assert.That(tl.FollowTail).IsFalse();
    }

    [Test]
    public async Task ReadingMeasure_CapsAt120_AndChromePadsContent()
    {
        var probe = new FixedBlock("probe", 1);
        var tl = new VirtualizedChatTimeline { ShowSeparators = true };
        tl.Append(probe);
        _ = tl.PrepareFrame(200, 8);
        var buffer = TestRender.Buffer(200, 8);
        tl.Paint(buffer, new Rect(0, 0, 200, 8));

        await Assert.That(probe.MeasuredWidth).IsEqualTo(VirtualizedChatTimeline.MaxReadingWidth);
        await Assert.That(probe.PaintedRect.X).IsEqualTo(VirtualizedChatTimeline.FeedLeftPadding);
        await Assert.That(probe.PaintedRect.Width).IsEqualTo(VirtualizedChatTimeline.MaxReadingWidth);

        var legacy = new VirtualizedChatTimeline();
        var legacyProbe = new FixedBlock("legacy", 1);
        legacy.Append(legacyProbe);
        _ = legacy.PrepareFrame(200, 8);
        legacy.Paint(TestRender.Buffer(200, 8), new Rect(0, 0, 200, 8));
        await Assert.That(legacyProbe.MeasuredWidth).IsEqualTo(VirtualizedChatTimeline.MaxReadingWidth);
        await Assert.That(legacyProbe.PaintedRect.X).IsEqualTo(0);
    }

    [Test]
    public async Task ChromeFeed_Overflow_PaintsOverlayThumb()
    {
        var tl = new VirtualizedChatTimeline { ShowSeparators = true };
        for (int i = 0; i < 20; i++)
        {
            tl.Append(new UserBlock($"prompt {i}"));
        }

        _ = tl.PrepareFrame(40, 6);
        var buffer = TestRender.Buffer(40, 6);
        tl.Paint(buffer, new Rect(0, 0, 40, 6));

        bool thumb = false;
        for (int y = 0; y < 6; y++)
        {
            if (buffer.Get(39, y).Rune == (int)VirtualizedChatTimeline.ScrollbarThumbGlyph)
            {
                thumb = true;
                break;
            }
        }

        await Assert.That(thumb).IsTrue();

        var fits = new VirtualizedChatTimeline { ShowSeparators = true };
        fits.Append(new UserBlock("short"));
        _ = fits.PrepareFrame(40, 6);
        var fitBuffer = TestRender.Buffer(40, 6);
        fits.Paint(fitBuffer, new Rect(0, 0, 40, 6));
        bool fitThumb = false;
        for (int y = 0; y < 6; y++)
        {
            fitThumb |= fitBuffer.Get(39, y).Rune == (int)VirtualizedChatTimeline.ScrollbarThumbGlyph;
        }

        await Assert.That(fitThumb).IsFalse();
    }

    [Test]
    public async Task VirtualSize_ReportsWidthAndSettledHeight()
    {
        var tl = new VirtualizedChatTimeline();
        await Assert.That(tl.VirtualSize.Width).IsEqualTo(0);
        for (int i = 0; i < 6; i++)
        {
            tl.Append(new SystemBlock($"line {i}"));
        }

        _ = tl.PrepareFrame(40, 5);
        await Assert.That(tl.VirtualSize.Width).IsEqualTo(40);
        await Assert.That(tl.VirtualSize.Height).IsEqualTo(tl.TotalHeight);
    }
}
