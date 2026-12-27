using Harbor.Ui.App.State;
using System.Text;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

// #58: serialized vs theme tests — rendering reads global TerminalColorPalette.
[NotInParallel("pty")]
public class ApprovalGateViewTests
{
    private static readonly KeyEvent Y = KeyEvent.Char(new Rune('y'));
    private static readonly KeyEvent N = KeyEvent.Char(new Rune('n'));
    private static readonly KeyEvent A = KeyEvent.Char(new Rune('a'));

    [Test]
    public async Task Measure_FixedHeight_ThreePlusDetailRows()
    {
        var block = new ApprovalGateView("bash", "rm -rf ./build");

        // header + one detail row + hint row
        await Assert.That(block.Measure(60).MinLines).IsEqualTo(3);
        await Assert.That(block.Measure(60).IsExact).IsTrue();

        var wrapped = new ApprovalGateView("bash", "arg one arg two");
        int rows = 2 + new ApprovalGateView("bash", "x").WrappedDetail(20).Count; // sanity reference
        _ = rows;
        await Assert.That(wrapped.WrappedDetail(8).Count).IsGreaterThan(1);
        await Assert.That(wrapped.Measure(8).MinLines).IsEqualTo(wrapped.WrappedDetail(8).Count + 2);
    }

    [Test]
    public async Task Measure_HeightIdentical_AfterDecision()
    {
        var block = new ApprovalGateView("edit", "src/app.cs");
        int before = block.Measure(40).BestGuess;

        _ = block.HandleKey(Y);
        await Assert.That(block.IsPending).IsFalse();
        await Assert.That(block.Measure(40).BestGuess).IsEqualTo(before);
    }

    [Test]
    public async Task HandleKey_Maps_YesNoAlways()
    {
        var approve = new ApprovalGateView("bash", "ls -la");
        await Assert.That(approve.HandleKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
        await Assert.That(approve.Decision).IsEqualTo(ApprovalChoice.Approve);

        var deny = new ApprovalGateView("bash", "ls -la");
        await Assert.That(deny.HandleKey(KeyEvent.Simple(KeyCode.Escape))).IsTrue();
        await Assert.That(deny.Decision).IsEqualTo(ApprovalChoice.Deny);

        var always = new ApprovalGateView("bash", "ls -la");
        await Assert.That(always.HandleKey(A)).IsTrue();
        await Assert.That(always.Decision).IsEqualTo(ApprovalChoice.AlwaysAllow);
    }

    [Test]
    public async Task HandleKey_CaseInsensitive_AndIgnoresAfterDecision()
    {
        var block = new ApprovalGateView("read", "a.txt");
        await Assert.That(block.HandleKey(KeyEvent.Char(new Rune('N')))).IsTrue();
        await Assert.That(block.Decision).IsEqualTo(ApprovalChoice.Deny);

        // Resolved gate stops consuming keys.
        await Assert.That(block.HandleKey(Y)).IsFalse();

        var pending = new ApprovalGateView("read", "a.txt");
        await Assert.That(pending.HandleKey(KeyEvent.Char(new Rune('z')))).IsFalse();
        await Assert.That(pending.HandleKey(KeyEvent.Char(new Rune('c'), KeyModifiers.Ctrl))).IsFalse();
        await Assert.That(pending.IsPending).IsTrue();
    }

    // #3432: the five keys now come from the gate's "approval" KeyContext, but
    // the observable contract is unchanged. Pin every binding, the no-modifier
    // gate, the one-shot decision and the audit stamp painted afterwards.
    [Test]
    public async Task HandleKey_ApprovalContext_BindingsGuardAndStamp()
    {
        (KeyEvent Key, ApprovalChoice Choice)[] votes =
        [
            (KeyEvent.Char(new Rune('y')), ApprovalChoice.Approve),
            (KeyEvent.Simple(KeyCode.Enter), ApprovalChoice.Approve),
            (KeyEvent.Char(new Rune('n')), ApprovalChoice.Deny),
            (KeyEvent.Simple(KeyCode.Escape), ApprovalChoice.Deny),
            (KeyEvent.Char(new Rune('a')), ApprovalChoice.AlwaysAllow),
        ];

        foreach ((KeyEvent key, ApprovalChoice expected) in votes)
        {
            var gate = new ApprovalGateView("bash", "ls -la");
            await Assert.That(gate.HandleKey(key)).IsTrue();
            await Assert.That(gate.Decision).IsEqualTo(expected);

            // The same gesture with a modifier is not consumed and leaves the gate pending.
            var modified = new ApprovalGateView("bash", "ls -la");
            KeyEvent modifiedKey = key.Key == KeyCode.Char
                ? KeyEvent.Char(key.Character, KeyModifiers.Ctrl)
                : KeyEvent.Simple(key.Key, KeyModifiers.Ctrl);
            await Assert.That(modified.HandleKey(modifiedKey)).IsFalse();
            await Assert.That(modified.IsPending).IsTrue();

            // A late decision cannot rewrite an already resolved gate.
            await Assert.That(gate.HandleKey(KeyEvent.Simple(KeyCode.Escape))).IsFalse();
            await Assert.That(gate.Decision).IsEqualTo(expected);

            var buffer = TestRender.Buffer(40, 3);
            gate.Paint(TestRender.Ctx(buffer));
            string stamp = expected switch
            {
                ApprovalChoice.Approve => "approved",
                ApprovalChoice.Deny => "denied",
                _ => "approved (always)",
            };
            await Assert.That(TestRender.Art(buffer)).Contains(stamp);
        }
    }

    [Test]
    public async Task CheapEstimate_MatchesMeasure_ForColdBlock()
    {
        var block = new ApprovalGateView("bash", "cargo build --release --configuration Release");

        // Never measured/painted: the estimate must already be the real height,
        // the layout cache never has to re-patch the slot after settling.
        for (int w = 8; w <= 80; w += 8)
        {
            await Assert.That(block.CheapEstimate(w)).IsEqualTo(block.Measure(w).MinLines);
        }
    }

    [Test]
    public async Task CheapEstimate_AfterResize_DoesNotReuseStaleWrapWidth()
    {
        // #481: Paint at the wide layout, then estimate/measure at the narrow one.
        // CheapEstimate used to read the cached _wrapped list bare, so it
        // reported the WIDE width's line count and the cached slot height
        // disagreed with the painted body (overlapping rows).
        var block = new ApprovalGateView("bash", "cargo build --release");
        var wide = TestRender.Buffer(60, 4);
        block.Paint(TestRender.Ctx(wide));

        int wideRows = block.WrappedDetail(60).Count;
        await Assert.That(wideRows).IsEqualTo(1);

        int narrowEstimate = block.CheapEstimate(20);
        await Assert.That(block.Measure(20).MinLines).IsGreaterThan(3);
        await Assert.That(narrowEstimate).IsEqualTo(block.Measure(20).MinLines);
        await Assert.That(narrowEstimate).IsGreaterThan(block.CheapEstimate(60));
    }

    [Test]
    public async Task CheapEstimate_AfterNarrowPaint_DoesNotReuseStaleWrapWidth()
    {
        // Same invariant in the widening direction: an estimate issued after a
        // narrow paint must not keep the narrow (taller) line count.
        var block = new ApprovalGateView("bash", "cargo build --release");
        var narrow = TestRender.Buffer(20, 6);
        block.Paint(TestRender.Ctx(narrow));

        int wideEstimate = block.CheapEstimate(60);
        await Assert.That(wideEstimate).IsEqualTo(block.Measure(60).MinLines);
        await Assert.That(wideEstimate).IsLessThan(block.CheapEstimate(20));
    }

    [Test]
    public async Task CheapEstimate_ClampsSubMinimalWidth_ToMeasure()
    {
        var block = new ApprovalGateView("bash", "cargo build --release");

        // Both paths floor the width at 8, so widths below that agree too.
        for (int w = 0; w < 8; w++)
        {
            await Assert.That(block.CheapEstimate(w)).IsEqualTo(block.Measure(w).MinLines);
        }
    }

    [Test]
    public async Task Paint_ShowsHeader_Detail_AndHint()
    {
        var buffer = TestRender.Buffer(50, 3);
        var block = new ApprovalGateView("bash", "cargo build --release");
        block.Paint(TestRender.Ctx(buffer));

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("permission required · bash");
        await Assert.That(art).Contains("cargo build --release");
        await Assert.That(art).Contains("[y] approve   [n] deny   [a] always allow");
    }

    [Test]
    public async Task Paint_Decided_Gate_StampsOutcome()
    {
        var ok = new ApprovalGateView("edit", "f.cs");
        _ = ok.HandleKey(A);
        var bufOk = TestRender.Buffer(30, 3);
        ok.Paint(TestRender.Ctx(bufOk));
        await Assert.That(TestRender.Art(bufOk)).Contains("approved (always)");

        var denied = new ApprovalGateView("edit", "f.cs");
        _ = denied.HandleKey(N);
        var bufNo = TestRender.Buffer(30, 3);
        denied.Paint(TestRender.Ctx(bufNo));
        await Assert.That(TestRender.Art(bufNo)).Contains("denied");
    }

    [Test]
    public async Task DecisionRecorded_Fires_Once_PerGate()
    {
        var gate = new ApprovalGateView("bash", "ls");
        int fired = 0;
        gate.DecisionRecorded += (_, _) => fired++;

        await Assert.That(gate.HandleKey(Y)).IsTrue();
        await Assert.That(fired).IsEqualTo(1);

        // Decided gates swallow keys — no second signal, no stamp rewrite.
        await Assert.That(gate.HandleKey(N)).IsFalse();
        await Assert.That(fired).IsEqualTo(1);
        await Assert.That(gate.Decision).IsEqualTo(ApprovalChoice.Approve);
    }

    private static (ApprovalGateView Gate, int HintRow) PaintedGate(int width)
    {
        var gate = new ApprovalGateView("bash", "cargo build --release");
        var buf = TestRender.Buffer(width, 8);
        gate.Paint(TestRender.Ctx(buf, width, 3));
        // header row 0 + one detail row 1 + hint/stamp row 2
        return (gate, 2);
    }

    [Test]
    public async Task TryHitDecision_Maps_ButtonZones()
    {
        var (gate, hintRow) = PaintedGate(60);

        await Assert.That(gate.TryHitDecision(0, hintRow)).IsEqualTo(ApprovalChoice.Approve);      // "[y]"
        await Assert.That(gate.TryHitDecision(5, hintRow)).IsEqualTo(ApprovalChoice.Approve);      // inside "approve"
        await Assert.That(gate.TryHitDecision(14, hintRow)).IsEqualTo(ApprovalChoice.Deny);        // "[n]"
        await Assert.That(gate.TryHitDecision(19, hintRow)).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(gate.TryHitDecision(27, hintRow)).IsEqualTo(ApprovalChoice.AlwaysAllow); // "[a] …"
        await Assert.That(gate.TryHitDecision(45, hintRow)).IsNull();                              // past label tail
    }

    [Test]
    public async Task TryHitDecision_Ignores_OtherRows_AndResolvedGates()
    {
        var (gate, hintRow) = PaintedGate(50);
        await Assert.That(gate.TryHitDecision(0, 0)).IsNull();              // header
        await Assert.That(gate.TryHitDecision(0, 1)).IsNull();              // detail
        await Assert.That(gate.TryHitDecision(0, hintRow + 1)).IsNull();    // below card

        _ = gate.HandleKey(Y);
        await Assert.That(gate.IsPending).IsFalse();
        await Assert.That(gate.TryHitDecision(1, hintRow)).IsNull();
    }

    [Test]
    public async Task TryHitDecision_BeforeFirstPaint_ReturnsNull()
    {
        var fresh = new ApprovalGateView("bash", "ls");
        await Assert.That(fresh.TryHitDecision(1, 2)).IsNull();
    }

    [Test]
    public async Task DenyWithReason_KeyEntry_BackspaceAndEnter_DeniesWithReason()
    {
        var gate = new ApprovalGateView("bash", "rm -rf ./build");
        await Assert.That(gate.HandleKey(KeyEvent.Char(new Rune('e')))).IsTrue();
        await Assert.That(gate.IsEditingReason).IsTrue();
        await Assert.That(gate.IsPending).IsTrue();

        foreach (char c in "no!")
        {
            _ = gate.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        _ = gate.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = gate.HandleKey(KeyEvent.Char(new Rune('t')));
        await Assert.That(gate.HandleKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
        await Assert.That(gate.Decision).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(gate.RejectReason).IsEqualTo("not");
        await Assert.That(gate.IsEditingReason).IsFalse();

        var buffer = TestRender.Buffer(60, 3);
        gate.Paint(TestRender.Ctx(buffer));
        await Assert.That(TestRender.Art(buffer)).Contains("denied · not");
    }

    [Test]
    public async Task DenyWithReason_EscapeCancelsEntry_AndClickTargetsFourthZone()
    {
        var gate = new ApprovalGateView("bash", "ls -la");
        _ = gate.HandleKey(KeyEvent.Char(new Rune('e')));
        await Assert.That(gate.IsEditingReason).IsTrue();
        _ = gate.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(gate.IsEditingReason).IsFalse();
        await Assert.That(gate.IsPending).IsTrue();

        var buffer = TestRender.Buffer(80, 8);
        gate.Paint(TestRender.Ctx(buffer, 80, 3));
        await Assert.That(gate.TryHitDecision(45, 2)).IsNull();
        await Assert.That(gate.TryHitDenyReason(45, 2)).IsTrue();
        await Assert.That(gate.TryHitDenyReason(64, 2)).IsFalse();
    }

    [Test]
    public async Task Id_IsUniquePerInstance_ForSameToolGates()
    {
        var a = new ApprovalGateView("bash", "one");
        var b = new ApprovalGateView("bash", "two");

        await Assert.That(a.Id).IsNotEqualTo(b.Id);
        await Assert.That(a.Id).Contains("bash");
        await Assert.That(b.Id).Contains("bash");
        await Assert.That(a.Id).IsEqualTo(a.Id);
    }

    [Test]
    public async Task TryDecide_ClickPath_OneShot_AndRejectsNone()
    {
        var (gate, hintRow) = PaintedGate(60);
        var choice = gate.TryHitDecision(1, hintRow);
        await Assert.That(choice).IsEqualTo(ApprovalChoice.Approve);

        int fired = 0;
        gate.DecisionRecorded += (_, _) => fired++;
        await Assert.That(gate.TryDecide(choice!.Value)).IsTrue();
        await Assert.That(fired).IsEqualTo(1);

        // Second click / second TryDecide cannot rewrite the audit stamp.
        await Assert.That(gate.TryDecide(ApprovalChoice.Deny)).IsFalse();
        await Assert.That(fired).IsEqualTo(1);
        await Assert.That(gate.Decision).IsEqualTo(ApprovalChoice.Approve);
        await Assert.That(gate.TryDecide(ApprovalChoice.None)).IsFalse();
    }
}
