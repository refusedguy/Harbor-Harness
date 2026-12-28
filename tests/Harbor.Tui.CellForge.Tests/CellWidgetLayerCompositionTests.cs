using System.Text;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.State;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// ADR-088 F6: the Harbor cell widgets moved from generic Rendering into the
/// CellForge primitive/widget layer. These tests exercise the composition
/// contract: widgets receive plain view data and immutable snapshots and paint
/// through the generic Rendering primitives, with no store or IPC dependency.
/// </summary>
[NotInParallel("pty")]
public class CellWidgetLayerCompositionTests
{
    [Test]
    public async Task StatusViewModel_ComposesWithGenericStatusBarLayoutAndScreenBuffer()
    {
        var vm = new StatusViewModel
        {
            Model = "kilocode/hy3",
            Mode = StatusBarMode.Running,
        };
        vm.SetUsage(12_000, 3_400, 0.0125m);
        vm.SetContext(60, 100);

        var built = new StatusSeg[8];
        int count = vm.BuildSegments(built.AsSpan());
        await Assert.That(count).IsGreaterThan(0);

        var fitted = new StatusSeg[8];
        built.AsSpan(0, count).CopyTo(fitted);
        int kept = StatusBarLayout.Fit(fitted.AsSpan(0, count), 80);
        await Assert.That(kept).IsGreaterThan(0);

        var buffer = TestRender.Buffer(80, 1);
        StatusBarWidget.Paint(buffer, new Rect(0, 0, 80, 1), fitted.AsSpan(0, kept));
        string art = ScreenFixtures.Art(buffer);
        await Assert.That(art).Contains("kilocode/hy3")
            .Because("the moved widget paints through the generic StatusBarWidget over the shared ScreenBuffer");
    }

    [Test]
    public async Task ApprovalGateView_ComposesAsGenericChatBlockOverScreenBuffer()
    {
        IChatBlock block = new ApprovalGateView("bash", "rm -rf build/");
        await Assert.That(block.Kind).IsEqualTo("approval");

        int rows = block.Measure(60).BestGuess;
        var buffer = TestRender.Buffer(60, rows);
        block.Paint(TestRender.Ctx(buffer));
        string art = ScreenFixtures.Art(buffer);
        await Assert.That(art).Contains("permission required");
        await Assert.That(art).Contains("bash");
    }

    [Test]
    public async Task QuestionFormView_ConsumesImmutableSnapshotAndPublishesThroughCallbacks()
    {
        var state = QuestionFormState.Create(1);
        var form = new QuestionFormView(
            [new QuestionItem("scope", "What to change?", [new("code"), new("tests")], multiSelect: false)],
            () => state,
            next => state = next);

        var key = KeyEvent.Char(new Rune(' '));
        await Assert.That(form.HandleKey(key)).IsTrue();
        await Assert.That(state.Questions[0].Selected.Length).IsEqualTo(1);

        int rows = form.Measure(60).BestGuess;
        var buffer = TestRender.Buffer(60, rows);
        form.Paint(TestRender.Ctx(buffer));
        string art = ScreenFixtures.Art(buffer);
        await Assert.That(art).Contains("question")
            .Because("the moved question widget paints plain projected data through the generic cell buffer");
    }

    [Test]
    public async Task CompactionPillBlock_ComposesAsGenericChatBlockOverScreenBuffer()
    {
        IChatBlock block = new CompactionPillBlock(12_000, 3_400);
        await Assert.That(block.Kind).IsEqualTo("compaction");
        await Assert.That(block.RawText()).IsEqualTo("⟳ compacted 12000 → 3400 tokens");

        var buffer = TestRender.Buffer(50, 1);
        block.Paint(TestRender.Ctx(buffer));
        await Assert.That(ScreenFixtures.Art(buffer)).Contains("compacted 12000");
    }

    [Test]
    public async Task MascotPhases_ComposeWithStatusViewModelSignals()
    {
        var vm = new StatusViewModel { Mode = StatusBarMode.AwaitingApproval, Phase = AgentPhase.ToolCall };
        vm.SignalMascot(MascotReaction.ApprovalWiggle);

        await Assert.That(vm.ConsumeMascotSignal()).IsEqualTo(MascotReaction.ApprovalWiggle);
        await Assert.That(vm.ConsumeMascotSignal()).IsEqualTo(MascotReaction.None)
            .Because("the phase vocabulary and one-shot signal stay a plain view-model contract");
    }
}
