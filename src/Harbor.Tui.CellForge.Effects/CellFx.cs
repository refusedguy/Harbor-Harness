using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

internal static class CellFx
{
    internal static PackedColor Blend(PackedColor from, PackedColor to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        if (t <= 0f) return from;
        if (t >= 1f) return to;
        if (!from.IsRgb && !to.IsRgb)
        {
            return t >= 0.5f ? to : from;
        }

        (byte fr, byte fg, byte fb) = from.IsRgb ? from.RgbChannels : ((byte)0, (byte)0, (byte)0);
        (byte tr, byte tg, byte tb) = to.IsRgb ? to.RgbChannels : ((byte)0, (byte)0, (byte)0);
        return PackedColor.Rgb(
            (byte)MathF.Round(fr + ((tr - fr) * t)),
            (byte)MathF.Round(fg + ((tg - fg) * t)),
            (byte)MathF.Round(fb + ((tb - fb) * t)));
    }

    internal static PackedColor Scale(PackedColor color, float alpha)
    {
        if (color.IsDefault) return color;
        if (alpha >= 1f) return color;
        if (alpha <= 0f) return PackedColor.Default;
        if (!color.IsRgb) return color;
        (byte r, byte g, byte b) = color.RgbChannels;
        return PackedColor.Rgb(
            (byte)MathF.Round(r * alpha),
            (byte)MathF.Round(g * alpha),
            (byte)MathF.Round(b * alpha));
    }

    internal static Cell FadeCell(in Cell cell, float alpha)
    {
        if (alpha >= 1f) return cell;
        if (alpha <= 0f) return Cell.Blank;
        return Cell.FromRaw(
            cell.Rune,
            Scale(PackedColor.FromRaw(cell.Fg), alpha).Value,
            Scale(PackedColor.FromRaw(cell.Bg), alpha).Value,
            cell.Flags,
            cell.Width);
    }

    internal static Cell FadeFgCell(in Cell cell, PackedColor target, float t)
    {
        if (t <= 0f) return cell;
        PackedColor fg = Blend(PackedColor.FromRaw(cell.Fg), target, t);
        return Cell.FromRaw(cell.Rune, fg.Value, cell.Bg, cell.Flags, cell.Width);
    }

    internal static Cell WithBg(in Cell cell, PackedColor bg) =>
        Cell.FromRaw(cell.Rune, cell.Fg, bg.Value, cell.Flags, cell.Width);
}
