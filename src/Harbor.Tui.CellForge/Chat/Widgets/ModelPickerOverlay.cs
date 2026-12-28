using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.ModelPicker;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Unified model picker: provider rail with live counts on the left, a flat
///     model table on the right, and a free-only toggle and search in the
///     header. The renderer-neutral state and controller live in
///     <see cref="Harbor.Ui.App.ModelPicker.ModelPickerController" />; this widget
///     only paints that state, hit-tests the painted regions and forwards keys.
/// </summary>
public sealed class ModelPickerOverlay
{
    /// <summary>Modal width floor; narrower terminals promote the picker to a full page.</summary>
    public const int MinModalWidth = 100;

    /// <summary>Maximum modal width.</summary>
    public const int MaxWidth = 124;

    /// <summary>Minimum viewport height for a centered modal.</summary>
    public const int MinModalHeight = 14;

    private const int Padding = 1;
    private static readonly string[] SpinnerFrames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    private readonly ModelPickerController _controller;
    private readonly ModelPickerComponent _component = new();
    private Rect _lastBox;
    private CellLayout<ModelPickerAction>? _lastLayout;
    private int _lastOriginX;
    private int _lastOriginY;

    /// <summary>Wrap a renderer-neutral model picker controller.</summary>
    public ModelPickerOverlay(ModelPickerController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>Current picker state from the shared store, owned by the controller.</summary>
    public ModelPickerUiState State => _controller.State;

    /// <summary>True while the picker is up.</summary>
    public bool Visible => State.IsOpen;

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Routes one key while the picker is visible; forwards to the controller.</summary>
    public bool HandleKey(in KeyEvent key) => _controller.HandleKey(key);

    /// <summary>Handles a left click inside the picker (free toggle, rail, or row).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible || !_lastBox.Contains(column, row))
        {
            return false;
        }

        if (_lastLayout is not null
            && _lastLayout.TryHit(column - _lastOriginX, row - _lastOriginY, out ModelPickerAction hit))
        {
            switch (hit.Kind)
            {
                case ModelPickerActionKind.FreeToggle:
                    _controller.ActivateFreeToggle();
                    break;
                case ModelPickerActionKind.Rail:
                    if (hit.Index >= 0 && hit.Index < State.RailCount)
                    {
                        _controller.ActivateRail(hit.Index);
                    }

                    break;
                case ModelPickerActionKind.Row:
                    _controller.ActivateRow(hit.Index);
                    break;
            }
        }

        return true;
    }

    /// <summary>Centered modal box, or the full viewport on narrow terminals.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        if (viewport.Width < MinModalWidth || viewport.Height < MinModalHeight)
        {
            return new Rect(viewport.X, viewport.Y, viewport.Width, viewport.Height);
        }

        int width = Math.Min(MaxWidth, Math.Max(40, viewport.Width - 4));
        int height = Math.Max(10, viewport.Height - 2);
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the picker centered in <paramref name="viewport" />.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Visible)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width < 8 || box.Height < 8 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);
        _lastBox = box;
        _lastLayout = null;

        int innerX = box.X + Padding + 1;
        int innerW = box.Width - (2 * (Padding + 1));
        if (innerW <= 0)
        {
            return;
        }

        int contentTop = box.Y + Padding;
        int footerY = box.Bottom - 2;
        int footerRuleY = box.Bottom - 3;
        if (footerRuleY <= contentTop)
        {
            return;
        }

        int railW = innerW >= 40 ? Math.Clamp(innerW / 4, 14, 22) : 0;
        int tableX = railW > 0 ? railW + 2 : 0;
        int tableW = Math.Max(0, innerW - tableX);
        if (tableW < 12)
        {
            return;
        }

        int railRows = Math.Max(0, footerY - 1 - (contentTop + 1));
        if (railW > 0 && railRows > 0 && _controller.State.RailCount > 0)
        {
            _controller.EnsureRailVisible(railRows);
        }

        int visibleRows = Math.Max(0, footerRuleY - (contentTop + 4));
        _controller.SetViewportRows(visibleRows);
        _controller.EnsureVisible();
        ModelPickerUiState state = _controller.State;
        string loadingFrame = state.Phase == ModelPickerPhase.Loading
            ? SpinnerFrames[(int)((Environment.TickCount64 / 120) % SpinnerFrames.Length)]
            : string.Empty;
        int layoutHeight = box.Height - 2;
        CellLayout<ModelPickerAction> layout = _component.Layout(
            new ModelPickerProps(state, layoutHeight, ShowHints, loadingFrame),
            innerW);
        layout.Paint(buffer, new Rect(innerX, contentTop, innerW, layoutHeight));

        if (state.VisibleCount > 0 && visibleRows > 0)
        {
            _ = Scrollbar.TryPaint(
                buffer,
                new Rect(innerX + tableX + tableW - 1, contentTop + 4, 1, visibleRows),
                state.VisibleCount,
                state.Offset,
                visibleRows);
        }

        _lastLayout = layout;
        _lastOriginX = innerX;
        _lastOriginY = contentTop;
    }
}

/// <summary>Seats <see cref="ModelPickerOverlay" /> on the overlay stack as a modal.</summary>
public sealed class ModelPickerOverlayLayer : OverlayLayerBase<ModelPickerOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "model-picker";

    /// <summary>Wraps a model picker.</summary>
    public ModelPickerOverlayLayer(ModelPickerOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
