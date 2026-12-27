using System.Globalization;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     #488 drift guard. Two surfaces paint the same session numbers — the
///     <c>UiStatusBarModel</c> projection (Avalonia / Termina / SpectreTui) and
///     this CellForge footer row — and they used to disagree: the footer called
///     the projector, threw two of its cells away, and rebuilt tokens and cost
///     from raw state under a second formatting rule. One renderer could show
///     <c>$0.0000</c> where the other showed nothing (#457 shipped exactly that).
/// </summary>
/// <remarks>
///     <para>
///         Three complementary locks, because each alone is defeatable:
///     </para>
///     <list type="number">
///         <item>behaviour — for a matrix of states, every cell the footer paints is byte-identical to the
///         corresponding projected segment (or, for the optional cells, absent from both);</item>
///         <item>shape, in this file — the layout no longer calls <c>ProjectStatusBar</c> and no longer
///         formats a cost or a token count itself, and the projector reaches for <c>StatusBarFacts</c>
///         rather than <c>ToString</c>.</item>
///         <item>shape, tree-wide — <c>Harbor.Architecture.Tests.MoneyCellSingleHomeRules</c> (#682)
///         grades the whole <c>src/</c> + <c>apps/</c> tree for a money cell written by hand.</item>
///     </list>
///     <para>
///         Together: re-adding a private formatting rule to the layout red-lights
///         this file, and adding one anywhere else in the product red-lights the
///         third.
///     </para>
///     <para>
///         <b>The third lock used to live here too, and its last run is why it
///         moved.</b> This file counted the literal <c>"F4"</c> across a
///         hard-coded four-entry file list. When #682 moved the money cell's shape
///         out of <c>StatusBarText</c> into
///         <c>Harbor.Abstractions.Contracts/Models/UsdCell.cs</c>, that test went
///         red with <c>Expected to be 1, but found 0</c> — not because a second
///         writer appeared, but because the single writer MOVED to a file the list
///         does not contain. It was also blind, the whole time, to
///         <c>TuiViewModels.cs</c> and <c>PanelRows.cs</c>, which really did hold
///         copies of the rule while it passed green. So it graded a file list
///         rather than a tree, and a literal rather than a form — and a guard that
///         cannot tell "a second writer appeared" from "the one writer moved" is
///         measuring the wrong thing. Its successor grades shape, names the two
///         surviving conventions with their reasons, and asserts the shape home
///         still exists and is reachable from both assemblies that are
///         architecturally forbidden from calling <c>StatusBarText</c> — none of
///         which this file could do.
///     </para>
/// </remarks>
public class StatusBarFactsParityTests
{
    /// <summary>Sentinel so a missing cell reads as a value in a failure message.</summary>
    private const string NoCell = "<no cell>";

    private static HarborUiState State(
        string status = "idle",
        string provider = "prov",
        string model = "m",
        string agent = "code",
        long tokensIn = 0,
        long tokensOut = 0,
        decimal costUsd = 0m,
        int scrollOffset = 0,
        int viewportLines = 0,
        int totalLines = 0) => new()
        {
            Ui = FrameworkUiState.Empty with
            {
                ScrollOffset = scrollOffset,
                ViewportLines = viewportLines,
                TotalLines = totalLines
            },
            Chat = ChatDomainState.Empty with
            {
                Status = status,
                Provider = provider,
                Model = model,
                AgentName = agent,
                Cost = new CostSnapshot(tokensIn, tokensOut, costUsd)
            }
        };

    /// <summary>The footer row, as one string per cell.</summary>
    private static string[] Footer(HarborUiState state)
    {
        var ws = new StatusSeg[StatusProjectorPanel.MaxSegments];
        int n = StatusProjectorPanel.BuildSegments(state, ws);
        var cells = new string[n];
        for (int i = 0; i < n; i++)
        {
            cells[i] = ws[i].Text;
        }

        return cells;
    }

    /// <summary>The projected status bar, as one string per segment.</summary>
    private static string[] Projected(HarborUiState state)
    {
        var segments = StatusProjector.ProjectStatusBar(state).Segments;
        var cells = new string[segments.Count];
        for (int i = 0; i < segments.Count; i++)
        {
            cells[i] = segments[i].Text;
        }

        return cells;
    }

    /// <summary>The cell carrying a "$" — the cost — or null when neither surface emits one.</summary>
    private static string? CostCellOf(IEnumerable<string> cells) =>
        cells.FirstOrDefault(c => c.Contains('$', StringComparison.Ordinal));

    /// <summary>The cell carrying a token arrow — the token count — or null when neither surface emits one.</summary>
    private static string? TokenCellOf(IEnumerable<string> cells) =>
        cells.FirstOrDefault(c => c.Contains('↑', StringComparison.Ordinal));

    [Test]
    [Arguments("0")]
    [Arguments("0.00004")]
    [Arguments("0.0123")]
    [Arguments("12.5")]
    [Arguments("-1")]
    public async Task Cost_IsTheSameCellOnBothSurfaces(string costText)
    {
        // Costs travel as text: `decimal` is not a legal attribute-argument type
        // (CS0182), and parsing keeps the values exact rather than round-tripping
        // them through a double.
        var state = State("running", tokensIn: 1500, tokensOut: 300, costUsd: decimal.Parse(costText, CultureInfo.InvariantCulture));

        await Assert.That(CostCellOf(Footer(state)) ?? NoCell)
            .IsEqualTo(CostCellOf(Projected(state)) ?? NoCell);
    }

    [Test]
    [Arguments(0L, 0L)]
    [Arguments(123L, 456L)]
    [Arguments(1500L, 300L)]
    [Arguments(1_400_000L, 2L)]
    [Arguments(-5L, 0L)]
    public async Task Tokens_AreTheSameCellOnBothSurfaces(long tokensIn, long tokensOut)
    {
        var state = State("running", tokensIn: tokensIn, tokensOut: tokensOut, costUsd: 0.0042m);

        await Assert.That(TokenCellOf(Footer(state)) ?? NoCell)
            .IsEqualTo(TokenCellOf(Projected(state)) ?? NoCell);
    }

    [Test]
    public async Task ZeroCost_HidesTheCellOnBothSurfaces()
    {
        var state = State("running", tokensIn: 2000, tokensOut: 1000, costUsd: 0m);

        // The #457 contract, now shared: a session that has spent nothing paints
        // no money cell at all — not "$0.0000" on one host and nothing on the other.
        await Assert.That(CostCellOf(Footer(state))).IsNull();
        await Assert.That(CostCellOf(Projected(state))).IsNull();
    }

    [Test]
    public async Task SpentCost_ShowsTheSameDollarCellOnBothSurfaces()
    {
        var state = State("running", tokensIn: 1500, tokensOut: 300, costUsd: 0.0042m);

        await Assert.That(CostCellOf(Footer(state))).IsEqualTo("$0.0042");
        await Assert.That(CostCellOf(Projected(state))).IsEqualTo("$0.0042");
    }

    [Test]
    public async Task CacheHitRate_IsTheSameCellOnBothSurfaces()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Status = "running",
                Provider = "prov",
                Model = "m",
                Cost = new CostSnapshot(500, 100, 0.0042m, false, 0, 500, 0),
            },
        };

        await Assert.That(string.Join(" | ", Footer(state))).Contains("cache 50%");
        await Assert.That(string.Join(" | ", Projected(state))).Contains("cache 50%");
        await Assert.That(StatusBarText.CacheCell(state.Chat.Cost)).IsEqualTo("cache 50%");
        await Assert.That(StatusBarText.CacheCell(new CostSnapshot(500, 100, 0.0042m))).IsNull();
    }

    [Test]
    public async Task SpentTokens_ShowTheSameCompactCellOnBothSurfaces()
    {
        var state = State("running", tokensIn: 1234, tokensOut: 5678, costUsd: 0m);

        await Assert.That(TokenCellOf(Footer(state))).IsEqualTo("1.2K↑ 5.7K↓");
        await Assert.That(TokenCellOf(Projected(state))).IsEqualTo("1.2K↑ 5.7K↓");
    }

    [Test]
    public async Task FullRow_PaintsEveryProjectedCellVerbatim()
    {
        var state = State("running", tokensIn: 1500, tokensOut: 300, costUsd: 0.0042m, scrollOffset: 60, viewportLines: 20, totalLines: 100);

        string[] footer = Footer(state);
        string row = string.Join(" | ", footer);
        foreach (string projected in Projected(state))
        {
            await Assert.That(row).Contains(projected);
        }

        // The footer adds host-driven slots the projection knows nothing about
        // (spinner, retry, freshness pill, run duration) — never a re-worded
        // copy of a projected cell, and always in the documented order.
        await Assert.That(row)
            .IsEqualTo("prov/m | ▌ running | agent code | scroll 75% | 1.5K↑ 300↓ | $0.0042");
    }

    [Test]
    public async Task StatusAccent_IsMappedFromTheSameProjectedStyle()
    {
        var state = State("error", costUsd: 0.0042m);
        var ws = new StatusSeg[StatusProjectorPanel.MaxSegments];
        int n = StatusProjectorPanel.BuildSegments(state, ws);

        int idx = Array.FindIndex(ws, 0, n, seg => seg.Text == "✗ error");
        await Assert.That(idx).IsGreaterThanOrEqualTo(0);
        await Assert.That(ws[idx].Accent).IsEqualTo(StatusProjectorPanel.MapAccent(UiSpanStyle.Danger));
        await Assert.That(ws[idx].Accent).IsEqualTo(StatusAccent.Error);
    }

    [Test]
    public async Task Layout_DoesNotRebuildTheCellsItWasGiven()
    {
        // #95: the StatusProjectorPanel projector seam (segment mapping +
        // BuildSegments + SortRow/Compare + Cell) moved to its own file, same
        // namespace — the footer still reads the projected bar, from there.
        string layout = ReadRepoFile("src", "Harbor.Tui.CellForge", "Chat", "Widgets", "StatusPanel.cs")
            + ReadRepoFile("src", "Harbor.Tui.CellForge", "Chat", "Widgets", "StatusProjectorPanel.cs");
        string projector = ReadRepoFile("src", "Harbor.Ui.App", "Projection", "StatusProjector.cs");

        // #488 was about a projection that was computed and thrown away: the
        // footer called ProjectStatusBar, read four of six cells back out, and
        // rebuilt tokens and cost from raw state under a second formatting
        // rule. The ban below is the one that mattered — no number of its own —
        // and it is unchanged.
        //
        // #568 removes the rest. The footer now READS the projected bar, so the
        // "ProjectStatusBar(" ban is inverted into its opposite: the call is
        // required, because a footer that derives its own row is the fan-out
        // the issue is about. Asserting its absence would have protected the
        // duplication.
        await Assert.That(layout).Contains("StatusProjector.ProjectStatusBar(state)");
        await Assert.That(layout).DoesNotContain("CostUsd");
        await Assert.That(layout).DoesNotContain("TokensIn");
        await Assert.That(layout).DoesNotContain("TokensOut");

        // …and neither does the projector: both read StatusBarFacts.
        await Assert.That(projector).DoesNotContain("ToString(");
        await Assert.That(projector).Contains("StatusBarFacts.Of(state)");
    }

    private static string ReadRepoFile(params string[] segments) =>
        File.ReadAllText(Path.Combine(new[] { RepoPaths.Root }.Concat(segments).ToArray()));
}
