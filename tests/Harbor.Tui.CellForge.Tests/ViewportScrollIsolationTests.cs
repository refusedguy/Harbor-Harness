using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     #2357: "one handle = one logical viewport". The scroll triple (offset,
///     visible rows, total rows) is owned by one named entry in
///     <see cref="FrameworkUiState.Viewports"/>. Two virtualized regions
///     address their own entry, so neither shares an offset nor overwrites the
///     other's scrollbar thumb window (its hit range).
/// </summary>
public class ViewportScrollIsolationTests
{
    private const string Files = "files";

    private static HarborUiState Seeded()
    {
        var state = new HarborUiState();
        return state with
        {
            Ui = state.Ui
                .SetViewportLines(FrameworkUiState.DefaultViewport, 10)
                .SetTotalLines(FrameworkUiState.DefaultViewport, 100)
                .SetScroll(FrameworkUiState.DefaultViewport, 60)
                .SetViewportLines(Files, 5)
                .SetTotalLines(Files, 20)
                .SetScroll(Files, 12)
        };
    }

    private static (int Start, int Length, int End) HitRange((int Offset, int Viewport, int Total) s, int track = 10)
        => Scrollbar.ThumbGeometry(s.Total, s.Offset, s.Viewport, track);

    [Test]
    public async Task GeometryMessages_AddressTheirOwnViewport()
    {
        var state = Seeded();
        var chatBefore = state.Ui.ScrollOf(FrameworkUiState.DefaultViewport);

        state = HarborAppReducer.Update(state, new HarborAppMsg.Viewport(8, Files)).State;
        state = HarborAppReducer.Update(state, new HarborAppMsg.HistoryMeasured(40, Files)).State;
        state = HarborAppReducer.Update(state, new HarborAppMsg.ScrollClamp(7, Files)).State;

        // Files moved on its own handle: 12 -> 7, viewport 5 -> 8, total 20 -> 40.
        var files = state.Ui.ScrollOf(Files);
        await Assert.That(files.Offset).IsEqualTo(7);
        await Assert.That(files.Viewport).IsEqualTo(8);
        await Assert.That(files.Total).IsEqualTo(40);

        // Chat owns a different handle and is unchanged by every files message.
        await Assert.That(state.Ui.ScrollOf(FrameworkUiState.DefaultViewport)).IsEqualTo(chatBefore);
        await Assert.That(state.Ui.ScrollOffset).IsEqualTo(60);
        await Assert.That(state.Ui.ViewportLines).IsEqualTo(10);
        await Assert.That(state.Ui.TotalLines).IsEqualTo(100);
    }

    [Test]
    public async Task ResetToTail_NamedViewport_LeavesOtherViewportOffsetAlone()
    {
        var state = Seeded();

        state = HarborAppReducer.Update(state, VirtualizedChatTimeline.ResetToTailMsg(Files)).State;

        await Assert.That(state.Ui.ScrollOf(Files).Offset).IsEqualTo(0);
        await Assert.That(state.Ui.ScrollOffset).IsEqualTo(60);
    }

    [Test]
    public async Task TwoViewports_DoNotShareThumbHitRange()
    {
        var state = Seeded();
        var chatHit = HitRange(state.Ui.ScrollOf(FrameworkUiState.DefaultViewport));
        var filesHit = HitRange(state.Ui.ScrollOf(Files));
        await Assert.That(chatHit).IsNotEqualTo(filesHit);

        // Reposition chat; files' hit window must be untouched.
        state = HarborAppReducer.Update(state, new HarborAppMsg.ScrollClamp(20, FrameworkUiState.DefaultViewport)).State;
        await Assert.That(HitRange(state.Ui.ScrollOf(Files))).IsEqualTo(filesHit);
        await Assert.That(HitRange(state.Ui.ScrollOf(FrameworkUiState.DefaultViewport))).IsNotEqualTo(chatHit);
    }

    [Test]
    public async Task MeasureMsgs_AndResetToTailMsg_CarryViewportName()
    {
        var timeline = new VirtualizedChatTimeline();
        HarborAppMsg[] msgs = timeline.MeasureMsgs(24, Files);

        await Assert.That(((HarborAppMsg.Viewport)msgs[0]).ViewportName).IsEqualTo(Files);
        await Assert.That(((HarborAppMsg.HistoryMeasured)msgs[1]).ViewportName).IsEqualTo(Files);
        await Assert.That(((HarborAppMsg.ScrollClamp)msgs[2]).ViewportName).IsEqualTo(Files);
        await Assert.That(((HarborAppMsg.ScrollResetToTail)VirtualizedChatTimeline.ResetToTailMsg(Files)).ViewportName).IsEqualTo(Files);

        // Omitted name still means the chat handle (behavior preservation).
        await Assert.That(((HarborAppMsg.Viewport)timeline.MeasureMsgs(24)[0]).ViewportName)
            .IsEqualTo(FrameworkUiState.DefaultViewport);
    }
}
