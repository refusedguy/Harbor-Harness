// CostUnpricedCellTests.cs — #942: the core's "I could not price this session"
// bit must reach every surface that paints the money cell.
//
// THE DEFECT
// ----------
// `Pricing.IsUnknown` (`src/Harbor.Abstractions.Contracts/Models/Session.cs`) is
// true when a model publishes no rate table, and `SessionMetadata.AddUsage`
// turns that into `IsCostKnown = false`, which the UI state carries as
// `CostSnapshot.IsCostUnpriced`. The token-breakdown panel and the status bar
// are two views of ONE session's money, so on an unpriced model both must print
// `UsdCell.Unpriced` ("—") instead of a fabricated "$0.0000".
//
// The legacy `PanelRows.TokenRows` string helper was removed with the
// renderer-neutral token-breakdown panel; these tests pin the live
// `HarborTokenBreakdownPanel` output against the same polarity rules.

using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     Issue #942: the token-breakdown panel and the status bar must print the
///     core's "price unknown" answer instead of a fabricated zero.
/// </summary>
public class CostUnpricedCellTests
{
    private static List<string> TokenPanel(
        long input,
        long output,
        decimal cost,
        int width,
        bool isCostUnpriced)
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Cost = new CostSnapshot(input, output, cost, IsCostUnpriced: isCostUnpriced),
            },
        };

        return new HarborTokenBreakdownPanel()
            .BuildRows(new PanelContext(state, width, 24))
            .Select(row => row.Text)
            .ToList();
    }

    /// <summary>The money cell is the row carrying the total tokens and cost.</summary>
    private static string TotalRow(IReadOnlyList<string> rows) =>
        rows.First(r => r.StartsWith("total ", StringComparison.Ordinal));

    [Test]
    public async Task TokenPanel_WhenUnpriced_PrintsTheEmDashNotAZero()
    {
        List<string> rows = TokenPanel(
            input: 1500,
            output: 300,
            cost: 0m,
            width: 60,
            isCostUnpriced: true);

        string total = TotalRow(rows);
        await Assert.That(total).Contains(StatusBarText.UnknownCostCell)
            .Because("the core said it could not price this session, so the panel must not print an amount");
        await Assert.That(total).DoesNotContain("0.0000")
            .Because("a bare \"$0.0000\" is the false claim this issue is about");
    }

    [Test]
    public async Task TokenPanel_WhenUnpriced_PrintsTheSameGlyphAsTheStatusBar()
    {
        List<string> rows = TokenPanel(1500, 300, 0m, 60, isCostUnpriced: true);

        // The whole point of the fix: the panel and the status bar are two views
        // of ONE session's money, so they must not answer differently.
        string? statusBarCell = StatusBarText.CostCell(costUsd: 0m, isCostUnpriced: true);
        await Assert.That(statusBarCell).IsNotNull()
            .Because("CostCell returns a CELL for the unpriced case — that is the rule the panel "
                     + "mirrors; a null here would mean the two surfaces disagree about placement");
        await Assert.That(TotalRow(rows)).Contains(statusBarCell!)
            .Because("StatusBarText.CostCell is what the projected status bar paints for this "
                     + "exact state; a panel that says something else is the #457/#682 class of bug");
    }

    [Test]
    public async Task TokenPanel_WhenPriced_StillPrintsTheAmount()
    {
        List<string> rows = TokenPanel(1500, 300, 0.0042m, 60, isCostUnpriced: false);

        await Assert.That(TotalRow(rows)).Contains("$0.0042")
            .Because("a priced session must keep printing its bill — the fix must not blank every cost");
    }

    [Test]
    public async Task TokenPanel_WhenPricedAndZero_PrintsZero()
    {
        // A genuinely free model reports IsCostUnpriced = true, so this branch is
        // reachable only for a session that HAS a rate table and has genuinely
        // spent nothing. "$0.0000" is the correct claim there, and the guard
        // must not turn it into a dash.
        List<string> rows = TokenPanel(1500, 300, 0m, 60, isCostUnpriced: false);

        await Assert.That(TotalRow(rows)).Contains("$0.0000")
            .Because("priced-and-zero is a real measurement; only an UNPRICED zero is a lie");
    }

    [Test]
    public async Task TokenPanel_WithPricedZero_DoesNotClaimUnpriced()
    {
        List<string> priced = TokenPanel(1500, 300, 0m, 60, isCostUnpriced: false);
        List<string> unpriced = TokenPanel(1500, 300, 0m, 60, isCostUnpriced: true);

        await Assert.That(TotalRow(priced)).DoesNotContain("unpriced")
            .Because("a priced zero is a measurement, not an unknown");
        await Assert.That(TotalRow(unpriced)).Contains("unpriced")
            .Because("an unpriced zero is a floor, and the panel says so");
    }

    [Test]
    public async Task TokenPanel_WhenUnpriced_StillDrawsTheTokenBars()
    {
        // The fix must touch the MONEY cell only. The in/out bars are measured
        // token counts — the core always knows those, unpriced or not — so a
        // dash must not bleed into them.
        List<string> rows = TokenPanel(1500, 300, 0m, 60, isCostUnpriced: true);

        await Assert.That(rows.Any(r => r.Contains('█'))).IsTrue()
            .Because("tokens are measured regardless of whether the price is published");
    }

    [Test]
    public async Task UnpricedFlag_IsNotInvertedByAZeroCost()
    {
        // Pins the polarity the fix depends on. If a future change made
        // IsCostUnpriced derive from `CostUsd == 0`, this test fails — because
        // "cost is zero" and "cost is unknown" are different claims, and only the
        // second one may print a dash.
        var unpriced = new CostSnapshot(1500, 300, 0m, IsCostUnpriced: true);
        var freeButPriced = new CostSnapshot(1500, 300, 0m, IsCostUnpriced: false);

        await Assert.That(unpriced.IsCostUnpriced).IsTrue();
        await Assert.That(freeButPriced.IsCostUnpriced).IsFalse();
        await Assert.That(unpriced.CostUsd).IsEqualTo(freeButPriced.CostUsd)
            .Because("both carry a zero cost; only the bit separates them — which is why a renderer "
                     + "that reads the number instead of the bit gets this wrong");
    }
}
