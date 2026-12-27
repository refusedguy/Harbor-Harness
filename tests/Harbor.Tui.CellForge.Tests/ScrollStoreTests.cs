using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Abstractions.Models;

using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// CF-B-006 + CF-C-002/C-003: scroll goes through the store. PageUp/PageDown,
/// arrows, Home/End and mouse-wheel ticks are <see cref="HarborAppMsg"/> values
/// (verified names: <c>KeyInput</c> + <c>ScrollResetToTail</c> + <c>ScrollClamp</c>,
/// geometry via <c>Viewport</c> + <c>HistoryMeasured</c>) dispatched to a real
/// <see cref="UiStore"/>; <see cref="VirtualizedChatTimeline"/> mirrors the
/// snapshot back via <c>ApplyStoreState</c> (tail-follow derived from
/// <c>ScrollOffset == 0</c>); resize re-ports geometry via <c>MeasureMsgs</c>.
/// </summary>
public class ScrollStoreTests
{
    private sealed class StoreBlock : IChatBlock
    {
        private readonly int _rows;
        public StoreBlock(string text, int rows = 1)
        {
            Text = text;
            _rows = Math.Max(1, rows);
        }
        public string Text { get; }
        public string Kind => "fixed";
        public bool IsStreamContinuation => false;
        public int BudgetBytes => 64;
        public BlockMeasure Measure(int width) => BlockMeasure.Exact(_rows);
        public int CheapEstimate(int width) => _rows;

        public void Paint(in BlockPaintContext ctx)
        {
            ctx.Buffer.SetText(ctx.Rect.X, ctx.Rect.Y, Text, CellStyle.Plain);
        }

        public string RawText() => Text;
    }

    private static HarborUiStore SeededStore(int viewportLines, int totalLines)
    {
        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.Viewport(viewportLines));
        _ = store.Dispatch(new HarborAppMsg.HistoryMeasured(totalLines));
        return store;
    }

    private static VirtualizedChatTimeline Populated(int blocks, int width, int viewportH)
    {
        var timeline = new VirtualizedChatTimeline();
        for (int i = 0; i < blocks; i++)
        {
            timeline.Append(new StoreBlock($"line {i}"));
        }

        _ = timeline.PrepareFrame(width, viewportH);
        return timeline;
    }

    [Test]
    public async Task KeyFactories_ProduceVerifiedUiMsgShapes()
    {
        var pageUp = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.PageUpMsg();
        await Assert.That(pageUp.Action).IsEqualTo(ChatAction.ScrollUpPage);

        var pageDown = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.PageDownMsg();
        await Assert.That(pageDown.Action).IsEqualTo(ChatAction.ScrollDownPage);

        var top = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.ScrollTopMsg();
        await Assert.That(top.Action).IsEqualTo(ChatAction.ScrollTop);

        var bottom = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.ScrollBottomMsg();
        await Assert.That(bottom.Action).IsEqualTo(ChatAction.ScrollBottom);

        await Assert.That(VirtualizedChatTimeline.ResetToTailMsg() is HarborAppMsg.ScrollResetToTail).IsTrue();
    }

    [Test]
    public async Task PageDown_PageUp_ViaDispatch_MovesAndClampsOffset()
    {
        var store = SeededStore(viewportLines: 10, totalLines: 30); // max = 20
        _ = store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20);

        _ = store.Dispatch(VirtualizedChatTimeline.PageDownMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(12); // 20 - (10 - 2)

        _ = store.Dispatch(VirtualizedChatTimeline.PageUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20); // 12 + 8, clamped

        _ = store.Dispatch(VirtualizedChatTimeline.PageUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20); // stays at the top
    }

    [Test]
    public async Task Wheel_ViaRouter_DispatchesLineScroll()
    {
        var store = SeededStore(viewportLines: 10, totalLines: 30);

        // #33/T2: the engine's target callback is Action<UiKeyDto>, not a store
        // dispatch — the engine does not know what a scroll key means. The host
        // resolves it, here through the timeline's own binding table.
        var target = new TimelineWheelTarget("timeline", key => { _ = store.Dispatch(VirtualizedChatTimeline.WheelMsg(key)); });
        var router = new MouseRouter();
        router.Bind(target, new EngineCells.Rect(0, 0, 80, 24));

        router.Wheel(5, 5, 3); // one tick = one line message, magnitude stays host-side
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(1);

        router.Wheel(5, 5, -1);
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0);

        router.Wheel(5, 5, -1);
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0); // clamped at the tail

        // The engine half: sign → framework-neutral direction, nothing else.
        await Assert.That(MouseRouter.WheelToKey(2).Kind).IsEqualTo(EngineInput.UiKeyKind.Up);
        await Assert.That(MouseRouter.WheelToKey(-1).Kind).IsEqualTo(EngineInput.UiKeyKind.Down);
        await Assert.That(MouseRouter.WheelToKey(0)).IsEqualTo(EngineInput.UiKeyDto.Unknown);

        // The host half: direction → store action. Together they are exactly what
        // the pre-#435 single method returned.
        var up = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.WheelMsg(MouseRouter.WheelToKey(2));
        await Assert.That(up.Action).IsEqualTo(ChatAction.ScrollUpLine);

        var down = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.WheelMsg(MouseRouter.WheelToKey(-1));
        await Assert.That(down.Action).IsEqualTo(ChatAction.ScrollDownLine);

        var none = (HarborAppMsg.KeyInput)VirtualizedChatTimeline.WheelMsg(MouseRouter.WheelToKey(0));
        await Assert.That(none.Action).IsEqualTo(ChatAction.None);
    }

    [Test]
    public async Task TailFollow_UnpinRepin_ViaStore()
    {
        var timeline = Populated(blocks: 20, width: 40, viewportH: 5);
        var store = SeededStore(viewportLines: 5, totalLines: 20);

        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 5);
        await Assert.That(timeline.FollowTail).IsTrue();
        await Assert.That(timeline.ScrollY).IsEqualTo(15);

        _ = store.Dispatch(VirtualizedChatTimeline.PageUpMsg()); // offset 0 -> 3
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(3);

        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 5);
        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsEqualTo(12);

        timeline.Append(new StoreBlock("new arrival"));
        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 5);
        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsEqualTo(13); // tail moved on, view did not jump

        _ = store.Dispatch(VirtualizedChatTimeline.ResetToTailMsg());
        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 5);
        await Assert.That(timeline.FollowTail).IsTrue();
        await Assert.That(timeline.ScrollY).IsEqualTo(16);
    }

    [Test]
    public async Task Clamp_Boundaries()
    {
        var store = SeededStore(viewportLines: 10, totalLines: 30); // max = 20

        _ = store.Dispatch(VirtualizedChatTimeline.ScrollBottomMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0);

        _ = store.Dispatch(VirtualizedChatTimeline.LineDownMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0); // clamped at the tail

        _ = store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20);

        _ = store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20);

        _ = store.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20); // clamped at the top

        _ = store.Dispatch(new HarborAppMsg.ScrollClamp(5));
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(5);

        _ = store.Dispatch(new HarborAppMsg.ScrollClamp(0));
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0);
    }

    [Test]
    public async Task WheelUp_WhenContentFits_KeepsFollowTail()
    {
        // Regression: wheel-up at the tail used to unpin even when max scroll
        // was 0, after which new messages stopped following the bottom.
        var timeline = Populated(blocks: 3, width: 40, viewportH: 5);
        var store = HarborAppReducer.CreateStore();
        foreach (HarborAppMsg msg in timeline.MeasureMsgs(5))
        {
            _ = store.Dispatch(msg);
        }

        _ = store.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0);

        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 5);
        await Assert.That(timeline.FollowTail).IsTrue();
        await Assert.That(timeline.ScrollY).IsEqualTo(0);

        // Direct timeline path too: a no-op upward tick never drops follow-tail.
        timeline.ScrollBy(-3);
        await Assert.That(timeline.FollowTail).IsTrue();
    }

    [Test]
    public async Task StoreOffset_IsMappedInRows_NotBlockCount()
    {
        // Regression: the REPL pushed block count as the history total, so a
        // multi-row block made every scroll offset/percentage wrong.
        var timeline = new VirtualizedChatTimeline();
        for (int i = 0; i < 5; i++)
        {
            timeline.Append(new StoreBlock($"line {i}", rows: 4));
        }

        _ = timeline.PrepareFrame(width: 40, viewportH: 6); // 20 rows, max = 14
        var store = HarborAppReducer.CreateStore();
        foreach (HarborAppMsg msg in timeline.MeasureMsgs(6))
        {
            _ = store.Dispatch(msg);
        }

        await Assert.That(store.State.Ui.TotalLines).IsEqualTo(20);
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0);

        // PageUp adds viewport-2 = 4 rows from the tail, not 4 blocks.
        _ = store.Dispatch(VirtualizedChatTimeline.PageUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(4);

        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 6);
        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsEqualTo(10); // 14 - 4
    }

    [Test]
    public async Task ApplyStoreState_WithSmoothScroll_StartsAnimationInsteadOfSnapping()
    {
        var timeline = Populated(blocks: 30, width: 40, viewportH: 10);
        var store = HarborAppReducer.CreateStore();
        foreach (HarborAppMsg msg in timeline.MeasureMsgs(10))
        {
            _ = store.Dispatch(msg);
        }

        timeline.EnableSmoothScroll();
        timeline.NowMs = 1_000;
        _ = store.Dispatch(VirtualizedChatTimeline.PageUpMsg());
        timeline.NowMs = 1_010;

        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 10);

        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsEqualTo(12); // max 20 - offset 8
        await Assert.That(timeline.HasActiveAnimation).IsTrue();
    }

    [Test]
    public async Task Resize_Viewport_HistoryMeasured_ScrollClamp()
    {
        var store = SeededStore(viewportLines: 10, totalLines: 30);
        _ = store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20);

        // The Viewport arm reports geometry only — a stale offset survives until
        // the host dispatches the trailing ScrollClamp (MeasureMsgs order).
        _ = store.Dispatch(new HarborAppMsg.Viewport(25));
        await Assert.That(store.State.Ui.ViewportLines).IsEqualTo(25);
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(20);

        _ = store.Dispatch(new HarborAppMsg.ScrollClamp(5));
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(5);

        var timeline = Populated(blocks: 30, width: 40, viewportH: 25);
        HarborAppMsg[] msgs = timeline.MeasureMsgs(25);
        await Assert.That(msgs.Length).IsEqualTo(3);
        await Assert.That(((HarborAppMsg.Viewport)msgs[0]).HistoryHeight).IsEqualTo(25);
        await Assert.That(((HarborAppMsg.HistoryMeasured)msgs[1]).TotalLines).IsEqualTo(30);
        await Assert.That(((HarborAppMsg.ScrollClamp)msgs[2]).MaxScroll).IsEqualTo(5);

        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 25);
        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsEqualTo(0); // offset 5 = max -> top row
    }

    [Test]
    public async Task Roundtrip_Timeline_Store_Timeline()
    {
        var timeline = Populated(blocks: 30, width: 40, viewportH: 10);
        var store = HarborAppReducer.CreateStore();
        foreach (HarborAppMsg msg in timeline.MeasureMsgs(10))
        {
            _ = store.Dispatch(msg);
        }

        await Assert.That(store.State.Ui.ViewportLines).IsEqualTo(10);
        await Assert.That(store.State.Ui.TotalLines).IsEqualTo(30);

        _ = store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 10);
        await Assert.That(timeline.FollowTail).IsFalse();
        await Assert.That(timeline.ScrollY).IsEqualTo(0);

        _ = store.Dispatch(VirtualizedChatTimeline.ResetToTailMsg());
        _ = timeline.ApplyStoreState(store.State, width: 40, viewportH: 10);
        await Assert.That(timeline.FollowTail).IsTrue();
        await Assert.That(timeline.ScrollY).IsEqualTo(20);
    }
}
