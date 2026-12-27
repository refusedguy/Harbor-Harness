using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

// Rendering reads global TerminalColorPalette — serialized vs theme tests.
[NotInParallel("pty")]
public class ToolCallCardStateTests
{
    [Test]
    public async Task State_OwnsLifecycleCacheAndViewModel()
    {
        var state = new ToolCallCardState(new ToolCallInfo(
            "t1",
            "edit",
            "{\"path\":\"src/a.cs\"}",
            ArgsFull: "{\"path\":\"src/a.cs\",\"limit\":200}"));

        await Assert.That(state.Status).IsEqualTo(ToolCallState.Running);
        await Assert.That(state.Body.HasNoValue).IsTrue();
        await Assert.That(state.StatusPill).IsEqualTo("running");
        await Assert.That(state.StatusBrushKey).IsEqualTo("MochaYellow");
        await Assert.That(state.HeaderArgsText).IsEqualTo("src/a.cs");
        await Assert.That(state.ArgsRowText).IsEqualTo("  args: {\"path\":\"src/a.cs\",\"limit\":200}");
        await Assert.That(state.ViewModel.Status).IsEqualTo(ToolCallState.Running);

        state.Complete(new ToolResultBody(
            "ok",
            isError: false,
            TimeSpan.FromMilliseconds(850),
            diffText: "@@ -1,1 +1,1 @@\n-old\n+new\n",
            diffHeader: "Edited src/a.cs\nsecond line\r\nthird"));

        await Assert.That(state.Status).IsEqualTo(ToolCallState.Success);
        await Assert.That(state.StatusPill).IsEqualTo("ok");
        await Assert.That(state.StatusBrushKey).IsEqualTo("MochaGreen");
        await Assert.That(state.Body.Value.Output).IsEqualTo("ok");
        await Assert.That(state.OutcomeText).IsEqualTo("ok 850ms");
        await Assert.That(state.DurationText).IsEqualTo("850ms");
        await Assert.That(state.PillText).IsEqualTo(" [ok]");
        await Assert.That(state.DiffAddText).IsEqualTo("+1");
        await Assert.That(state.DiffDelText).IsEqualTo("-1");
        await Assert.That(state.DiffHeaderLines.Length).IsEqualTo(3);
        await Assert.That(state.DiffHeaderLines[2]).IsEqualTo("third");
        await Assert.That(state.DiffLines.Count).IsGreaterThan(0);
        await Assert.That(state.HasDiffText).IsTrue();
        await Assert.That(state.StatusGlyph).IsEqualTo('✔');
        await Assert.That(state.ViewModel.Status).IsEqualTo(ToolCallState.Success);
        await Assert.That(state.ViewModel.ResultPreview).IsEqualTo("ok");
        await Assert.That(state.ViewModel.Duration).IsEqualTo(TimeSpan.FromMilliseconds(850));

        // First terminal state wins; late transitions are no-ops.
        state.Complete(new ToolResultBody("late", isError: true, TimeSpan.FromSeconds(1)));
        state.Stop(ToolCallState.Cancelled, "late abort");
        await Assert.That(state.Status).IsEqualTo(ToolCallState.Success);
        await Assert.That(state.Body.Value.Output).IsEqualTo("ok");
    }

    [Test]
    public async Task State_Stop_RequiresTerminal_AndIsFirstTerminalWins()
    {
        var state = new ToolCallCardState(new ToolCallInfo("t2", "bash", "ls"));
        await Assert.That(() => state.Stop(ToolCallState.Running))
            .Throws<ArgumentOutOfRangeException>();
        await Assert.That(state.Status).IsEqualTo(ToolCallState.Running);

        state.Stop(ToolCallState.Cancelled, "cancelled by user");
        await Assert.That(state.Status).IsEqualTo(ToolCallState.Cancelled);
        await Assert.That(state.StatusPill).IsEqualTo("cancelled");
        await Assert.That(state.OutcomeText).IsEqualTo("cancelled <1ms");
        await Assert.That(state.Body.Value.Output).IsEqualTo("cancelled by user");
        await Assert.That(state.StatusGlyph).IsEqualTo('⊘');

        state.Stop(ToolCallState.TimedOut);
        state.Complete(new ToolResultBody("late", isError: false, TimeSpan.FromMilliseconds(9)));
        await Assert.That(state.Status).IsEqualTo(ToolCallState.Cancelled);
        await Assert.That(state.Body.Value.Output).IsEqualTo("cancelled by user");
    }

    [Test]
    public async Task State_TranslatesMalformedArgsAndPreservesRawText()
    {
        var malformed = new ToolCallCardState(new ToolCallInfo("t3", "bash", "{not json"));
        await Assert.That(malformed.HeaderArgsText).IsEqualTo("{not json");
        await Assert.That(malformed.ArgsRowText).IsEqualTo("  args: {not json");

        var nonPath = new ToolCallCardState(new ToolCallInfo("t4", "bash", "{\"cmd\":\"make\"}"));
        await Assert.That(nonPath.HeaderArgsText).IsEqualTo("{\"cmd\":\"make\"}");
    }

    [Test]
    public async Task DiffRenderer_CountsAndCapsLines_AndPaintsTruncatedMarker()
    {
        await Assert.That(DiffRenderer.CountLines("a\nb\nc")).IsEqualTo(3);
        await Assert.That(DiffRenderer.CountLines("a\nb\nc", maxLines: 2)).IsEqualTo(3);
        await Assert.That(DiffRenderer.CountLines("a\nb\nc\nd", maxLines: 2)).IsEqualTo(3);
        await Assert.That(DiffRenderer.CountLines(string.Empty)).IsEqualTo(0);

        var buffer = TestRender.Buffer(30, 4);
        DiffRenderer.RenderPlain(
            "@@ -1,2 +1,2 @@\n-old\n+new\n+extra",
            buffer,
            0,
            0,
            4,
            30,
            ChatPalette.Bg,
            maxLines: 2);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("@@ -1,2 +1,2 @@");
        await Assert.That(art).Contains("-old");
        await Assert.That(art).DoesNotContain("+extra");
        await Assert.That(art).Contains(DiffRenderer.TruncatedMarker);
    }

    [Test]
    public async Task ResultBody_NormalizesOutputAndDiffHeader()
    {
        var body = new ToolResultBody(null!, isError: false, TimeSpan.Zero);
        await Assert.That(body.Output).IsEqualTo(string.Empty);
        await Assert.That(body.DiffHeader).IsEqualTo(string.Empty);
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromMicroseconds(400))).IsEqualTo("<1ms");
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromMilliseconds(250))).IsEqualTo("250ms");
    }
}
