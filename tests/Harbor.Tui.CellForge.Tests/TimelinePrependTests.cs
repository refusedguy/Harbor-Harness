using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Scroll-up history paging in the timeline: prepended blocks keep the
///     anchored content at the same viewport row, and reaching the top asks the
///     host for the next older page once.
/// </summary>
public class TimelinePrependTests
{
    [Test]
    public async Task Prepend_KeepsAnchoredBlockAtTheSameViewportRow()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 10; i++)
        {
            tl.Append(new CountingBlock($"old{i}", 2));
        }

        _ = tl.PrepareFrame(width: 40, viewportH: 10);
        tl.ScrollUp(6);
        _ = tl.PrepareFrame(width: 40, viewportH: 10);
        long beforeY = tl.ScrollY;
        int anchorIndexBefore = tl.VisibleRange(10).First;
        string anchorText = tl.BlockAt(anchorIndexBefore).RawText();
        await Assert.That(tl.FollowTail).IsFalse();

        var prepended = Enumerable.Range(0, 5)
            .Select(i => (IChatBlock)new CountingBlock($"new{i}", 2))
            .ToArray();
        tl.Prepend(prepended);

        await Assert.That(tl.Count).IsEqualTo(15);
        await Assert.That(tl.BlockAt(0).RawText()).IsEqualTo("new0");
        await Assert.That(tl.BlockAt(anchorIndexBefore + 5).RawText()).IsEqualTo(anchorText);
        await Assert.That(tl.FollowTail).IsFalse();
        await Assert.That(tl.ScrollY).IsEqualTo(beforeY + 10);

        // The store offset is distance from the tail, so it is unchanged by a
        // prepend and maps back to the same anchored row.
        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with { ViewportLines = 10, ScrollOffset = 6 },
        };
        _ = tl.ApplyStoreState(state, width: 40, viewportH: 10);
        await Assert.That(tl.ScrollY).IsEqualTo(14);
        await Assert.That(tl.FollowTail).IsFalse();
        await Assert.That(tl.BlockAt(tl.VisibleRange(10).First).RawText()).IsEqualTo(anchorText);
    }

    [Test]
    public async Task NearTopReached_RaisesOnceUntilTheViewportMovesAway()
    {
        var tl = new VirtualizedChatTimeline();
        for (int i = 0; i < 20; i++)
        {
            tl.Append(new CountingBlock($"b{i}", 1));
        }

        int hits = 0;
        tl.NearTopReached = () => hits++;
        _ = tl.PrepareFrame(width: 40, viewportH: 5);

        var top = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with { ViewportLines = 5, ScrollOffset = 100 },
        };
        _ = tl.ApplyStoreState(top, width: 40, viewportH: 5);
        await Assert.That(hits).IsEqualTo(1);

        _ = tl.ApplyStoreState(top, width: 40, viewportH: 5);
        await Assert.That(hits).IsEqualTo(1);

        var away = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with { ViewportLines = 5, ScrollOffset = 1 },
        };
        _ = tl.ApplyStoreState(away, width: 40, viewportH: 5);
        _ = tl.ApplyStoreState(top, width: 40, viewportH: 5);
        await Assert.That(hits).IsEqualTo(2);
    }
}
