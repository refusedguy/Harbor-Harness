using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Onboarding;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Overlays;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Unified overlay modal-barrier contract: every modal family declares a
/// barrier, swallows unhandled keys, closes on Escape, releases focus on close,
/// re-seats geometry on resize, treats click-outside as a no-op, and leaves
/// toasts non-blocking on the top of the stack.
/// </summary>
[NotInParallel("pty")]
public sealed class OverlayModalBarrierTests
{
    private sealed class RecordingLayer(string id, Rect bounds, bool consumes = false) : IOverlayLayer
    {
        public string Id { get; } = id;

        public Rect Bounds { get; } = bounds;

        public bool Visible => true;

        public bool Opaque => true;

        public bool HitTransparent => false;

        public int SeenKeys { get; private set; }

        public bool OnKey(in KeyEvent key)
        {
            SeenKeys++;
            return consumes;
        }

        public void Paint(ScreenBuffer buffer, Rect clip)
        {
        }
    }

    private static ChatScreen BuildScreen(int cols, int rows)
    {
        var screen = ChatScreen.Build(
            new ComposerController(),
            new StatusViewModel { Model = "m" },
            includeSidebar: false,
            includeTabStrip: false,
            mascotMode: MascotMode.Off,
            enableEntranceFx: false,
            fixedTick: 0);
        screen.Tree.Solve(cols, rows);
        return screen;
    }

    private static ImageBlock TinyImage() =>
        new("shot.png", "image/png", 10, new byte[] { 1, 2, 3 });

    private static KeyEvent Esc() => KeyEvent.Simple(KeyCode.Escape);

    private static KeyEvent Release(KeyCode key, Rune rune = default) =>
        new(key, rune, KeyModifiers.None, KeyEventType.Release, isKittyEncoded: true);

    [Test]
    public async Task EveryModalFamily_RaisesABarrier_AndStarvesTheLayerBeneath()
    {
        var viewport = new Rect(0, 0, 80, 24);
        var cases = new List<(string Name, IOverlayLayer Layer, Action<Rect> Sync)>();
        var dialogModel = new DialogOverlay();
        dialogModel.ShowAlert("Title", "Body");
        var dialog = new DialogOverlayLayer(dialogModel);
        cases.Add(("dialog", dialog, dialog.Sync));

        var imageModel = new ImageViewerOverlay();
        imageModel.Show(TinyImage(), null);
        var image = new ImageViewerOverlayLayer(imageModel);
        cases.Add(("image", image, image.Sync));

        var markupModel = new MarkupOverlay();
        markupModel.Sync(MarkupOverlayState.Open("/tmp/a.png", "a.png", 10, 10, 0));
        var markup = new MarkupOverlayLayer(markupModel);
        cases.Add(("markup", markup, markup.Sync));

        var terminalModel = new FloatingTerminalController();
        terminalModel.Attach();
        var terminal = new FloatingTerminalOverlayLayer(terminalModel);
        cases.Add(("terminal", terminal, terminal.Sync));

        var sheetModel = new SheetOverlay { Extent = 20 };
        sheetModel.Open();
        var sheetLayer = new SheetOverlayLayer(sheetModel);
        cases.Add(("sheet", sheetLayer, sheetLayer.Sync));

        var whichKeyModel = new WhichKeyHelpOverlay();
        whichKeyModel.Show();
        var whichKey = new WhichKeyHelpOverlayLayer(whichKeyModel);
        cases.Add(("whichkey", whichKey, whichKey.Sync));

        var setupModel = new SetupChecklistOverlay();
        setupModel.Show();
        var setupLayer = new SetupChecklistOverlayLayer(setupModel);
        cases.Add(("setup", setupLayer, setupLayer.Sync));

        foreach ((string name, IOverlayLayer layer, Action<Rect> sync) in cases)
        {
            sync(viewport);
            var stack = new OverlayStack();
            var beneath = new RecordingLayer("beneath", viewport, consumes: true);
            stack.Push(beneath);
            stack.Push(layer);

            await Assert.That(layer.IsModal).IsTrue().Because($"{name} is a modal family");
            await Assert.That(layer.Visible).IsTrue().Because($"{name} is shown");
            await Assert.That(stack.TopModal?.Id).IsEqualTo(layer.Id);
            await Assert.That(stack.HasModalBarrier).IsTrue();

            _ = stack.RouteKey(KeyEvent.Char(new Rune('x')));
            await Assert.That(beneath.SeenKeys).IsEqualTo(0)
                .Because($"{name} must keep unhandled keys from the layer beneath");
        }
    }

    [Test]
    public async Task Escape_ClosesEachModalFamily_AndDropsTheBarrier()
    {
        var dialog = new DialogOverlay();
        dialog.ShowAlert("Title", "Body");
        await Assert.That(dialog.HandleKey(Esc())).IsTrue();
        await Assert.That(dialog.Visible).IsFalse();

        var image = new ImageViewerOverlay();
        image.Show(TinyImage(), null);
        await Assert.That(image.HandleKey(Esc())).IsTrue();
        await Assert.That(image.Visible).IsFalse();

        var sheet = new SheetOverlay { Extent = 20 };
        sheet.Open();
        await Assert.That(sheet.HandleKey(Esc())).IsTrue();
        await Assert.That(sheet.IsOpen).IsFalse();

        var markup = new MarkupOverlay();
        markup.Sync(MarkupOverlayState.Open("/tmp/a.png", "a.png", 10, 10, 0));
        await Assert.That(markup.HandleKey(Esc()) is HarborAppMsg.CloseMarkup).IsTrue();

        var whichKey = new WhichKeyHelpOverlay();
        whichKey.Show();
        await Assert.That(whichKey.HandleKey(Esc())).IsTrue();
        await Assert.That(whichKey.IsShown).IsFalse();

        var palette = new CommandPaletteView();
        palette.Controller.Show([new CommandItem("a", "A")]);
        await Assert.That(palette.HandleKey(Esc())).IsTrue();
        await Assert.That(palette.State.Visible).IsFalse();

        var picker = new FilePickerView();
        picker.Show([new FilePickerItem("a.cs")]);
        await Assert.That(picker.HandleKey(Esc())).IsTrue();
        await Assert.That(picker.Visible).IsFalse();

        var setup = new SetupChecklistOverlay();
        setup.Show();
        await Assert.That(setup.HandleKey(Esc())).IsTrue();
        await Assert.That(setup.Visible).IsFalse();

        var flow = new OnboardingController(HarborAppReducer.CreateStore());
        flow.Start([new OnboardingProvider("local", "Local", "m", false, null)]);
        await Assert.That(flow.HandleKey(Esc())).IsTrue();
        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Dialog.Visible).IsFalse();
    }

    [Test]
    public async Task Release_Events_ApplyNothing_OnModalKeyHandlers()
    {
        var image = new ImageViewerOverlay();
        image.Show(TinyImage(), null);
        image.ZoomIn();
        int zoom = image.Zoom;
        await Assert.That(image.HandleKey(Release(KeyCode.Char, new Rune('+')))).IsFalse();
        await Assert.That(image.Zoom).IsEqualTo(zoom);

        var sheet = new SheetOverlay { Extent = 20 };
        sheet.SetItems(new SheetFocusItem("a", "A"));
        sheet.Open();
        await Assert.That(sheet.HandleKey(Release(KeyCode.Tab))).IsFalse();
        await Assert.That(sheet.IsOpen).IsTrue();

        var palette = new CommandPaletteView();
        palette.Controller.Show([new CommandItem("a", "A")]);
        await Assert.That(palette.HandleKey(Release(KeyCode.Char, new Rune('x')))).IsFalse();
        await Assert.That(palette.State.Query).IsEqualTo(string.Empty);

        var picker = new FilePickerView();
        picker.Show([new FilePickerItem("a.cs")]);
        await Assert.That(picker.HandleKey(Release(KeyCode.Char, new Rune('x')))).IsFalse();
        await Assert.That(picker.Query).IsEqualTo(string.Empty);

        var whichKey = new WhichKeyHelpOverlay();
        whichKey.Show();
        await Assert.That(whichKey.HandleKey(Release(KeyCode.Escape))).IsFalse();
        await Assert.That(whichKey.IsShown).IsTrue();

        var setup = new SetupChecklistOverlay();
        setup.Show();
        await Assert.That(setup.HandleKey(Release(KeyCode.Escape))).IsFalse();
        await Assert.That(setup.Visible).IsTrue();
    }

    [Test]
    public async Task StackingOrder_WalksTheModalBarrierTopDown_AndLeavesToastsNonModal()
    {
        var screen = BuildScreen(80, 24);
        var viewport = new Rect(0, 0, 80, 24);
        screen.SetupChecklist.Show();
        screen.Dialog.ShowAlert("Title", "Body");
        screen.ImageViewer.Show(TinyImage(), null);
        screen.Markup.Sync(MarkupOverlayState.Open("/tmp/a.png", "a.png", 10, 10, 0));
        screen.Sheet.SetItems(new SheetFocusItem("a", "A"));
        screen.Sheet.Open();
        screen.FloatingTerminal.Attach();
        screen.Toasts.Show("note");
        screen.SyncOverlays(viewport);

        string[] layers = screen.Tree.Overlays.Layers.Select(l => l.Id).ToArray();
        await Assert.That(layers).IsEquivalentTo(new[]
        {
            SetupChecklistOverlayLayer.LayerId,
            DialogOverlayLayer.LayerId,
            ImageViewerOverlayLayer.LayerId,
            MarkupOverlayLayer.LayerId,
            SheetOverlayLayer.LayerId,
            FloatingTerminalOverlayLayer.LayerId,
            ToastOverlayLayer.LayerId,
        });

        await Assert.That(screen.Tree.Overlays.TopModal!.Id).IsEqualTo(FloatingTerminalOverlayLayer.LayerId);
        screen.FloatingTerminal.Detach();
        screen.SyncOverlays(viewport);
        await Assert.That(screen.Tree.Overlays.TopModal!.Id).IsEqualTo(SheetOverlayLayer.LayerId);
        screen.Sheet.Close();
        screen.SyncOverlays(viewport);
        await Assert.That(screen.Tree.Overlays.TopModal!.Id).IsEqualTo(MarkupOverlayLayer.LayerId);
        screen.Markup.Sync(MarkupOverlayState.Closed);
        screen.SyncOverlays(viewport);
        await Assert.That(screen.Tree.Overlays.TopModal!.Id).IsEqualTo(ImageViewerOverlayLayer.LayerId);
        screen.ImageViewer.Hide();
        screen.SyncOverlays(viewport);
        await Assert.That(screen.Tree.Overlays.TopModal!.Id).IsEqualTo(DialogOverlayLayer.LayerId);
        screen.Dialog.Dismiss();
        screen.SyncOverlays(viewport);
        await Assert.That(screen.Tree.Overlays.TopModal!.Id).IsEqualTo(SetupChecklistOverlayLayer.LayerId);
        screen.SetupChecklist.Hide();
        screen.SyncOverlays(viewport);
        await Assert.That(screen.Tree.Overlays.TopModal).IsNull();
        await Assert.That(screen.Tree.Overlays.HasModalBarrier).IsFalse();
    }

    [Test]
    public async Task MarkupAndTerminalLayers_RouteKeysThroughOnKey_AndTheBarrierStopsTheRest()
    {
        var viewport = new Rect(0, 0, 80, 24);

        // Markup: a gesture reaches MarkupOverlay.HandleKey through the layer;
        // an unhandled key is declined by the layer but stopped by the barrier.
        var markupModel = new MarkupOverlay();
        markupModel.Sync(MarkupOverlayState.Open("/tmp/a.png", "a.png", 10, 10, 0));
        var markup = new MarkupOverlayLayer(markupModel);
        markup.Sync(viewport);
        var markupBelow = new RecordingLayer("below-markup", viewport, consumes: true);
        var markupStack = new OverlayStack();
        markupStack.Push(markupBelow);
        markupStack.Push(markup);
        await Assert.That(markupStack.RouteKey(Esc())).IsTrue();
        await Assert.That(markupStack.RouteKey(KeyEvent.Char(new Rune('x')))).IsFalse();
        await Assert.That(markupBelow.SeenKeys).IsEqualTo(0);

        // Floating terminal: attached keys are fed to the live session through
        // the layer's OnKey; the barrier keeps the layer beneath starved.
        var terminalModel = new FloatingTerminalController();
        terminalModel.Attach();
        var terminal = new FloatingTerminalOverlayLayer(terminalModel);
        terminal.Sync(viewport);
        var terminalBelow = new RecordingLayer("below-terminal", viewport);
        var terminalStack = new OverlayStack();
        terminalStack.Push(terminalBelow);
        terminalStack.Push(terminal);
        await Assert.That(terminalStack.RouteKey(KeyEvent.Char(new Rune('q')))).IsTrue();
        await Assert.That(terminalStack.RouteKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
        await Assert.That(terminalModel.Session!.CurrentInput).IsEmpty();
        await Assert.That(string.Join("\n", terminalModel.Session!.Lines)).Contains("q");
        await Assert.That(terminalBelow.SeenKeys).IsEqualTo(0);
        await Assert.That(terminalModel.Detach()).IsTrue();
        await Assert.That(terminalStack.RouteKey(KeyEvent.Char(new Rune('z')))).IsFalse()
            .Because("a detached terminal layer forwards nothing to the session");
        await Assert.That(terminalBelow.SeenKeys).IsEqualTo(1);
    }

    [Test]
    public async Task Toasts_DoNotStealKeysOrRaiseABarrier_AndStackAndExpireCleanly()
    {
        var viewport = new Rect(0, 0, 80, 24);
        var toasts = new ToastOverlay();
        for (int i = 0; i < 6; i++)
        {
            toasts.Show($"toast {i}");
        }

        var layer = new ToastOverlayLayer(toasts);
        layer.Sync(viewport);
        var stack = new OverlayStack();
        var beneath = new RecordingLayer("beneath", viewport, consumes: true);
        stack.Push(beneath);
        stack.Push(layer);

        await Assert.That(layer.IsModal).IsFalse();
        await Assert.That(stack.HasModalBarrier).IsFalse();
        await Assert.That(stack.RouteKey(KeyEvent.Char(new Rune('k')))).IsTrue();
        await Assert.That(beneath.SeenKeys).IsEqualTo(1);

        var buffer = TestRender.Buffer(40, 6);
        Rect strip = toasts.ComputeBounds(new Rect(0, 0, 40, 6));
        toasts.Paint(buffer, strip); // drains pending and paints in the same pass
        await Assert.That(toasts.Active.Count).IsEqualTo(4);
        await Assert.That(toasts.Count).IsEqualTo(6);

        for (int i = 0; i < 240; i++)
        {
            toasts.Tick();
        }

        await Assert.That(toasts.Active.Count).IsEqualTo(4);
        await Assert.That(toasts.Active[0].Message).IsEqualTo("toast 1");
        await Assert.That(toasts.Count).IsEqualTo(5);
        toasts.Clear();
        await Assert.That(toasts.IsEmpty).IsTrue();
    }

    [Test]
    public async Task ClickOutside_Modal_IsANoOp_AndReachesBaseOnlyAfterClose()
    {
        var viewport = new Rect(0, 0, 80, 24);
        var baseLayer = new RecordingLayer("base", viewport);
        var dialog = new DialogOverlay();
        dialog.ShowAlert("Title", "Body");
        var layer = new DialogOverlayLayer(dialog);
        layer.Sync(viewport);
        var stack = new OverlayStack();
        stack.Push(baseLayer);
        stack.Push(layer);

        Rect box = layer.Bounds;
        await Assert.That(stack.HitTest(box.X + 1, box.Y + 1)!.Id).IsEqualTo(DialogOverlayLayer.LayerId);
        await Assert.That(stack.HitTest(0, 0)).IsNull();

        dialog.Dismiss();
        layer.Sync(viewport);
        await Assert.That(stack.HitTest(0, 0)!.Id).IsEqualTo("base");
    }

    [Test]
    public async Task Resize_ReSeatsOpenModal_WithoutStaleGeometry()
    {
        var screen = BuildScreen(80, 24);
        screen.Dialog.ShowPrompt("Resize title", "Resize body", "draft");
        screen.Sheet.SetItems(new SheetFocusItem("a", "A"));
        screen.Sheet.Open();
        screen.SyncOverlays(new Rect(0, 0, 80, 24));
        IOverlayLayer dialogLayer = screen.Tree.Overlays.Get(DialogOverlayLayer.LayerId)!;
        Rect large = dialogLayer.Bounds;
        await Assert.That(large.Right <= 80 && large.Bottom <= 24).IsTrue();

        screen.Tree.Solve(40, 12);
        screen.SyncOverlays(new Rect(0, 0, 40, 12));
        Rect small = dialogLayer.Bounds;
        Rect sheet = screen.Tree.Overlays.Get(SheetOverlayLayer.LayerId)!.Bounds;
        await Assert.That(small.Right <= 40 && small.Bottom <= 12).IsTrue();
        await Assert.That(small.Width <= large.Width).IsTrue();
        await Assert.That(sheet.Right <= 40 && sheet.Bottom <= 12).IsTrue();

        screen.Sheet.Close();
        screen.SyncOverlays(new Rect(0, 0, 40, 12));
        var buffer = TestRender.Buffer(40, 12);
        screen.Tree.PaintAll(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Resize title");
        await Assert.That(art.TrimEnd('\n').Split('\n').All(line => line.Length <= 40)).IsTrue();
    }

    [Test]
    public async Task ClosingAllOverlays_RepaintsThePreOpenFrameBitexactly()
    {
        var screen = BuildScreen(60, 16);
        var viewport = new Rect(0, 0, 60, 16);
        var buffer = TestRender.Buffer(60, 16);
        screen.Tree.PaintAll(buffer);
        string before = TestRender.Art(buffer);

        screen.SetupChecklist.Show();
        screen.Dialog.ShowPrompt("T", "Body");
        screen.ImageViewer.Show(TinyImage(), null);
        screen.Markup.Sync(MarkupOverlayState.Open("/tmp/a.png", "a.png", 10, 10, 0));
        screen.Sheet.SetItems(new SheetFocusItem("a", "A"));
        screen.Sheet.Open();
        screen.FloatingTerminal.Attach();
        screen.Toasts.Show("note");
        screen.SyncOverlays(viewport);
        screen.Tree.PaintAll(buffer);
        await Assert.That(TestRender.Art(buffer)).IsNotEqualTo(before);

        screen.SetupChecklist.Hide();
        screen.Dialog.Dismiss();
        screen.ImageViewer.Hide();
        screen.Markup.Sync(MarkupOverlayState.Closed);
        screen.Sheet.Close();
        screen.FloatingTerminal.Detach();
        screen.Toasts.Clear();
        screen.SyncOverlays(viewport);
        screen.Tree.PaintAll(buffer);

        await Assert.That(TestRender.Art(buffer)).IsEqualTo(before);
    }

    [Test]
    public async Task ClosingOverlays_ReleasesOwnedFocus_AndStopsConsumingKeys()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show([new CommandItem("a", "A")]);
        _ = palette.HandleKey(Esc());
        await Assert.That(palette.HandleKey(KeyEvent.Char(new Rune('a')))).IsFalse();

        var picker = new FilePickerView();
        picker.Show([new FilePickerItem("a.cs")]);
        _ = picker.HandleKey(Esc());
        await Assert.That(picker.HandleKey(KeyEvent.Char(new Rune('a')))).IsFalse();

        var sheet = new SheetOverlay { Extent = 20 };
        sheet.SetItems(new SheetFocusItem("a", "A"), new SheetFocusItem("b", "B"));
        sheet.Open();
        await Assert.That(sheet.Focus.Current).IsNotNull();
        _ = sheet.HandleKey(Esc());
        await Assert.That(sheet.Focus.Current).IsNull();
        await Assert.That(sheet.Items.All(item => !item.IsFocused)).IsTrue();
        await Assert.That(sheet.HandleKey(KeyEvent.Char(new Rune('a')))).IsFalse();

        var terminal = new FloatingTerminalController();
        terminal.Attach();
        terminal.Detach();
        await Assert.That(terminal.FeedKey(EngineInput.KeyEvent.Char(new Rune('a')))).IsFalse();

        var dialog = new DialogOverlay();
        dialog.ShowAlert("Title", "Body");
        dialog.Dismiss();
        await Assert.That(dialog.HandleKey(KeyEvent.Char(new Rune('a')))).IsFalse();
    }
}
