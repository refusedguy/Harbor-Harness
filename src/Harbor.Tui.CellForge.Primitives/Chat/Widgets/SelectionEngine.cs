using System.Text;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Copy-on-select (killer features §P6.4): a left press anchors a rectangular
/// selection, drag extends it, release extracts the covered text — the host
/// hands it to <see cref="Osc52Clipboard"/>. Extraction skips wide-tail cells
/// (<see cref="Cell.WSkip"/>), trims per-row trailing whitespace and joins
/// rows with <c>'\n'</c>; a press that never became a drag selects nothing.
/// <see cref="Paint" /> marks the live region with <see cref="StyleAttr.Reverse" />
/// each frame — the next full repaint clears it (transient by design).
/// </summary>
public sealed class SelectionEngine
{
    /// <summary>Minimum pointer travel (cells) for a press/release to count as a drag.</summary>
    public const int MinimumDragCells = 2;

    /// <summary>Minimum extracted text length for a selection to be copied.</summary>
    public const int MinimumSelectionChars = 2;

    private (int X, int Y)? _anchor;
    private (int X, int Y)? _extent;
    private AutoScrollZones _autoScroll;

    /// <summary>Pure threshold predicate: a deliberate selection moves at least
    /// <see cref="MinimumDragCells"/> cells and extracts at least
    /// <see cref="MinimumSelectionChars"/> characters.</summary>
    public static bool IsDeliberateSelection(int anchorX, int anchorY, int extentX, int extentY, int textLength) =>
        textLength >= MinimumSelectionChars
        && Math.Max(Math.Abs(extentX - anchorX), Math.Abs(extentY - anchorY)) >= MinimumDragCells;

    /// <summary>True while a selection is being tracked (press seen, release pending).</summary>
    public bool IsActive => _anchor is not null;

    /// <summary>
    /// Enables edge auto-scroll for drags inside <paramref name="viewport"/>.
    /// Without this call drags use their raw coordinates (issue #2493).
    /// </summary>
    public void ConfigureAutoScroll(Harbor.Tui.CellForge.Rendering.Rect viewport, int lines) =>
        _autoScroll = new AutoScrollZones(viewport, lines);

    /// <summary>Disables edge auto-scroll; subsequent drags use raw coordinates.</summary>
    public void DisableAutoScroll() => _autoScroll = default;

    /// <summary>Left press starts a selection — true when claimed; other buttons pass through.</summary>
    public bool OnPress(int x, int y, MouseButton button)
    {
        if (button != MouseButton.Left)
        {
            return false;
        }

        _anchor = (x, y);
        _extent = (x, y);
        return true;
    }

    /// <summary>
    /// Drag extends the active selection; no-op otherwise. When the pointer
    /// sits in an edge band, the viewport is shifted by one row and the anchor
    /// follows the original cell up or down, so the visible region keeps
    /// growing while the pointer stays at the edge (issue #2493).
    /// </summary>
    public void OnDrag(int x, int y)
    {
        if (_anchor is not { } anchor)
        {
            return;
        }

        int shift = _autoScroll.ShiftFor(x, y);
        _anchor = (anchor.X, anchor.Y - shift);
        _extent = (x, y);
    }

    /// <summary>
    /// Release finalizes: returns the selected text, or null when the press
    /// never became a drag or the region holds no visible text. Resets state.
    /// Coordinates and the cell getter are clamped to the live buffer by the caller.
    /// </summary>
    public string? OnRelease(int x, int y, int cols, int rows, Func<int, int, Cell> cellAt) =>
        OnRelease(x, y, cols, rows, cellAt, requireDeliberateDrag: true);

    /// <summary>
    /// Release finalization with an explicit gesture contract. Keyboard copy
    /// mode selects a cursor cell, so a one-cell or one-character selection is
    /// deliberate even though a mouse click or micro-drag is not.
    /// </summary>
    public string? OnRelease(
        int x,
        int y,
        int cols,
        int rows,
        Func<int, int, Cell> cellAt,
        bool requireDeliberateDrag)
    {
        ArgumentNullException.ThrowIfNull(cellAt);
        if (_anchor is not { } anchor)
        {
            return null;
        }

        _anchor = null;
        _extent = null;

        int ax = Math.Clamp(anchor.X, 0, cols - 1);
        int ay = Math.Clamp(anchor.Y, 0, rows - 1);
        int ex = Math.Clamp(x, 0, cols - 1);
        int ey = Math.Clamp(y, 0, rows - 1);
        if (requireDeliberateDrag
            && Math.Max(Math.Abs(ex - ax), Math.Abs(ey - ay)) < MinimumDragCells)
        {
            return null; // plain click or micro-drag — never a deliberate selection
        }

        int x0 = Math.Min(ax, ex);
        int x1 = Math.Max(ax, ex);
        int y0 = Math.Min(ay, ey);
        int y1 = Math.Max(ay, ey);

        var sb = new StringBuilder((x1 - x0 + 1) * (y1 - y0 + 1));
        for (int row = y0; row <= y1; row++)
        {
            int rowStart = sb.Length;
            for (int col = x0; col <= x1; col++)
            {
                var cell = cellAt(col, row);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                sb.Append(char.ConvertFromUtf32(cell.Rune));
            }

            int end = sb.Length;
            while (end > rowStart && char.IsWhiteSpace(sb[end - 1]))
            {
                end--;
            }

            sb.Length = end;
            if (row < y1 && sb.Length > rowStart)
            {
                sb.Append('\n');
            }
        }

        if (requireDeliberateDrag && !IsDeliberateSelection(ax, ay, ex, ey, sb.Length))
        {
            return null;
        }

        return sb.ToString();
    }

    /// <summary>Normalized selection rectangle in [0..cols)×[0..rows), or null while inactive.</summary>
    public Rect? NormalizedRect(int cols, int rows)
    {
        if (_anchor is not { } anchor || _extent is not { } extent)
        {
            return null;
        }

        int ax = Math.Clamp(anchor.X, 0, cols - 1);
        int ay = Math.Clamp(anchor.Y, 0, rows - 1);
        int ex = Math.Clamp(extent.X, 0, cols - 1);
        int ey = Math.Clamp(extent.Y, 0, rows - 1);
        return new Rect(
            Math.Min(ax, ex),
            Math.Min(ay, ey),
            Math.Abs(ax - ex) + 1,
            Math.Abs(ay - ey) + 1);
    }

    /// <summary>Paints the Reverse attribute over the live selection region.</summary>
    public void Paint(ScreenBuffer buffer)
    {
        if (NormalizedRect(buffer.Cols, buffer.Rows) is not { } rect)
        {
            return;
        }

        for (int row = rect.Y; row < rect.Bottom; row++)
        {
            for (int col = rect.X; col < rect.Right; col++)
            {
                var cell = buffer.Get(col, row);
                // #1524: the cell's style is read ONCE into a local — reading it
                // three times rebuilt the same value three times.
                var cellStyle = cell.Style;
                var style = new CellStyle(cellStyle.Fg, cellStyle.Bg, cellStyle.Attrs | StyleAttr.Reverse);
                buffer.SetStyleAt(col, row, in style);
            }
        }
    }

    /// <summary>Drops the active selection without copying. Call on any state
    /// change (new message, provider switch, palette commit, click outside the
    /// feed) so a stale Reverse highlight never survives a frame.</summary>
    public void Clear()
    {
        _anchor = null;
        _extent = null;
    }
}
