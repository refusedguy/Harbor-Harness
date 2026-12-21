using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Modal overlay seat for the <c>@</c> file picker.</summary>
public sealed class FilePickerOverlayLayer : OverlayLayerBase<FilePickerView>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "file-picker";

    /// <summary>Wraps a file picker view.</summary>
    public FilePickerOverlayLayer(FilePickerView overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport)
    {
        if (viewport.Width < 24 || viewport.Height < 6)
        {
            return default;
        }

        int width = Math.Min(84, Math.Max(24, viewport.Width - 4));
        int height = Math.Min(24, Math.Max(6, viewport.Height - 2));
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, box);

}
