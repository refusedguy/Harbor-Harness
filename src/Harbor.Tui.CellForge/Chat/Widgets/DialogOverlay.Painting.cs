using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Widgets;

public sealed partial class DialogOverlay
{
    private readonly DialogOverlayComponent _component = new();

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>
    /// Computes the centered modal box for <paramref name="viewport"/> (typically
    /// the full screen). Returns default when hidden or the viewport is too small.
    /// Single source of truth for <see cref="Paint"/> and the PRIM2c overlay-layer
    /// seating (<see cref="DialogOverlayLayer"/> reports this as its bounds).
    /// </summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (!Visible || viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 2));
        int contentRows = CountMessageRows(width) + ButtonRowHeight + (Padding * 2) + ControlRows();
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, contentRows + 2)));
        int x = viewport.X + (viewport.Width - width) / 2;
        int y = viewport.Y + (viewport.Height - height) / 2;
        return new Rect(x, y, width, height);
    }

    /// <summary>
    /// Paint the modal centered inside <paramref name="rect"/> (typically the
    /// full screen). No-op when hidden or the rect is too small.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        if (!Visible || rect.Width < MinWidth || rect.Height < MinHeight)
        {
            return;
        }
        if (rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        var box = ComputeBox(rect);
        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }
        OverlayBackdrop.DimOutside(buffer, rect, box);
        PanelChrome.PaintBorderBox(buffer, box);

        int innerW = box.Width - (Padding * 2);
        int innerH = box.Height - (Padding * 2);
        int controlRows = ControlRows();
        int messageRows = Math.Max(1, box.Height - (Padding * 2) - 2 - ButtonRowHeight - controlRows);
        int selectOffset = 0;
        if (_kind == DialogKind.Select && _select.Count > 0)
        {
            int controlTop = box.Y + Padding + 1 + messageRows;
            int selectAvailable = Math.Max(0, box.Bottom - ButtonRowHeight - 1 - controlTop);
            if (selectAvailable > 0)
            {
                _select.SyncViewport(selectAvailable);
                selectOffset = (int)_select.Viewport.Offset;
            }
        }

        var props = new DialogOverlayProps(State, box.Height, selectOffset);
        CellLayout<DialogOverlayAction> layout = _component.Layout(in props, innerW + 1);
        layout.Paint(buffer, new Rect(box.X + Padding, box.Y + Padding, innerW + 1, innerH));
    }

    /// <summary>
    /// Control-block height: prompt/editor/select/radio rows below the message.
    /// Alert/Confirm reserve none, so their boxes are unchanged by [PRIM4].
    /// </summary>
    private int ControlRows() => _kind switch
    {
        DialogKind.Prompt => 1,
        DialogKind.Select => Math.Min(_select.Count, MaxSelectRows),
        DialogKind.Radio => _radio.Count > 0 ? 1 : 0,
        DialogKind.Multiline => Math.Clamp(_editor.LineCount, 1, MaxMultilineRows),
        DialogKind.Approval => ApprovalControlRows(),
        _ => 0,
    };

    /// <summary>
    /// Control-block height of the [UX7] approval modal: diff section
    /// (file-path line when set + capped preview rows) + choice row +
    /// reason caption + capped reason rows.
    /// </summary>
    private int ApprovalControlRows()
    {
        int rows = 0;
        if (_approvalDiff.Count > 0)
        {
            rows += (_approvalFile.Length > 0 ? 1 : 0) + _approvalDiff.Count;
        }
        rows += 1;
        rows += 1;
        rows += Math.Clamp(_editor.LineCount, 1, MaxApprovalReasonRows);
        return rows;
    }

    private int CountMessageRows(int innerW)
    {
        if (innerW <= 0)
        {
            return 1;
        }
        return Math.Max(1, WrapText(_message, innerW).Length);
    }

    private static string[] WrapText(string text, int width) => PanelChrome.WrapOverlayText(text, width);
}
