using System.Text;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Track C contour: raw terminal keys translate to <see cref="UiKeyDto"/> via
/// <see cref="KeyEventMapper"/>, cross into <see cref="UiKey"/> through
/// <see cref="KeyEventAdapter"/>, resolve to <see cref="ChatAction"/> through
/// the central <see cref="ChatKeyMap"/> (no shell-side branches), and the
/// resulting <see cref="HarborAppMsg.KeyInput"/> drives the store — including wheel,
/// geometry-measure and scroll-anchor messages.
/// </summary>
public class CellForgeKeymapContourTests
{
    private static readonly ChatKeyMap Map = new();

    private static ChatAction Resolve(KeyEvent key) =>
        KeyEventMapper.TryMap(key, out var dto) ? Map.Resolve(KeyEventAdapter.ToUiKey(dto)) : ChatAction.None;

    [Test]
    public async Task Resolve_NavigationKeys_MapToScrollActions()
    {
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.Up))).IsEqualTo(ChatAction.ScrollUpLine);
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.Down))).IsEqualTo(ChatAction.ScrollDownLine);
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.PageUp))).IsEqualTo(ChatAction.ScrollUpPage);
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.PageDown))).IsEqualTo(ChatAction.ScrollDownPage);
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.Home))).IsEqualTo(ChatAction.ScrollTop);
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.End))).IsEqualTo(ChatAction.ScrollBottom);
    }

    [Test]
    public async Task Resolve_CommandKeys_MapToActions()
    {
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.Enter))).IsEqualTo(ChatAction.Submit);
        await Assert.That(Resolve(KeyEvent.Simple(KeyCode.Escape))).IsEqualTo(ChatAction.Quit);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('c'), KeyModifiers.Ctrl))).IsEqualTo(ChatAction.Abort);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('l'), KeyModifiers.Ctrl))).IsEqualTo(ChatAction.Clear);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('j'), KeyModifiers.Ctrl))).IsEqualTo(ChatAction.JumpPalette);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('?')))).IsEqualTo(ChatAction.HelpPanel);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('x')))).IsEqualTo(ChatAction.Char);
    }

    [Test]
    public async Task Resolve_GlobalChords_MapToHostEffectActions()
    {
        // #3615: the four chords the REPL used to decode by hand travel the
        // same raw-key → mapper → adapter → ChatKeyMap path as every other key.
        // A plain char still falls through to Char rather than being claimed.
        await Assert.That(Resolve(KeyEvent.Char(new Rune('p'), KeyModifiers.Ctrl))).IsEqualTo(ChatAction.TogglePalette);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('j'), KeyModifiers.Ctrl))).IsEqualTo(ChatAction.JumpPalette);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('e'), KeyModifiers.Ctrl))).IsEqualTo(ChatAction.OpenExternalEditor);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('/')))).IsEqualTo(ChatAction.OpenSlashPalette);
        await Assert.That(Resolve(KeyEvent.Char(new Rune('x')))).IsEqualTo(ChatAction.Char);
    }

    [Test]
    public async Task TryMap_Release_CarriesNoKeyMeaning()
    {
        var release = new KeyEvent(KeyCode.Char, new Rune('x'), KeyModifiers.None, KeyEventType.Release, false);
        await Assert.That(KeyEventMapper.TryMap(release, out _)).IsFalse();
        await Assert.That(Resolve(release)).IsEqualTo(ChatAction.None);
    }

    [Test]
    public async Task KeyInputDispatch_ScrollsSeededStore()
    {
        var store = HarborAppReducer.CreateStore();
        store.Dispatch(new HarborAppMsg.Viewport(10));
        store.Dispatch(new HarborAppMsg.HistoryMeasured(100));

        _ = store.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(1);

        _ = store.Dispatch(VirtualizedChatTimeline.PageUpMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(1 + 8);

        _ = store.Dispatch(VirtualizedChatTimeline.LineDownMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(8);

        _ = store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(90);

        _ = store.Dispatch(VirtualizedChatTimeline.ScrollBottomMsg());
        await Assert.That(store.State.Ui.ScrollOffset).IsEqualTo(0);
    }

    [Test]
    public async Task WheelMsg_MapsSignToLineScroll()
    {
        await Assert.That(VirtualizedChatTimeline.WheelMsg(1) is HarborAppMsg.KeyInput k1 && k1.Action == ChatAction.ScrollUpLine).IsTrue();
        await Assert.That(VirtualizedChatTimeline.WheelMsg(-1) is HarborAppMsg.KeyInput k2 && k2.Action == ChatAction.ScrollDownLine).IsTrue();
        await Assert.That(VirtualizedChatTimeline.WheelMsg(0) is HarborAppMsg.KeyInput k3 && k3.Action == ChatAction.None).IsTrue();
    }

    [Test]
    public async Task MeasureMsgs_OrderIsViewportHistoryScrollClamp()
    {
        var timeline = new VirtualizedChatTimeline();
        var msgs = timeline.MeasureMsgs(24);

        await Assert.That(msgs.Length).IsEqualTo(3);
        await Assert.That(msgs[0] is HarborAppMsg.Viewport v && v.HistoryHeight == 24).IsTrue();
        await Assert.That(msgs[1] is HarborAppMsg.HistoryMeasured).IsTrue();
        await Assert.That(msgs[2] is HarborAppMsg.ScrollClamp).IsTrue();
    }
}
