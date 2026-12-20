using System.Text;
using Harbor.Terminal.Abstractions.ViewModels;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

// [UX2] #262: universal 10-line collapse + unified expand gesture
// (Enter/click/space) across all Chat/Widgets block types, on top of the
// merged ICollapsibleChatBlock mixin (#313). Rendering reads global
// TerminalColorPalette — serialized vs theme tests.
[NotInParallel("pty")]
public class Ux2CollapseTests
{
    private static (FakeEventBus Bus, ChatTimelinePanel Panel, ChatScreenBridge Bridge) Setup(
        string model = "m")
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        var status = new StatusViewModel { Model = model };
        var bridge = new ChatScreenBridge(bus, panel, status);
        return (bus, panel, bridge);
    }

    private static string LongText(int lines) =>
        string.Join("\n", Enumerable.Range(1, lines).Select(i => $"line-{i:00}"));

    [Test]
    public async Task UserBlock_LongBody_Collapses_WithHiddenTail()
    {
        var block = new UserBlock(LongText(15));
        await Assert.That(block.MaxBodyLines).IsEqualTo(10);
        await Assert.That(block.IsExpanded).IsFalse();
        // Header + 10 body rows + overflow tail + gap row.
        await Assert.That(block.Measure(40).MinLines).IsEqualTo(13);

        var buffer = TestRender.Buffer(40, 13);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("YOU");
        await Assert.That(art).Contains("line-01");
        await Assert.That(art).Contains("line-10");
        await Assert.That(art).Contains("... (5 hidden)");
        await Assert.That(art).DoesNotContain("line-11");

        block.ToggleExpanded();
        await Assert.That(block.Measure(40).MinLines).IsEqualTo(17);
        var expanded = TestRender.Buffer(40, 17);
        block.Paint(TestRender.Ctx(expanded));
        string expandedArt = TestRender.Art(expanded);
        await Assert.That(expandedArt).Contains("line-15");
        await Assert.That(expandedArt).DoesNotContain("hidden");
    }

    [Test]
    public async Task UserBlock_ShortBody_PaintsFully()
    {
        var block = new UserBlock("hello world again");
        await Assert.That(block.Measure(14).MinLines).IsEqualTo(4);

        var buffer = TestRender.Buffer(14, 4);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("again");
        await Assert.That(art).DoesNotContain("hidden");
    }

    [Test]
    public async Task SystemBlock_LongNotice_Collapses_WithHiddenTail()
    {
        var block = new SystemBlock(LongText(12));
        await Assert.That(block.MaxBodyLines).IsEqualTo(10);
        await Assert.That(block.IsExpanded).IsFalse();
        await Assert.That(block.Measure(40).MinLines).IsEqualTo(11);

        var buffer = TestRender.Buffer(40, 11);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("line-10");
        await Assert.That(art).Contains("... (2 hidden)");
        await Assert.That(art).DoesNotContain("line-11");

        block.SetExpanded(true);
        await Assert.That(block.Measure(40).MinLines).IsEqualTo(12);
    }

    [Test]
    public async Task DiffBlock_LongDiff_Collapses_WithHiddenTail()
    {
        string diff = "diff --git a/f b/f\nindex 111..222 100644\n--- a/f\n+++ b/f\n@@ -1,8 +1,9 @@\n"
            + string.Join("\n", Enumerable.Range(1, 11).Select(i => $" ctx-{i:00}"));
        var block = new DiffBlock(diff);
        await Assert.That(block.MaxBodyLines).IsEqualTo(10);
        await Assert.That(block.IsExpanded).IsFalse();
        // 4 file headers + 1 hunk + 11 context = 16 rows → 10 + tail.
        await Assert.That(block.Measure(60).MinLines).IsEqualTo(11);

        var buffer = TestRender.Buffer(60, 11);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("ctx-01");
        await Assert.That(art).Contains("... (6 hidden)");
        await Assert.That(art).DoesNotContain("ctx-11");

        block.ToggleExpanded();
        await Assert.That(block.Measure(60).MinLines).IsEqualTo(16);
    }

    [Test]
    public async Task TableBlock_ManyRows_Collapses_KeepingFrame()
    {
        var rows = Enumerable.Range(1, 12)
            .Select(i => (IReadOnlyList<string>)[$"r{i:00}", $"{i}"])
            .ToList();
        var table = new Harbor.Terminal.Abstractions.Rendering.GfmTable(
            ["name", "n"],
            rows,
            [Harbor.Terminal.Abstractions.Rendering.GfmAlign.Left,
             Harbor.Terminal.Abstractions.Rendering.GfmAlign.Right]);
        var block = new TableBlock(table);
        await Assert.That(block.MaxBodyLines).IsEqualTo(10);
        await Assert.That(block.IsExpanded).IsFalse();
        // 4 + 12 = 16 rows → top slice + tail + bottom rule = 11.
        await Assert.That(block.Measure(40).MinLines).IsEqualTo(11);

        string art = TestRender.Art(block, 40, 11);
        await Assert.That(art).Contains("┌");
        await Assert.That(art).Contains("└");
        await Assert.That(art).Contains("... (6 hidden)");
        await Assert.That(art).DoesNotContain("r12");

        block.ToggleExpanded();
        await Assert.That(block.Measure(40).MinLines).IsEqualTo(16);
        var expanded = TestRender.Buffer(40, 16);
        block.Paint(TestRender.Ctx(expanded));
        await Assert.That(TestRender.Art(expanded)).Contains("r12");
    }

    [Test]
    public async Task AssistantMarkdownBlock_Defaults_CollapsedWithUniversalBudget()
    {
        var block = new AssistantMarkdownBlock("# Title\ntext line");
        await Assert.That(block.MaxBodyLines).IsEqualTo(10);
        await Assert.That(block.IsExpanded).IsFalse();
        // Short answer: headerless 2 body rows + gap row, as before.
        await Assert.That(block.Measure(20).MinLines).IsEqualTo(3);

        var longBlock = new AssistantMarkdownBlock(LongText(15));
        int collapsed = longBlock.Measure(40).MinLines;
        longBlock.SetExpanded(true);
        int expanded = longBlock.Measure(40).MinLines;
        await Assert.That(collapsed).IsLessThan(expanded);
    }

    [Test]
    public async Task Enter_And_Space_Toggle_Newest_Collapsible_Via_Bridge()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Simple(KeyCode.Enter))).IsFalse();

            var user = new UserBlock(LongText(15));
            panel.Timeline.Append(user);

            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
            await Assert.That(user.IsExpanded).IsTrue();

            user.SetExpanded(false);
            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Char(new Rune(' ')))).IsTrue();
            await Assert.That(user.IsExpanded).IsTrue();

            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Char(new Rune('x')))).IsFalse();
        }
    }

    [Test]
    public async Task Click_On_UserHeader_Toggles_Via_Bridge()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            var user = new UserBlock(LongText(15));
            panel.Timeline.Append(user);

            var tl = panel.Timeline;
            tl.PrepareFrame(40, 20);
            tl.Paint(TestRender.Buffer(40, 20), new Rect(0, 0, 40, 20)); // registers the header rect

            await Assert.That(bridge.TryRouteToolCardClick(
                new Input.MouseEvent(Input.MouseEventType.Press, Input.MouseButton.Left, 5, 0, EngineInput.KeyModifiers.None))).IsTrue();
            await Assert.That(user.IsExpanded).IsTrue();

            await Assert.That(bridge.TryRouteToolCardClick(
                new Input.MouseEvent(Input.MouseEventType.Press, Input.MouseButton.Right, 5, 0, EngineInput.KeyModifiers.None))).IsFalse();
        }
    }

    [Test]
    public async Task Enter_And_Space_Skip_Trailing_NonOverflowing_SystemBlock()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            var answer = new AssistantMarkdownBlock(LongText(15));
            var notice = new SystemBlock("⧉ скопировано 3 симв.");
            panel.Timeline.Append(answer);
            panel.Timeline.Append(notice);

            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
            await Assert.That(answer.IsExpanded).IsTrue();
            await Assert.That(notice.IsExpanded).IsFalse();

            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Char(new Rune(' ')))).IsTrue();
            await Assert.That(answer.IsExpanded).IsFalse();
            await Assert.That(notice.IsExpanded).IsFalse();
        }
    }

    [Test]
    public async Task Enter_With_No_Overflowing_Block_IsNoOp()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            var notice = new SystemBlock("⧉ скопировано 3 симв.");
            var shortAnswer = new AssistantMarkdownBlock("короткий ответ");
            panel.Timeline.Append(shortAnswer);
            panel.Timeline.Append(notice);

            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Simple(KeyCode.Enter))).IsFalse();
            await Assert.That(bridge.TryRouteToolCardKey(KeyEvent.Char(new Rune(' ')))).IsFalse();
            await Assert.That(shortAnswer.IsExpanded).IsFalse();
            await Assert.That(notice.IsExpanded).IsFalse();
        }
    }

    [Test]
    public async Task AssistantMarkdownBlock_Collapsed_Shows_ClickAffordance_AndFullRawText()
    {
        const string source = "line-01\nline-02\nline-03\nline-04\nline-05\nline-06\nline-07\nline-08\nline-09\nline-10\nline-11\nline-12\nline-13\nline-14\nline-15";
        var block = new AssistantMarkdownBlock(source, "● m");
        int collapsedHeight = block.Measure(80).MinLines;
        var buffer = TestRender.Buffer(80, collapsedHeight);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("… ещё 5 строк · клик/Enter");
        await Assert.That(block.RawText()).IsEqualTo(source);

        block.SetExpanded(true);
        var expanded = TestRender.Buffer(80, block.Measure(80).MinLines);
        block.Paint(TestRender.Ctx(expanded));
        await Assert.That(TestRender.Art(expanded)).DoesNotContain("клик/Enter");
        await Assert.That(block.RawText()).IsEqualTo(source);
    }

    [Test]
    public async Task AssistantMarkdownBlock_Click_On_Hint_Row_And_Header_Toggles_Via_Bridge()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            var answer = new AssistantMarkdownBlock(LongText(15), "● m");
            panel.Timeline.Append(answer);

            var tl = panel.Timeline;
            tl.ShowSeparators = true;
            tl.PrepareFrame(40, 20);
            tl.Paint(TestRender.Buffer(40, 20), new Rect(0, 0, 40, 20));

            // Hint row: header (1) + 10 body rows + marker at row 11; gutter col 1 is clickable.
            await Assert.That(bridge.TryRouteToolCardClick(
                new Input.MouseEvent(Input.MouseEventType.Press, Input.MouseButton.Left, 1, 11, EngineInput.KeyModifiers.None))).IsTrue();
            await Assert.That(answer.IsExpanded).IsTrue();

            // Header row accepts the full feed row width as well.
            await Assert.That(bridge.TryRouteToolCardClick(
                new Input.MouseEvent(Input.MouseEventType.Press, Input.MouseButton.Left, 1, 0, EngineInput.KeyModifiers.None))).IsTrue();
            await Assert.That(answer.IsExpanded).IsFalse();
        }
    }

    [Test]
    public async Task AssistantMarkdownBlock_ScrolledPaint_Keeps_Visible_HintRow_Hit()
    {
        var block = new AssistantMarkdownBlock(LongText(15), "● m");
        var buffer = TestRender.Buffer(40, 8);
        var ctx = new Harbor.Ui.Framework.Rendering.Widgets.BlockPaintContext(
            buffer, new Rect(0, 0, 40, 8), 0, skipRows: 5);
        block.Paint(ctx);

        await Assert.That(block.TryHitHeader(5, 0)).IsFalse(); // header scrolled off
        await Assert.That(block.TryHitHeader(5, 6)).IsTrue();  // marker at row 11 - skip 5
        await Assert.That(block.TryHitHeader(5, 5)).IsFalse();
    }

    [Test]
    public async Task AssistantMarkdownBlock_ExpandedState_SurvivesResize()
    {
        var block = new AssistantMarkdownBlock(LongText(15), "● m");
        block.SetExpanded(true);
        int wide = block.Measure(80).MinLines;
        int narrow = block.Measure(24).MinLines;

        await Assert.That(block.IsExpanded).IsTrue();
        await Assert.That(narrow).IsGreaterThanOrEqualTo(wide);

        var buffer = TestRender.Buffer(24, Math.Min(narrow, 20));
        block.Paint(TestRender.Ctx(buffer, 24, buffer.Rows));
        await Assert.That(block.IsExpanded).IsTrue();

        await Assert.That(block.Measure(80).MinLines).IsGreaterThan(0);
        await Assert.That(block.IsExpanded).IsTrue();
    }

    [Test]
    public async Task ExpandAll_And_CollapseAll_UpdateEligibleBlocks_AndSurviveRedraw()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            var user = new UserBlock(LongText(15));
            var answer = new AssistantMarkdownBlock(LongText(15));
            var notice = new SystemBlock("ok");
            panel.Timeline.Append(user);
            panel.Timeline.Append(answer);
            panel.Timeline.Append(notice);

            var tl = panel.Timeline;
            tl.PrepareFrame(80, 45);
            await Assert.That(bridge.ExpandAllBlocks()).IsEqualTo(2);
            await Assert.That(user.IsExpanded).IsTrue();
            await Assert.That(answer.IsExpanded).IsTrue();
            await Assert.That(notice.IsExpanded).IsFalse();

            tl.PrepareFrame(80, 45);
            tl.Paint(TestRender.Buffer(80, 45), new Rect(0, 0, 80, 45));
            await Assert.That(answer.IsExpanded).IsTrue();
            await Assert.That(user.IsExpanded).IsTrue();

            await Assert.That(bridge.CollapseAllBlocks()).IsEqualTo(2);
            await Assert.That(user.IsExpanded).IsFalse();
            await Assert.That(answer.IsExpanded).IsFalse();
            await Assert.That(notice.IsExpanded).IsFalse();

            tl.PrepareFrame(80, 45);
            tl.Paint(TestRender.Buffer(80, 45), new Rect(0, 0, 80, 45));
            await Assert.That(answer.IsExpanded).IsFalse();
        }
    }

    [Test]
    public async Task StreamingToFinal_Replacement_Preserves_ExpandedState()
    {
        var (_, panel, bridge) = Setup();
        using (bridge)
        {
            var coalescer = new StreamCoalescer(panel, new StatusViewModel());
            coalescer.StartThinkingStream();
            coalescer.IncomingThinking("first thought\nsecond thought\n");
            var streaming = (StreamingThinkingBlock)panel.Timeline.BlockAt(0);
            streaming.SetExpanded(true);

            coalescer.FinishThinkingStream();
            var final = (ThinkingBlock)panel.Timeline.BlockAt(0);
            await Assert.That(final.IsExpanded).IsTrue();
        }
    }
}
