using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Deterministic streaming cadence proof for the CellForge chat bridge:
///     slow providers reveal a partial line in bounded slices, and bursts of
///     remote-style MessageUpdateEvents never paint the whole answer in one
///     frame. Pacing is driven only by injected ticks, so no wall clock is
///     involved.
/// </summary>
public class StreamCoalescerCadenceTests
{
    private static (FakeEventBus Bus, ChatTimelinePanel Panel, ChatScreenBridge Bridge) New()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 60, 8);
        var bridge = new ChatScreenBridge(bus, panel, new StatusViewModel { Model = "remote/model" });
        return (bus, panel, bridge);
    }

    private static string LiveText(ChatTimelinePanel panel) =>
        ((StreamingMarkdownBlock)panel.Timeline.BlockAt(0)).RawText().TrimEnd('\n');

    [Test]
    public async Task SlowProvider_SingleLine_RevealsPartialTailInBoundedSlices()
    {
        var (bus, panel, bridge) = New();
        using var _ = bridge;
        await bus.PublishAsync(TestEvents.MessageStart(AssistantMessage.Empty("s1", "m")));

        const string answer = "0123456789abcdefghijklmnopqrstuvwxyz";
        await bus.PublishAsync(TestEvents.TextDeltaUpdate("t1", answer));

        await Assert.That(LiveText(panel)).IsEqualTo(string.Empty)
            .Because("deltas buffer until a render tick drains the pacer");

        bridge.Tick(nowMs: 0);
        await Assert.That(LiveText(panel)).IsEqualTo("0123")
            .Because("the first partial-line slice is the 4-char floor");

        bridge.Tick(nowMs: 32);
        await Assert.That(LiveText(panel)).IsEqualTo(answer[..24])
            .Because("a 32 ms elapsed tick reveals 4 + 16 = 20 chars, still short of the answer");

        bridge.Tick(nowMs: 64);
        await Assert.That(LiveText(panel)).IsEqualTo(answer)
            .Because("the final tick drains the remaining tail");

        await bus.PublishAsync(TestEvents.MessageEnd(AssistantMessage.Empty("s1", "m")));
        var committed = (AssistantMarkdownBlock)panel.Timeline.BlockAt(0);
        await Assert.That(committed.RawText()).IsEqualTo(answer);
    }

    [Test]
    public async Task BurstyProvider_SmoothBurst_RevealsOneLinePerTick_AndFollowsTail()
    {
        var (bus, panel, bridge) = New();
        using var _ = bridge;
        await bus.PublishAsync(TestEvents.MessageStart(AssistantMessage.Empty("s1", "m")));

        // Five complete lines in one MessageUpdateEvent: below EnterDepth (8).
        await bus.PublishAsync(TestEvents.TextDeltaUpdate("t1", "line-1\nline-2\nline-3\nline-4\nline-5\n"));

        await Assert.That(LiveText(panel)).IsEqualTo(string.Empty);

        bridge.Tick(nowMs: 0);
        await Assert.That(LiveText(panel)).IsEqualTo("line-1")
            .Because("a fast burst must reveal only the first line on its first frame");

        bridge.Tick(nowMs: 16);
        string two = LiveText(panel);
        await Assert.That(two).IsEqualTo("line-1\nline-2");
        await Assert.That(two).DoesNotContain("line-5");

        bridge.Tick(nowMs: 32);
        bridge.Tick(nowMs: 48);
        bridge.Tick(nowMs: 64);
        await Assert.That(LiveText(panel)).IsEqualTo("line-1\nline-2\nline-3\nline-4\nline-5");

        _ = panel.Timeline.PrepareFrame(width: 60, viewportH: 3);
        await Assert.That(panel.Timeline.FollowTail).IsTrue()
            .Because("streaming reveals keep the feed pinned to the live tail");
        await Assert.That(panel.Timeline.ScrollY)
            .IsEqualTo(Math.Max(0, panel.Timeline.TotalHeight - 3));

        await bus.PublishAsync(TestEvents.MessageEnd(AssistantMessage.Empty("s1", "m")));
    }

    [Test]
    public async Task DeepBurst_EntersCatchUp_ButStillNeverDumpsEverythingInOneFrame()
    {
        var (bus, panel, bridge) = New();
        using var _ = bridge;
        await bus.PublishAsync(TestEvents.MessageStart(AssistantMessage.Empty("s1", "m")));

        string burst = string.Join("", Enumerable.Range(1, 12).Select(i => $"burst-{i}\n"));
        await bus.PublishAsync(TestEvents.TextDeltaUpdate("t1", burst));

        bridge.Tick(nowMs: 0);
        string first = LiveText(panel);
        await Assert.That(first).IsEqualTo("burst-1")
            .Because("the transition tick into CatchUp still reveals exactly one line");

        bridge.Tick(nowMs: 1);
        string drained = LiveText(panel);
        await Assert.That(drained).Contains("burst-1");
        await Assert.That(drained).Contains("burst-12")
            .Because("CatchUp drains the remaining queue on the following tick per CommitTickPacer semantics");

        await bus.PublishAsync(TestEvents.MessageEnd(AssistantMessage.Empty("s1", "m")));
    }
}
