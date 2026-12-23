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
    public static CellFallbackOptions Default { get; } = new();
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

        layer.Render(_scratch, effective, new Rect(0, 0, _scratch.Width, _scratch.Height), default);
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

    private static void RenderHalfBlock(Canvas source, ScreenBuffer destination, Rect clipped, bool trueColor, float intensity)
    {
        int cellPixelW = Math.Max(1, source.Width / clipped.Width);
        int cellPixelH = Math.Max(1, source.Height / (clipped.Height * 2));
        for (int cy = 0; cy < clipped.Height; cy++)
        {
            for (int cx = 0; cx < clipped.Width; cx++)
            {
                int sx = cx * cellPixelW;
                int syTop = cy * cellPixelH * 2;
                int syBottom = syTop + cellPixelH;
                (uint Top, int TopAlpha) top = Average(source, sx, syTop, cellPixelW, cellPixelH);
                (uint Bottom, int BottomAlpha) bottom = Average(source, sx, syBottom, cellPixelW, cellPixelH);
                bool topVisible = top.TopAlpha >= 128;
                bool bottomVisible = bottom.BottomAlpha >= 128;
                int destX = clipped.X + cx;
                int destY = clipped.Y + cy;
                if (topVisible && bottomVisible)
                {
                    WriteCell(destination, destX, destY, UpperHalf, Pack(top.Top, trueColor, intensity), Pack(bottom.Bottom, trueColor, intensity));
                }
                else if (topVisible)
                {
                    WriteCell(destination, destX, destY, UpperHalf, Pack(top.Top, trueColor, intensity), PackedColor.Default);
                }
                else if (bottomVisible)
                {
                    WriteCell(destination, destX, destY, LowerHalf, Pack(bottom.Bottom, trueColor, intensity), PackedColor.Default);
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
        // Braille dot order: (0,0)=1 (0,1)=2 (0,2)=4 (1,0)=8 (1,1)=16 (1,2)=32 (0,3)=64 (1,3)=128.
        int[] dotBits = [0x01, 0x08, 0x02, 0x10, 0x04, 0x20, 0x40, 0x80];
        for (int cy = 0; cy < clipped.Height; cy++)
        {
            for (int cx = 0; cx < clipped.Width; cx++)
            {
                int bits = 0;
                long rSum = 0, gSum = 0, bSum = 0;
                int lit = 0;
                for (int dotY = 0; dotY < 4; dotY++)
                {
                    for (int dotX = 0; dotX < 2; dotX++)
                    {
                        int sx = ((cx * 2) + dotX) * subW + (subW / 2);
                        int sy = ((cy * 4) + dotY) * subH + (subH / 2);
                        uint pixel = Sample(source, sx, sy);
                        if ((pixel >> 24) < 128)
                        {
                            continue;
                        }

                        uint scaled = Blend.ScaleRgb(pixel, intensity);
                        rSum += Blend.RedOf(scaled);
                        gSum += Blend.GreenOf(scaled);
                        bSum += Blend.BlueOf(scaled);
                        lit++;
                        if (Blend.Luminance(scaled) >= 128)
                        {
                            bits |= dotBits[(dotY * 2) + dotX];
                        }
                    }
                }

                int destX = clipped.X + cx;
                int destY = clipped.Y + cy;
                if (bits == 0 || lit == 0)
                {
                    WriteCell(destination, destX, destY, Space, PackedColor.Default, PackedColor.Default);
                    continue;
                }

                uint avg = Blend.Argb(0xFF, (byte)(rSum / lit), (byte)(gSum / lit), (byte)(bSum / lit));
                WriteCell(destination, destX, destY, new Rune(0x2800 + bits), Pack(avg, trueColor, 1f), PackedColor.Default);
            }
        }
    }

    private static (uint Rgb, int Alpha) Average(Canvas source, int x, int y, int width, int height)
    {
        long r = 0, g = 0, b = 0, a = 0;
        int samples = 0;
        for (int sy = 0; sy < 2; sy++)
        {
            for (int sx = 0; sx < 2; sx++)
            {
                int px = Math.Min(source.Width - 1, x + ((width * (2 * sx + 1)) / 4));
                int py = Math.Min(source.Height - 1, y + ((height * (2 * sy + 1)) / 4));
                uint pixel = Sample(source, Math.Max(0, px), Math.Max(0, py));
                r += Blend.RedOf(pixel);
                g += Blend.GreenOf(pixel);
                b += Blend.BlueOf(pixel);
                a += Blend.AlphaOf(pixel);
                samples++;
            }
        }

        uint avg = Blend.Argb(0xFF, (byte)(r / samples), (byte)(g / samples), (byte)(b / samples));
        return (avg, (int)(a / samples));
    }

    private static uint Sample(Canvas source, int x, int y)
    {
        int cx = Math.Clamp(x, 0, source.Width - 1);
        int cy = Math.Clamp(y, 0, source.Height - 1);
        return source.Pixels[(cy * source.Width) + cx];
    }

    private static PackedColor Pack(uint argb, bool trueColor, float intensity)
    {
        uint scaled = Blend.ScaleRgb(argb, intensity);
        if (trueColor)
        {
            return PackedColor.Rgb(Blend.RedOf(scaled), Blend.GreenOf(scaled), Blend.BlueOf(scaled));
        }

        int lum = Math.Clamp(Blend.Luminance(scaled) * 16 / 256, 0, 15);
        return PackedColor.Indexed((byte)lum);
    }

    private static void WriteCell(ScreenBuffer destination, int x, int y, Rune rune, PackedColor fg, PackedColor bg) =>
        destination.SetRune(x, y, rune, new CellStyle(fg, bg));
}

