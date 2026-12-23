using Harbor.Tui.CellForge.Brand;

namespace Harbor.Tui.CellForge.Raster;

/// <summary>PNG output wrapper over the engine RGBA encoder.</summary>
public static class PngOutput
{
    /// <summary>Encodes the active canvas pixels as an RGBA PNG.</summary>
    public static byte[] Encode(Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        return MascotPngEncoder.EncodeArgb(canvas.Pixels, canvas.Width, canvas.Height);
    }

    /// <summary>Encodes packed ARGB pixels as an RGBA PNG.</summary>
    public static byte[] EncodeArgb(ReadOnlySpan<uint> argb, int width, int height) =>
        MascotPngEncoder.EncodeArgb(argb, width, height);
}
