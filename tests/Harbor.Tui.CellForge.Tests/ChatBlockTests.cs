using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

// #58: serialized vs theme tests — rendering reads global TerminalColorPalette.
[NotInParallel("pty")]
public class ChatBlockTests
{
    [Test]
    public async Task UserBlock_Measure_WrapsBodyUnderPrefix()
    {
        var block = new UserBlock("hello brave new world");
        // v2 bubble: header row + gap row cost 2; body wraps at width-2 (gutter).
        await Assert.That(block.Measure(12).IsExact).IsTrue();
        await Assert.That(block.Measure(12).MinLines).IsEqualTo(5);
        await Assert.That(block.Measure(80).MinLines).IsEqualTo(3);
    }

    [Test]
    public async Task UserBlock_Paint_PrefixOnlyOnFirstLine()
    {
        var buffer = TestRender.Buffer(14, 4);
        var block = new UserBlock("hello world again");
        block.Paint(TestRender.Ctx(buffer));

        string art = TestRender.Art(buffer);
        var rows = art.Split('\n');
        await Assert.That(rows[0].TrimEnd()).IsEqualTo("YOU"); // v2 accent header aligned with the body bar
        await Assert.That(rows[1].TrimEnd()).IsEqualTo("│ hello world");
        await Assert.That(rows[2].TrimEnd()).IsEqualTo("│ again"); // bar repeats, text aligns
        await Assert.That(string.IsNullOrWhiteSpace(rows[3])).IsTrue(); // trailing gap row
    }

    [Test]
    public async Task SystemBlock_PaintsDimItalic()
    {
        var buffer = TestRender.Buffer(20, 1);
        var block = new SystemBlock("compacting…");
        block.Paint(TestRender.Ctx(buffer));

        var cell = buffer.Get(0, 0);
        await Assert.That((int)(cell.Style.Attrs & StyleAttr.Dim)).IsNotEqualTo(0);
        await Assert.That((int)(cell.Style.Attrs & StyleAttr.Italic)).IsNotEqualTo(0);
        await Assert.That(block.RawText()).IsEqualTo("compacting…");
    }

    [Test]
    public async Task ToolCallBlock_Running_IsSingleHeaderLine()
    {
        var block = new ToolCallBlock(new ToolCallInfo("t1", "bash", "ls -la"));
        await Assert.That(block.State.Status).IsEqualTo(ToolCallState.Running);
        var m = block.Measure(40);
        await Assert.That((m.MinLines, m.MaxLines)).IsEqualTo((1, 1));
    }

    [Test]
    public async Task ToolCallBlock_Complete_ShowsStatusDurationAndCollapsedBody()
    {
        var block = new ToolCallBlock(new ToolCallInfo("t1", "read", "src/a.cs"))
        {
            MaxBodyLines = 2,
        };
        block.State.Complete(new ToolResultBody("l1\nl2\nl3\n", isError: false, TimeSpan.FromMilliseconds(850)));

        var m = block.Measure(60);
        await Assert.That(m.MinLines).IsEqualTo(1 /*header*/ + 2 /*body*/ + 1 /*continuation*/);

        var buffer = TestRender.Buffer(40, m.MinLines);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);

        await Assert.That(art).Contains("✔ read (850ms)");
        await Assert.That(art).Contains("l1");
        await Assert.That(art).Contains("…"); // collapsed continuation
        await Assert.That(art).DoesNotContain("l3");
    }

    [Test]
    public async Task ToolCallBlock_Header_FormatsPrimaryPathArg_AndKeepsFullArgsExpanded()
    {
        var block = new ToolCallBlock(new ToolCallInfo(
            "t1",
            "edit",
            "{\"path\":\"src/app.cs\"}",
            ArgsFull: "{\"path\":\"src/app.cs\",\"limit\":200}"));

        var buffer = TestRender.Buffer(48, 2);
        block.Paint(TestRender.Ctx(buffer, 48, 1));
        string header = TestRender.Art(buffer).Split('\n')[0];
        await Assert.That(header).Contains("edit  src/app.cs");
        await Assert.That(header).DoesNotContain("{");

        block.SetExpanded(true);
        buffer = TestRender.Buffer(48, 2);
        block.Paint(TestRender.Ctx(buffer, 48, 2));
        string[] rows = TestRender.Art(buffer).Split('\n');
        await Assert.That(rows[1]).Contains("args:");
        await Assert.That(rows[1]).Contains("\"limit\":200");

        var nonPath = new ToolCallBlock(new ToolCallInfo("t2", "bash", "{\"cmd\":\"make\"}"));
        var plain = TestRender.Buffer(40, 1);
        nonPath.Paint(TestRender.Ctx(plain, 40, 1));
        await Assert.That(TestRender.Art(plain)).Contains("{\"cmd\":\"make\"}");
    }

    [Test]
    public async Task ToolCallBlock_Error_UsesErrorStyleAndFirstResultWins()
    {
        var block = new ToolCallBlock(new ToolCallInfo("t2", "edit", ""));
        block.State.Complete(new ToolResultBody("boom", isError: true, TimeSpan.FromMilliseconds(5)));
        block.State.Complete(new ToolResultBody("second", isError: false, TimeSpan.FromMilliseconds(9)));

        await Assert.That(block.State.Status).IsEqualTo(ToolCallState.Error);
        await Assert.That(block.State.Body.Value.Output).IsEqualTo("boom");

        var buffer = TestRender.Buffer(30, 2);
        block.Paint(TestRender.Ctx(buffer));
        await Assert.That(TestRender.Art(buffer)).Contains("✖ edit (5ms)");
    }

    [Test]
    public async Task ToolCallBlock_DiffBody_ReplacesPlainText()
    {
        var diff = "--- a/f.cs\n+++ b/f.cs\n@@ -1,1 +1,2 @@\n-old\n+new\n ctx";
        var block = new ToolCallBlock(new ToolCallInfo("t3", "patch", "f.cs"));
        block.State.Complete(new ToolResultBody("", isError: false, TimeSpan.Zero, diffText: diff));

        int expected = 1 + 6; // header + 6 diff lines
        await Assert.That(block.Measure(50).MinLines).IsEqualTo(expected);
    }

    [Test]
    public async Task AssistantMarkdownBlock_SkeletonWrapsPlainLines()
    {
        var block = new AssistantMarkdownBlock("# Title\ntext line");
        await Assert.That(block.Kind).IsEqualTo("assistant");
        // v2: dim model header row + trailing gap row around the content.
        await Assert.That(block.Measure(20).MinLines).IsEqualTo(3);
        await Assert.That(block.RawText()).Contains("# Title");
    }

    [Test]
    public async Task FormatDuration_HumanBuckets()
    {
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromMicroseconds(400))).IsEqualTo("<1ms");
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromMilliseconds(250))).IsEqualTo("250ms");
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromSeconds(2.34))).IsEqualTo("2.3s");
    }
}
