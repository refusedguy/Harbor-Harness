using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Services;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     ADR-088 S10: the CellForge overlay adapters can run over the shared
///     HarborUiStore slices (detached fallback stays for standalone tests).
/// </summary>
public sealed class OverlayStoreAdapterTests
{
    [Test]
    public async Task ToastOverlay_StoreBacked_ReadsAndUpdatesSharedSlice()
    {
        HarborUiStore store = HarborUiStore.Create();
        var overlay = new ToastOverlay(store);
        overlay.Show("store backed", ToastKind.Success);

        await Assert.That(overlay.Count).IsEqualTo(1);
        await Assert.That(store.State.Toasts.Pending.Length).IsEqualTo(1);

        var buffer = TestRender.Buffer(40, 6);
        overlay.Paint(buffer, new Rect(0, 0, 40, 6));
        await Assert.That(store.State.Toasts.Active.Length).IsEqualTo(1);
        await Assert.That(overlay.Active.Count).IsEqualTo(1);

        Guid id = overlay.Active[0].Id;
        await Assert.That(overlay.Dismiss(id)).IsTrue();
        await Assert.That(store.State.Toasts.IsEmpty).IsTrue();
        await Assert.That(overlay.Dismiss(id)).IsFalse();
    }

    [Test]
    public async Task ContextBreakdownOverlay_StoreBacked_UsesSharedSlice()
    {
        HarborUiStore store = HarborUiStore.Create();
        var overlay = new ContextBreakdownOverlay(store);
        await Assert.That(overlay.Visible).IsFalse();

        overlay.Show(new ContextBreakdownData(ContextTokensUsed: 10, ContextWindow: 100));
        await Assert.That(overlay.Visible).IsTrue();
        await Assert.That(store.State.ContextBreakdown.Data.ContextTokensUsed).IsEqualTo(10);
        await Assert.That(overlay.Data.ContextWindow).IsEqualTo(100);

        overlay.Hide();
        await Assert.That(store.State.ContextBreakdown.Visible).IsFalse();
    }

    [Test]
    public async Task ImageViewerOverlay_StoreBacked_UsesSharedSlice()
    {
        HarborUiStore store = HarborUiStore.Create();
        var overlay = new ImageViewerOverlay(store);
        var block = new ImageBlock("shot.png", "image/png", 10, new byte[] { 1, 2, 3 });

        overlay.Show(block, null);
        await Assert.That(store.State.ImageViewer.IsOpen).IsTrue();
        await Assert.That(overlay.Zoom).IsEqualTo(100);

        overlay.ZoomIn();
        await Assert.That(store.State.ImageViewer.Zoom).IsEqualTo(125);
        overlay.ZoomOut();
        overlay.ZoomOut();
        await Assert.That(store.State.ImageViewer.Zoom).IsEqualTo(75);

        overlay.Hide();
        await Assert.That(store.State.ImageViewer.IsOpen).IsFalse();
        await Assert.That(store.State.ImageViewer.Zoom).IsEqualTo(100);
    }

    [Test]
    public async Task SetupChecklistOverlay_ControllerOwnsCompletionAndGate()
    {
        var overlay = new SetupChecklistOverlay();
        await Assert.That(overlay.Controller.GateArmed).IsFalse();
        overlay.Controller.ArmGate();
        overlay.Show();
        await Assert.That(overlay.Visible).IsTrue();

        await Assert.That(overlay.Controller.SetTask(Harbor.Ui.App.Projection.SetupTaskIds.ConfigFile, true)).IsTrue();
        await Assert.That(overlay.Model.CompletedCount).IsEqualTo(1);
        await Assert.That(overlay.Visible).IsTrue();

        overlay.Hide();
        await Assert.That(overlay.Controller.GateArmed).IsFalse();
        await Assert.That(overlay.Controller.SetTask(Harbor.Ui.App.Projection.SetupTaskIds.Workspace, true)).IsTrue();
        await Assert.That(overlay.Visible).IsFalse();
    }
}
