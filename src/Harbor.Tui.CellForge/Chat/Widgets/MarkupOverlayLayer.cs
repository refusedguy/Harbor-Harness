using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Seats the screenshot-markup overlay (KILLER_FEATURES §2.7 Feature 14,
/// issue #400 slice 1/2) on the PRIM2a z-stack (<see cref="LayoutTree.Overlays" />).
/// Same contract as the other modal overlay layers: <see cref="Visible" /> gates
/// the paint (a hidden layer never enters the stack, so quiet frames stay
/// byte-identical), <see cref="IsModal" /> declares the key barrier, and
/// <see cref="OnKey" /> forwards decoded keys to
/// <see cref="MarkupOverlay.HandleKey" /> for hosts that route through
/// <see cref="OverlayStack.RouteKey" />. The product REPL still reaches the same
/// model directly from its hand-written cascade in
/// <c>ReplInputLoop.HandleKeyAsync</c> so it can dispatch the returned
/// <see cref="Harbor.Ui.Framework.State.AppMsg" />; no product code calls
/// <see cref="OverlayStack.RouteKey" /> (#858). Skeleton (viewport,
/// <see cref="Sync"/>, the <see cref="Paint"/> guard chain, flags) lives in
/// <see cref="OverlayLayerBase{TOverlay}" /> (#1537).
/// </summary>
public sealed class MarkupOverlayLayer : OverlayLayerBase<MarkupOverlay>
{
    /// <summary>Stable layer id (push replaces by id, moving to top).</summary>
    public const string LayerId = "markup";

    public MarkupOverlayLayer(MarkupOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <summary>Routes a decoded key to the markup model; true when it yields a store message.</summary>
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key) is not null;

    /// <summary>The fullscreen box is computed from the pushed viewport.</summary>
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    protected override bool IsShownCore => Overlay.Visible;

    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
