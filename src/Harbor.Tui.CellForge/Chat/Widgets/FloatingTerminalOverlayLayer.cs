using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Seats the floating terminal pane (issue #1491) on the existing
///     <see cref="OverlayStack"/> z-plane and <c>OverlayLayerBase</c> skeleton.
///     Modal and opaque while attached: it occupies a floating box (not a
///     fullscreen takeover, unlike the diff/image viewers) and captures input.
///     <see cref="OnKey" /> forwards decoded keys to the controller's live
///     session for hosts that route through <see cref="OverlayStack.RouteKey" />;
///     the product REPL still reaches the same controller from its hand-written
///     cascade in <c>ReplInputLoop</c> so it can check the detach leader chord
///     first. No product code calls <see cref="OverlayStack.RouteKey" /> (#812/#858).
/// </summary>
public sealed class FloatingTerminalOverlayLayer : OverlayLayerBase<FloatingTerminalController>
{
    /// <summary>Stable layer id (push replaces by id, moving to top).</summary>
    public const string LayerId = "floating-terminal";

    private readonly FloatingTerminalPaneComponent _component = new();

    public FloatingTerminalOverlayLayer(FloatingTerminalController controller)
        : base(controller, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>Forwards a decoded key to the attached session; false while detached.</summary>
    public override bool OnKey(in KeyEvent key) => Overlay.FeedKey(key);

    /// <summary>The floating box is computed from the pushed viewport.</summary>
    protected override Rect ComputeBoundsCore(Rect viewport) => FloatingTerminalPanePainter.ComputeBox(viewport);

    /// <summary>Shown only while a live session is attached.</summary>
    protected override bool IsShownCore =>
        Overlay.IsAttached && Overlay.Session is { IsAlive: true };

    protected override void PaintCore(ScreenBuffer buffer, Rect box)
    {
        PanelChrome.PaintBorderBox(buffer, box, BoxStyle.RoundedPanel);
        FloatingTerminalSession session = Overlay.Session!;
        var props = new FloatingTerminalPaneProps(session, session.Revision, box.Height);
        _component.Layout(in props, box.Width).Paint(buffer, box);
    }
}

/// <summary>
///     Pure paint + geometry for the floating pane. Kept separate from the seat
///     so both are exercisable in a headless buffer test without a host.
/// </summary>
internal static class FloatingTerminalPanePainter
{
    internal const int MinWidth = 24;
    internal const int MinHeight = 7;

    /// <summary>
    ///     A centred floating box at ~75%×70% of the viewport, clamped to a
    ///     minimum. Oversized requests and tiny viewports yield an empty rect
    ///     so the layer hides rather than painting a clipped skeleton.
    /// </summary>
    internal static Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        int w = Math.Max(MinWidth, Math.Min(viewport.Width - 4, (viewport.Width * 3) / 4));
        int h = Math.Max(MinHeight, Math.Min(viewport.Height - 4, (viewport.Height * 7) / 10));
        int x = viewport.X + ((viewport.Width - w) / 2);
        int y = viewport.Y + ((viewport.Height - h) / 2);
        return new Rect(x, y, w, h);
    }
}
