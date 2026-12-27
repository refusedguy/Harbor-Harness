using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S14: tool-card lifecycle state moved from CellForge to
///     <see cref="Harbor.Ui.App.Streaming" /> — transition cache, expansion,
///     live suffix, stop semantics and view-model projection.
/// </summary>
public sealed class ToolCallCardStateTests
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
        await Assert.That(state.IsExpanded).IsFalse();
        state.ToggleExpanded();
        await Assert.That(state.IsExpanded).IsTrue();
        state.SetExpanded(false);
        await Assert.That(state.IsExpanded).IsFalse();
        state.LiveSuffix = "› read";
        state.LiveSuffixIsError = true;
        await Assert.That(state.LiveSuffix).IsEqualTo("› read");
        await Assert.That(state.LiveSuffixIsError).IsTrue();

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
    public async Task ResultBody_NormalizesOutputAndDiffHeader()
    {
        var body = new ToolResultBody(null!, isError: false, TimeSpan.Zero);
        await Assert.That(body.Output).IsEqualTo(string.Empty);
        await Assert.That(body.DiffHeader).IsEqualTo(string.Empty);
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromMicroseconds(400))).IsEqualTo("<1ms");
        await Assert.That(ToolResultBody.FormatDuration(TimeSpan.FromMilliseconds(250))).IsEqualTo("250ms");
    }
}
