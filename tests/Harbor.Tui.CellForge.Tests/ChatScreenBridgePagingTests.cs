using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.Framework;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Older history pages prepend ahead of the resident timeline blocks.</summary>
public class ChatScreenBridgePagingTests
{
    [Test]
    public async Task PrependHistory_PlacesOlderBlocksFirst_AndDoesNotDuplicate()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        var status = new StatusViewModel { Model = "m" };
        using var bridge = new ChatScreenBridge(bus, panel, status, autoSubscribe: false);

        bridge.ReplayHistory([WidgetFixtures.UserMsg("s1", "NEWER-USER")]);
        var older = WidgetFixtures.UserMsg("s1", "OLDER-USER");
        var middle = WidgetFixtures.AssistantMsg("s1", "MIDDLE-ASSISTANT");
        bridge.PrependHistory([older, middle]);

        var tl = panel.Timeline;
        await Assert.That(tl.Count).IsEqualTo(3);
        await Assert.That(tl.BlockAt(0).RawText()).Contains("OLDER-USER");
        await Assert.That(tl.BlockAt(1).RawText()).Contains("MIDDLE-ASSISTANT");
        await Assert.That(tl.BlockAt(2).RawText()).Contains("NEWER-USER");

        bridge.PrependHistory([older, middle]);
        await Assert.That(tl.Count).IsEqualTo(3);
    }
}
