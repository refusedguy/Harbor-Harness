using System.Text;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;

namespace Harbor.Tui.CellForge.Raster;

/// <summary>Cell fallback rendering mode for terminals without a pixel protocol.</summary>
public enum CellFallbackMode : byte
{
    /// <summary>Truecolor half-block cells: one cell carries a top and a bottom pixel.</summary>
    HalfBlock = 0,

    /// <summary>Braille linework: 2x4 binary dots per cell, for thin lines and hatches.</summary>
    Braille = 1,
}

/// <summary>
/// Options for the cell fallback renderer. Target size comes from the destination
/// rect passed to the render call. Intensity 0 means the default of 1.
/// </summary>
public readonly record struct CellFallbackOptions(
    CellFallbackMode Mode = CellFallbackMode.HalfBlock,
    bool TrueColor = true,
    bool ReducedMotion = false,
    float Intensity = 1f)
{
    /// <summary>Default options: truecolor half-block, full intensity.</summary>
    public static CellFallbackOptions Default { get; } = new(CellFallbackMode.HalfBlock, TrueColor: true, ReducedMotion: false, Intensity: 1f);
}

/// <summary>
/// Upgraded non-Kitty fallback contract: a high-resolution raster is filtered
/// down into truecolor cells. Welcome uses <see cref="RenderScene"/> when no
/// pixel protocol is available, and <see cref="RenderMascot"/> serves the
/// workspace mascot panel. T2b deepens filtering, dithering and Sixel work
/// behind this same contract.
/// </summary>
public interface ICellFallbackRenderer
{
    /// <summary>Renders one welcome scene into cells inside <paramref name="area"/>.</summary>
    void RenderScene(
        IWelcomeSceneRenderer renderer,
        WelcomeSceneId id,
        WelcomeSceneFrame frame,
        ScreenBuffer destination,
        Rect area,
        CellFallbackOptions options);

    /// <summary>Renders the mascot layer into cells inside <paramref name="area"/>.</summary>
    void RenderMascot(
        MascotLayer layer,
        in MascotHiResScene scene,
        ScreenBuffer destination,
        Rect area,
        CellFallbackOptions options);

    /// <summary>Downsamples an existing canvas into cells inside <paramref name="area"/>.</summary>
    void RenderCanvas(Canvas source, ScreenBuffer destination, Rect area, CellFallbackOptions options);
}

/// <summary>
/// Half-block and Braille cell fallback over a reusable scratch canvas.
/// Steady-state rendering at a stable size allocates nothing in this adapter.
/// </summary>
public sealed class SceneCellAdapter : ICellFallbackRenderer
{
    private const int PixelsPerCellX = 8;
    private const int PixelsPerCellY = 16;

    private static readonly Rune UpperHalf = new('\u2580');
    private static readonly Rune LowerHalf = new('\u2584');
    private static readonly Rune Space = new(' ');

    private readonly Canvas _scratch = new(640, 384);

    internal Canvas ScratchForTests => _scratch;

    /// <inheritdoc />
    public void RenderScene(
        IWelcomeSceneRenderer renderer,
        WelcomeSceneId id,
        WelcomeSceneFrame frame,
        ScreenBuffer destination,
        Rect area,
        CellFallbackOptions options)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(destination);
        var clipped = ClipArea(destination, area);
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        PrepareScratch(clipped);
        _scratch.Clear(0);
        WelcomeSceneFrame effective = options.ReducedMotion ? frame with { ReducedMotion = true } : frame;
        renderer.Render(_scratch, id, effective);
        RenderCanvas(_scratch, destination, clipped, options);
    }

    /// <inheritdoc />
    public void RenderMascot(
        MascotLayer layer,
        in MascotHiResScene scene,
        ScreenBuffer destination,
        Rect area,
        CellFallbackOptions options)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(destination);
        var clipped = ClipArea(destination, area);
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        PrepareScratch(clipped);
        _scratch.Clear(0);
        MascotHiResScene effective = scene;
        if (options.ReducedMotion && !effective.ReducedMotion)
        {
            effective = effective with { ReducedMotion = true };
        }

        int destW = _scratch.Width;
        int destH = _scratch.Height;
        if (layer.Width > 0 && layer.Height > 0)
        {
            float scale = Math.Min((float)destW / layer.Width, (float)destH / layer.Height);
            destW = Math.Max(1, (int)MathF.Round(layer.Width * scale));
            destH = Math.Max(1, (int)MathF.Round(layer.Height * scale));
        }

        int destX = (_scratch.Width - destW) / 2;
        int destY = (_scratch.Height - destH) / 2;
        layer.Render(_scratch, effective, new Rect(destX, destY, destW, destH), default);
        RenderCanvas(_scratch, destination, clipped, options);
    }

    /// <inheritdoc />
    public void RenderCanvas(Canvas source, ScreenBuffer destination, Rect area, CellFallbackOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var clipped = ClipArea(destination, area);
        if (clipped.Width <= 0 || clipped.Height <= 0 || source.Width <= 0 || source.Height <= 0)
        {
            return;
        }

        float intensity = options.Intensity <= 0f ? 1f : Math.Clamp(options.Intensity, 0f, 1f);
        if (options.Mode == CellFallbackMode.Braille)
        {
            RenderBraille(source, destination, clipped, options.TrueColor, intensity);
        }
        else
        {
            RenderHalfBlock(source, destination, clipped, options.TrueColor, intensity);
        }
    }

    private void PrepareScratch(Rect clipped)
    {
        int width = Math.Clamp(clipped.Width * PixelsPerCellX, 1, Canvas.MaxWidth);
        int height = Math.Clamp(clipped.Height * PixelsPerCellY, 1, Canvas.MaxHeight);
        _scratch.Resize(width, height);
    }

    private static Rect ClipArea(ScreenBuffer destination, Rect area) =>
        area.Intersect(new Rect(0, 0, destination.Cols, destination.Rows));

    private static readonly ushort[] SrgbToLinear = BuildSrgbToLinear();
    private static readonly byte[] LinearToSrgb = BuildLinearToSrgb();
    private static readonly byte[] Bayer4 =
    [
        0, 8, 2, 10,
        12, 4, 14, 6,
        3, 11, 1, 9,
        15, 7, 13, 5,
    ];

    // Braille dot order: (0,0)=1 (0,1)=2 (0,2)=4 (1,0)=8 (1,1)=16 (1,2)=32 (0,3)=64 (1,3)=128.
    private static readonly int[] DotBits = [0x01, 0x08, 0x02, 0x10, 0x04, 0x20, 0x40, 0x80];

    private static void RenderHalfBlock(Canvas source, ScreenBuffer destination, Rect clipped, bool trueColor, float intensity)
    {
        int cellPixelW = Math.Max(1, source.Width / clipped.Width);
        int cellPixelH = Math.Max(1, source.Height / (clipped.Height * 2));
        for (int cy = 0; cy < clipped.Height; cy++)
        {
            int destY = clipped.Y + cy;
            for (int cx = 0; cx < clipped.Width; cx++)
            {
                int destX = clipped.X + cx;
                int sx = cx * cellPixelW;
                int syTop = cy * cellPixelH * 2;
                int syBottom = syTop + cellPixelH;
                (uint Rgb, int Alpha) top = AverageBlock(source, sx, syTop, cellPixelW, cellPixelH);
                (uint Rgb, int Alpha) bottom = AverageBlock(source, sx, syBottom, cellPixelW, cellPixelH);
                bool topVisible = Visible(top.Alpha, destX, destY * 2);
                bool bottomVisible = Visible(bottom.Alpha, destX, (destY * 2) + 1);
                if (topVisible && bottomVisible)
                {
                    WriteCell(
                        destination,
                        destX,
                        destY,
                        UpperHalf,
                        Pack(top.Rgb, trueColor, intensity, destX, destY * 2),
                        Pack(bottom.Rgb, trueColor, intensity, destX, (destY * 2) + 1));
                }
                else if (topVisible)
                {
                    WriteCell(
                        destination,
                        destX,
                        destY,
                        UpperHalf,
                        Pack(top.Rgb, trueColor, intensity, destX, destY * 2),
                        PackedColor.Default);
                }
                else if (bottomVisible)
                {
                    WriteCell(
                        destination,
                        destX,
                        destY,
                        LowerHalf,
                        Pack(bottom.Rgb, trueColor, intensity, destX, (destY * 2) + 1),
                        PackedColor.Default);
                }
                else
                {
                    WriteCell(destination, destX, destY, Space, PackedColor.Default, PackedColor.Default);
                }
            }
        }
    }

    private static void RenderBraille(Canvas source, ScreenBuffer destination, Rect clipped, bool trueColor, float intensity)
    {
        int subW = Math.Max(1, source.Width / (clipped.Width * 2));
        int subH = Math.Max(1, source.Height / (clipped.Height * 4));
        for (int cy = 0; cy < clipped.Height; cy++)
        {
            int destY = clipped.Y + cy;
            for (int cx = 0; cx < clipped.Width; cx++)
            {
                int destX = clipped.X + cx;
                int bits = 0;
                long rSum = 0, gSum = 0, bSum = 0, weightSum = 0;
                for (int dotY = 0; dotY < 4; dotY++)
                {
                    for (int dotX = 0; dotX < 2; dotX++)
                    {
                        int sx = ((cx * 2) + dotX) * subW;
                        int sy = ((cy * 4) + dotY) * subH;
                        (uint Rgb, int Alpha) dot = AverageBlock(source, sx, sy, subW, subH);
                        if (dot.Alpha <= 0)
                        {
                            continue;
                        }

                        float alpha = dot.Alpha / 255f;
                        float luma = Blend.Luminance(dot.Rgb) / 255f;
                        float coverage = alpha * luma;
                        float threshold = (Bayer4[(((destY * 4) + dotY) & 3) * 4 + (((destX * 2) + dotX) & 3)] + 0.5f) / 16f;
                        if (coverage < threshold)
                        {
                            continue;
                        }

                        bits |= DotBits[(dotY * 2) + dotX];
                        int weight = dot.Alpha;
                        rSum += Blend.RedOf(dot.Rgb) * weight;
                        gSum += Blend.GreenOf(dot.Rgb) * weight;
                        bSum += Blend.BlueOf(dot.Rgb) * weight;
                        weightSum += weight;
                    }
                }

                if (bits == 0 || weightSum <= 0)
                {
                    WriteCell(destination, destX, destY, Space, PackedColor.Default, PackedColor.Default);
                    continue;
                }

                uint avg = Blend.Argb(
                    0xFF,
                    (byte)(rSum / weightSum),
                    (byte)(gSum / weightSum),
                    (byte)(bSum / weightSum));
                WriteCell(
                    destination,
                    destX,
                    destY,
                    new Rune(0x2800 + bits),
                    Pack(avg, trueColor, intensity, destX, destY),
                    PackedColor.Default);
            }
        }
    }

    private static (uint Rgb, int Alpha) AverageBlock(Canvas source, int x, int y, int width, int height)
    {
        int x0 = Math.Clamp(x, 0, source.Width - 1);
        int y0 = Math.Clamp(y, 0, source.Height - 1);
        int x1 = Math.Min(source.Width, x0 + Math.Max(1, width));
        int y1 = Math.Min(source.Height, y0 + Math.Max(1, height));
        uint first = source.Pixels[(y0 * source.Width) + x0];
        bool uniform = true;
        long r = 0, g = 0, b = 0, a = 0;
        long linR = 0, linG = 0, linB = 0, linWeight = 0;
        int samples = 0;
        for (int py = y0; py < y1; py++)
        {
            int row = py * source.Width;
            for (int px = x0; px < x1; px++)
            {
                uint pixel = source.Pixels[row + px];
                if (pixel != first)
                {
                    uniform = false;
                }

                int alpha = Blend.AlphaOf(pixel);
                r += Blend.RedOf(pixel);
                g += Blend.GreenOf(pixel);
                b += Blend.BlueOf(pixel);
                a += alpha;
                if (alpha > 0)
                {
                    linR += SrgbToLinear[Blend.RedOf(pixel)] * (long)alpha;
                    linG += SrgbToLinear[Blend.GreenOf(pixel)] * (long)alpha;
                    linB += SrgbToLinear[Blend.BlueOf(pixel)] * (long)alpha;
                    linWeight += alpha;
                }

                samples++;
            }
        }

        if (samples == 0 || a <= 0)
        {
            return (0u, 0);
        }

        int avgAlpha = (int)(a / samples);
        if (uniform && Blend.AlphaOf(first) >= 128)
        {
            return (first & 0x00FF_FFFFu, avgAlpha);
        }

        if (linWeight <= 0)
        {
            return (Blend.Argb(0xFF, (byte)(r / samples), (byte)(g / samples), (byte)(b / samples)), avgAlpha);
        }

        int outR = LinearToSrgb[(int)Math.Clamp(linR / linWeight, 0, 4095)];
        int outG = LinearToSrgb[(int)Math.Clamp(linG / linWeight, 0, 4095)];
        int outB = LinearToSrgb[(int)Math.Clamp(linB / linWeight, 0, 4095)];
        return (Blend.Argb(0xFF, (byte)outR, (byte)outG, (byte)outB), avgAlpha);
    }

    private static bool Visible(int alpha, int qx, int qy)
    {
        float threshold = (Bayer4[((qy & 3) * 4) + (qx & 3)] + 0.5f) / 16f;
        return (alpha / 255f) >= threshold;
    }

    private static ushort[] BuildSrgbToLinear()
    {
        var lut = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            double normalized = i / 255.0;
            lut[i] = (ushort)Math.Round(4095.0 * Math.Pow(normalized, 2.2));
        }

        return lut;
    }

    private static byte[] BuildLinearToSrgb()
    {
        var lut = new byte[4096];
        for (int i = 0; i < 4096; i++)
        {
            double normalized = i / 4095.0;
            lut[i] = (byte)Math.Round(255.0 * Math.Pow(normalized, 1.0 / 2.2));
        }

        return lut;
    }

    private static uint Sample(Canvas source, int x, int y)
    {
        int cx = Math.Clamp(x, 0, source.Width - 1);
        int cy = Math.Clamp(y, 0, source.Height - 1);
        return source.Pixels[(cy * source.Width) + cx];
    }

    private static PackedColor Pack(uint argb, bool trueColor, float intensity, int qx, int qy)
    {
        uint scaled = Blend.ScaleRgb(argb, intensity);
        if (trueColor)
        {
            return PackedColor.Rgb(Blend.RedOf(scaled), Blend.GreenOf(scaled), Blend.BlueOf(scaled));
        }

        int lum = Math.Clamp(Blend.Luminance(scaled), 0, 255);
        float bayer = (Bayer4[((qy & 3) * 4) + (qx & 3)] + 0.5f) / 16f;
        int level = Math.Clamp((int)MathF.Round((lum / 255f * 23f) + (bayer - 0.5f)), 0, 23);
        return PackedColor.Indexed((byte)(232 + level));
    }

    private static void WriteCell(ScreenBuffer destination, int x, int y, Rune rune, PackedColor fg, PackedColor bg) =>
        destination.SetRune(x, y, rune, new CellStyle(fg, bg));
}

