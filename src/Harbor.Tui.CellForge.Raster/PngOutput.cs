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

    /// <summary>
    /// Encodes only when the canvas hash differs from <paramref name="lastHash"/>, updating it.
    /// Returns null when nothing changed, so steady frames never retransmit PNG bytes.
    /// </summary>
    public static byte[]? EncodeIfChanged(Canvas canvas, ref ulong lastHash)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ulong hash = canvas.ComputeHash();
        if (hash == lastHash)
        {
            return null;
        }

        lastHash = hash;
        return Encode(canvas);
    }
}
