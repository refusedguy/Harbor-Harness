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

    internal static Cell[] EnsureSnapshot(ScreenBuffer buffer, Rect clipped, ref Cell[]? snapshot)
    {
        int count = clipped.Width * clipped.Height;
        if (snapshot is null || snapshot.Length < count)
        {
            snapshot = new Cell[count];
        }

        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = (y - clipped.Y) * clipped.Width;
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                snapshot[row + (x - clipped.X)] = buffer.Get(x, y);
            }
        }

        return snapshot;
    }

    internal static void ApplyFromSnapshot(
        ScreenBuffer buffer,
        Rect clipped,
        CellFilter filter,
        Cell[] snapshot,
        float opacity)
    {
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = (y - clipped.Y) * clipped.Width;
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                Cell source = snapshot[row + (x - clipped.X)];
                if (!filter.Matches(in source, x, y, clipped)) continue;
                buffer.At(x, y) = CellFx.FadeCell(in source, opacity);
            }
        }

        WideCellGuard.Repair(buffer, clipped);
    }

    internal static void ApplyFgFromSnapshot(
        ScreenBuffer buffer,
        Rect clipped,
        CellFilter filter,
        Cell[] snapshot,
        PackedColor target,
        float t)
    {
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = (y - clipped.Y) * clipped.Width;
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                Cell source = snapshot[row + (x - clipped.X)];
                if (!filter.Matches(in source, x, y, clipped)) continue;
                buffer.At(x, y) = CellFx.FadeFgCell(in source, target, t);
            }
        }

        WideCellGuard.Repair(buffer, clipped);
    }
}
