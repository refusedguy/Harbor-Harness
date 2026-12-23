using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Repairs wide-rune lead and <see cref="Cell.WSkip"/> tail pairs after cell rewrites.</summary>
public static class WideCellGuard
{
    /// <summary>Repairs wide pairs on every row intersecting <paramref name="area"/>.</summary>
    public static void Repair(ScreenBuffer buffer, Rect area)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Rect clipped = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clipped.Width <= 0 || clipped.Height <= 0) return;
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            RepairRow(buffer, y, clipped.X, clipped.Right);
        }
    }

    /// <summary>Repairs wide pairs on one row. When <paramref name="left"/> and <paramref name="rightExclusive"/> are omitted the full row is scanned.</summary>
    public static void RepairRow(ScreenBuffer buffer, int y, int left = 0, int rightExclusive = -1)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if ((uint)y >= (uint)buffer.Rows) return;
        if (rightExclusive < 0) rightExclusive = buffer.Cols;
        int start = Math.Max(0, left - 1);
        int end = Math.Min(buffer.Cols, rightExclusive + 1);
        if (start >= end) return;

        int x = start;
        while (x < end)
        {
            ref Cell cell = ref buffer.At(x, y);
            if (cell.Width == Cell.Wide)
            {
                if (x + 1 >= buffer.Cols)
                {
                    cell = Cell.Blank;
                    x++;
                    continue;
                }

                ref Cell tail = ref buffer.At(x + 1, y);
                if (tail.Width != Cell.WSkip)
                {
                    tail = Cell.WideTail;
                }

                x += 2;
                continue;
            }

            if (cell.Width == Cell.WSkip)
            {
                bool hasLead = x > 0 && buffer.At(x - 1, y).Width == Cell.Wide;
                if (!hasLead)
                {
                    bool inside = x >= left && x < rightExclusive;
                    if (inside) cell = Cell.Blank;
                    else if (x == 0) cell = Cell.Blank;
                }
            }

            x++;
        }
    }
}
