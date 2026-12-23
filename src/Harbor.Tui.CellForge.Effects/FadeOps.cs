using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

internal static class FadeOps
{
    internal static void Apply(ScreenBuffer buffer, Rect area, CellFilter filter, float opacity)
    {
        Rect clipped = Clip(buffer, area);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
                cell = CellFx.FadeCell(in cell, opacity);
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }

    internal static void ApplyFg(ScreenBuffer buffer, Rect area, CellFilter filter, PackedColor target, float t)
    {
        Rect clipped = Clip(buffer, area);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
                cell = CellFx.FadeFgCell(in cell, target, t);
            }
        }
    }

    internal static Rect Clip(ScreenBuffer buffer, Rect area) =>
        area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
}
