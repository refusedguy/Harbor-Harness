using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     WP8b/S14 ownership contracts: the CellForge <see cref="ToolCardTracker"/>
///     is a thin adapter over the renderer-neutral <c>Harbor.Ui.App.Streaming</c>
///     state (tool/task/read-group transitions, store-backed streaming slice),
///     and <see cref="InlineImageAdapter"/> is the single pending-image queue
///     shared by live tool results and history replay.
/// </summary>
public class StreamingOwnershipTests
{
    [Test]
    public async Task ToolCardTracker_CoalescesReadGroupAndTogglesWithoutBridge()
    {
        var panel = new ChatTimelinePanel("chat", 40, 8);
        var images = new InlineImageAdapter(panel);
        var tracker = new ToolCardTracker(panel, images) { NowMs = 100 };

        tracker.EnsureCard("r1", "read", TestArgs.FromJson("{\"path\":\"a.cs\"}"));
        tracker.EnsureCard("r2", "grep", TestArgs.FromJson("{\"pattern\":\"x\"}"));

        await Assert.That(panel.Timeline.Count).IsEqualTo(1);
        var group = (ReadGroupBlock)panel.Timeline.BlockAt(0);
        await Assert.That(group.Members.Count).IsEqualTo(2);

        await Assert.That(tracker.ToggleToolCard("missing")).IsFalse();
        await Assert.That(tracker.ToggleToolCard("r2")).IsTrue();
        await Assert.That(group.IsExpanded).IsTrue();

        tracker.CompleteCard(new ToolExecutionEndEvent("r1", ToolResult.Success("ok"), IsError: false));
        await Assert.That(group.Members[0].State.Status).IsEqualTo(ToolCallState.Success);
        await Assert.That(group.Members[1].State.Status).IsEqualTo(ToolCallState.Running);
    }

    [Test]
    public async Task ToolCardTracker_CompletesWithAttachmentAndQueuesThroughInlineImageAdapter()
    {
        var panel = new ChatTimelinePanel("chat", 40, 8);
        var images = new InlineImageAdapter(panel);
        var tracker = new ToolCardTracker(panel, images) { NowMs = 50 };

        tracker.EnsureCard("t1", "bash", TestArgs.FromJson("{\"cmd\":\"ls\"}"));
        tracker.CompleteCard(new ToolExecutionEndEvent(
            "t1",
            new ToolResult("saved", IsError: false, Attachments:
            [
                new FileAttachment("shots/a.png", "image/png", [1, 2, 3]),
            ]),
            IsError: false));

        await Assert.That(panel.Timeline.Count).IsEqualTo(2);
        await Assert.That(panel.Timeline.BlockAt(1).Kind).IsEqualTo("image");
        await Assert.That(images.TryTakePendingImage(out var pending)).IsTrue();
        await Assert.That(pending.Path).IsEqualTo("shots/a.png");
        await Assert.That(pending.MimeType).IsEqualTo("image/png");
        await Assert.That(images.TryTakePendingImage(out _)).IsFalse();
    }

    [Test]
    public async Task HistoryReplay_QueuesImagesIntoSharedInlineImageAdapter()
    {
        var panel = new ChatTimelinePanel("chat", 40, 8);
        var status = new StatusViewModel();
        var streams = new StreamCoalescer(panel, status);
        var images = new InlineImageAdapter(panel);
        var replay = new HistoryReplay(panel, streams, images);

        var image = TestMessages.AssistantParts(
            [new TextPart("before"), new FilePart("shots/a.png", "image/png", 2, [1, 2])],
            sessionId: "s1");
        replay.Replay([image]);

        await Assert.That(panel.Timeline.Count).IsEqualTo(2);
        await Assert.That(images.TryTakePendingImage(out var pending)).IsTrue();
        await Assert.That(pending.Path).IsEqualTo("shots/a.png");
        await Assert.That(pending.Data).IsEquivalentTo(new byte[] { 1, 2 });
        await Assert.That(images.TryTakePendingImage(out _)).IsFalse();
    }

    [Test]
    public async Task Bridge_WithSharedStore_PublishesStreamingSlice()
    {
        var panel = new ChatTimelinePanel("chat", 40, 8);
        var status = new StatusViewModel();
        using var bridge = new ChatScreenBridge(new FakeEventBus(), panel, status, autoSubscribe: false);
        var store = HarborAppReducer.CreateStore();
        bridge.StreamingStore = store;

        await bridge.AcceptAsync(new ToolExecutionStartEvent("s1", "bash", TestArgs.FromJson("{\"cmd\":\"ls\"}")));
        await Assert.That(store.State.Streaming.FindToolCard("s1")).IsNotNull();
        await Assert.That(store.State.Streaming.FindToolCard("s1")!.ToolName).IsEqualTo("bash");

        await bridge.AcceptAsync(TestEvents.ToolExecutionEnd("s1", ToolResult.Success("ok")));
        await Assert.That(store.State.Streaming.FindToolCard("s1")).IsNull();
    }
}
