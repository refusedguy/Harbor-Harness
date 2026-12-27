using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;
using Harbor.TestKit;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Unified usage footer: the <c>↑</c> cell is the session-cumulative input
///     total, matching the sidebar 1:1. Occupancy is shown only by the
///     <c>ctx N%</c> segment.
/// </summary>
public class TokenCounterSplitTests
{
    /// <summary>Turns in the reported session.</summary>
    private const int Turns = 6;

    /// <summary>One request's prompt tokens.</summary>
    private const int RequestInput = 10_270;

    /// <summary>One request's generated tokens.</summary>
    private const int RequestOutput = 33;

    /// <summary>Window large enough that one request is 8% and the sum is 48%.</summary>
    private const int Window = 128_000;

    /// <summary>$3/M in, $15/M out.</summary>
    private static readonly Pricing Rates = new(3m, 15m);

    private static readonly Usage PerRequest = new(RequestInput, RequestOutput);

    [Test]
    public async Task SixTurns_FooterAndSidebar_ShareTheCumulativeInputTotal()
    {
        var store = ChatAppReducer.CreateStore();
        for (int turn = 1; turn <= Turns; turn++)
        {
            RequestAccepted(store, turn);
            TotalsPublished(store, CoreTotalsAfter(turn));
        }

        string footer = Footer(store.State);
        SideBarState sidebar = SideBarProjection.ProjectFromStore(store.State);

        await Assert.That(footer).Contains("61.6K↑ 198↓");
        await Assert.That(sidebar.TokensIn).IsEqualTo(61_620);
        await Assert.That(StatusBarText.TokensCell(sidebar.TokensIn, sidebar.TokensOut))
            .IsEqualTo("61.6K↑ 198↓");
    }

    [Test]
    public async Task CurrentContext_StaysOnlyInTheCtxSegment()
    {
        var store = ChatAppReducer.CreateStore();
        for (int turn = 1; turn <= Turns; turn++)
        {
            RequestAccepted(store, turn);
            TotalsPublished(store, CoreTotalsAfter(turn));
        }

        var workspace = new StatusSeg[StatusProjectorPanel.MaxSegments];
        int count = StatusProjectorPanel.BuildSegments(
            store.State,
            workspace,
            contextUsed: (int)store.State.Chat.Cost.ContextTokens,
            contextWindow: Window);

        var row = new System.Text.StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                row.Append(" | ");
            }

            row.Append(workspace[i].Text);
        }

        await Assert.That(store.State.Chat.Cost.ContextTokens).IsEqualTo(RequestInput);
        await Assert.That(row.ToString()).Contains("61.6K↑ 198↓");
        await Assert.That(row.ToString()).Contains("ctx 8%");
    }

    [Test]
    public async Task TheSumSurvives_TheBillIsStillPricedFromIt()
    {
        var store = ChatAppReducer.CreateStore();
        for (int turn = 1; turn <= Turns; turn++)
        {
            RequestAccepted(store, turn);
            TotalsPublished(store, CoreTotalsAfter(turn));
        }

        await Assert.That(store.State.Chat.Cost.TokensIn).IsEqualTo(61_620);
        await Assert.That(Footer(store.State)).Contains("$0.1878");
    }

    [Test]
    public async Task TotalsWithNoRequestSeen_StillReportWhatTheSessionKnows()
    {
        var store = ChatAppReducer.CreateStore();
        TotalsPublished(store, CoreTotalsAfter(Turns));

        await Assert.That(Footer(store.State)).Contains("61.6K↑ 198↓");
    }

    /// <summary>
    ///     The totals the core publishes after <paramref name="turns" /> turns —
    ///     folded by the core's own <see cref="SessionMetadata.AddUsage" />, so
    ///     the fixture cannot drift from what a real run publishes.
    /// </summary>
    private static SessionMetadata CoreTotalsAfter(int turns)
    {
        var stats = SessionMetadata.Empty;
        for (int i = 0; i < turns; i++)
        {
            stats = stats.AddUsage(PerRequest, Rates);
        }

        return stats;
    }

    /// <summary>The provider accepted a request: one step finished, with its usage.</summary>
    private static void RequestAccepted(UiStore<UiState, AppMsg, TuiEffect> store, int index) =>
        _ = store.Dispatch(new ChatAppMsg.Agent(TestEvents.StepFinishUpdate(index, usage: PerRequest)));

    /// <summary>What the core published once the turn's tokens were folded in.</summary>
    private static void TotalsPublished(UiStore<UiState, AppMsg, TuiEffect> store, SessionMetadata stats) =>
        _ = store.Dispatch(new ChatAppMsg.Agent(TestEvents.SessionStats(metadata: stats)));

    /// <summary>The status line, as a person reads it.</summary>
    private static string Footer(UiState state) => StatusProjector.ProjectFooter(state);
}
