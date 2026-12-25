using Harbor.Tui.CellForge.Capabilities;

namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Conversions between engine RGB colors and packed canvas ARGB.</summary>
public static class Palette
{
    /// <summary>Packs an engine RGB color as opaque ARGB.</summary>
    public static uint ArgbOf(RgbColor color) => Blend.Rgb(color.R, color.G, color.B);

    /// <summary>Packs an engine RGB color with an alpha channel.</summary>
    public static uint ArgbOf(RgbColor color, byte alpha) => Blend.Argb(alpha, color.R, color.G, color.B);

    /// <summary>Extracts the RGB channels of a packed ARGB pixel as an engine color.</summary>
    public static RgbColor RgbOf(uint argb) => new(Blend.RedOf(argb), Blend.GreenOf(argb), Blend.BlueOf(argb));
}
