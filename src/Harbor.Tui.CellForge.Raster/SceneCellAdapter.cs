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

    /// <summary>Quadrant blocks: 2x2 adaptive two-color subpixels per cell (sharper than half-block).</summary>
    Quadrant = 2,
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
    // Two sub-pixels per display quadrant (quadrant mode) keeps antialiasing
    // while cutting full-scene raster work fourfold versus 8x16.
    private const int PixelsPerCellX = 4;
    private const int PixelsPerCellY = 8;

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
        else if (options.Mode == CellFallbackMode.Quadrant)
        {
            RenderQuadrant(source, destination, clipped, options.TrueColor, intensity);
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
        if (_scratch.Width != width || _scratch.Height != height)
        {
            _scratch.Resize(width, height);
        }
    }

    private static Rect ClipArea(ScreenBuffer destination, Rect area) =>
        area.Intersect(new Rect(0, 0, destination.Cols, destination.Rows));

    // Half-block detail filter: only blocks with a strong linear channel span are
    // re-weighted; the center prior keeps edges aligned and saliency keeps small
    // high-contrast features (eyes, ink outlines, accents) from averaging away.
    // Blocks split by a strong luminance edge between border-touching regions
    // snap to the dominant side instead, so blending cannot turn a dark outline
    // and a bright mascot edge into a pale half-block fringe.
    private const int DetailContrastThreshold = 512;
    private const float DetailContrastGain = 32f;
    private const float DetailDistanceCap = 0.30f;
    private const float DetailCenterBias = 3f;
    private const int EdgeLumaContrastThreshold = 64;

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
                (uint Rgb, int Alpha) top = AverageBlock(source, sx, syTop, cellPixelW, cellPixelH, preserveDetail: true);
                (uint Rgb, int Alpha) bottom = AverageBlock(source, sx, syBottom, cellPixelW, cellPixelH, preserveDetail: true);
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

    private static readonly int[] QuadrantRunes =
    [
        0x20, 0x2598, 0x259D, 0x2580, 0x2596, 0x258C, 0x259E, 0x259B,
        0x2597, 0x259A, 0x2590, 0x259C, 0x2584, 0x2599, 0x259F, 0x2588,
    ];

    private static void RenderQuadrant(Canvas source, ScreenBuffer destination, Rect clipped, bool trueColor, float intensity)
    {
        int subW = Math.Max(1, source.Width / (clipped.Width * 2));
        int subH = Math.Max(1, source.Height / (clipped.Height * 2));
        Span<uint> colors = stackalloc uint[4];
        Span<int> alphas = stackalloc int[4];
        for (int cy = 0; cy < clipped.Height; cy++)
        {
            int destY = clipped.Y + cy;
            for (int cx = 0; cx < clipped.Width; cx++)
            {
                int destX = clipped.X + cx;
                int visibleCount = 0;
                for (int qy = 0; qy < 2; qy++)
                {
                    for (int qx = 0; qx < 2; qx++)
                    {
                        int index = (qy * 2) + qx;
                        (uint Rgb, int Alpha) sample = AverageBlock(
                            source,
                            ((cx * 2) + qx) * subW,
                            ((cy * 2) + qy) * subH,
                            subW,
                            subH);
                        alphas[index] = sample.Alpha;
                        colors[index] = sample.Rgb;
                        if (Visible(sample.Alpha, (destX * 2) + qx, (destY * 2) + qy))
                        {
                            visibleCount++;
                        }
                    }
                }

                if (visibleCount == 0)
                {
                    WriteCell(destination, destX, destY, Space, PackedColor.Default, PackedColor.Default);
                    continue;
                }

                // Farthest pair of quadrant colors becomes the fg/bg prototypes,
                // then each quadrant joins its nearer prototype. Two colors per
                // cell keep truecolor while doubling horizontal detail.
                int first = -1;
                int second = -1;
                long best = -1;
                for (int a = 0; a < 4; a++)
                {
                    for (int b = a + 1; b < 4; b++)
                    {
                        long dist = ColorDistance(colors[a], colors[b]);
                        if (dist > best)
                        {
                            best = dist;
                            first = a;
                            second = b;
                        }
                    }
                }

                if (first < 0 || second < 0 || best < 36)
                {
                    uint avg = AverageColors(colors, 0, 15);
                    WriteCell(destination, destX, destY, Space, PackedColor.Default,
                        Pack(avg, trueColor, intensity, destX, destY));
                    continue;
                }

                uint protoA = colors[first];
                uint protoB = colors[second];
                int maskA = 0;
                long ar = 0, ag = 0, ab = 0, aCount = 0;
                long br = 0, bg = 0, bb = 0, bCount = 0;
                for (int i = 0; i < 4; i++)
                {
                    if (!Visible(alphas[i], (destX * 2) + (i & 1), (destY * 2) + (i >> 1)))
                    {
                        continue;
                    }

                    if (ColorDistance(colors[i], protoA) <= ColorDistance(colors[i], protoB))
                    {
                        maskA |= 1 << i;
                        ar += Blend.RedOf(colors[i]);
                        ag += Blend.GreenOf(colors[i]);
                        ab += Blend.BlueOf(colors[i]);
                        aCount++;
                    }
                    else
                    {
                        br += Blend.RedOf(colors[i]);
                        bg += Blend.GreenOf(colors[i]);
                        bb += Blend.BlueOf(colors[i]);
                        bCount++;
                    }
                }

                if (maskA == 0 || maskA == 15 || aCount == 0 || bCount == 0)
                {
                    uint avg = AverageColors(colors, 0, 15);
                    WriteCell(destination, destX, destY, Space, PackedColor.Default,
                        Pack(avg, trueColor, intensity, destX, destY));
                    continue;
                }

                uint fgArgb = Blend.Argb(0xFF, (byte)(ar / aCount), (byte)(ag / aCount), (byte)(ab / aCount));
                uint bgArgb = Blend.Argb(0xFF, (byte)(br / bCount), (byte)(bg / bCount), (byte)(bb / bCount));
                var glyph = new Rune(QuadrantRunes[maskA]);
                int qx0 = destX * 2;
                int qy0 = destY * 2;
                WriteCell(
                    destination,
                    destX,
                    destY,
                    glyph,
                    Pack(fgArgb, trueColor, intensity, qx0, qy0),
                    Pack(bgArgb, trueColor, intensity, qx0, qy0 + 1));
            }
        }
    }

    private static long ColorDistance(uint a, uint b)
    {
        long dr = Blend.RedOf(a) - Blend.RedOf(b);
        long dg = Blend.GreenOf(a) - Blend.GreenOf(b);
        long db = Blend.BlueOf(a) - Blend.BlueOf(b);
        return (dr * dr) + (dg * dg) + (db * db);
    }

    private static uint AverageColors(ReadOnlySpan<uint> colors, int start, int end)
    {
        long r = 0, g = 0, b = 0;
        int count = 0;
        for (int i = start; i < end && i < colors.Length; i++)
        {
            if (colors[i] == 0)
            {
                continue;
            }

            r += Blend.RedOf(colors[i]);
            g += Blend.GreenOf(colors[i]);
            b += Blend.BlueOf(colors[i]);
            count++;
        }

        if (count == 0)
        {
            return 0;
        }

        return Blend.Argb(0xFF, (byte)(r / count), (byte)(g / count), (byte)(b / count));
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

    private static (uint Rgb, int Alpha) AverageBlock(Canvas source, int x, int y, int width, int height, bool preserveDetail = false)
    {
        int sourceWidth = source.Width;
        int x0 = Math.Clamp(x, 0, sourceWidth - 1);
        int y0 = Math.Clamp(y, 0, source.Height - 1);
        int x1 = Math.Min(sourceWidth, x0 + Math.Max(1, width));
        int y1 = Math.Min(source.Height, y0 + Math.Max(1, height));
        Span<uint> pixels = source.Pixels;
        uint first = pixels[(y0 * sourceWidth) + x0];
        bool uniform = true;
        for (int py = y0; py < y1 && uniform; py++)
        {
            int row = py * sourceWidth;
            for (int px = x0; px < x1; px++)
            {
                if (pixels[row + px] != first)
                {
                    uniform = false;
                    break;
                }
            }
        }

        if (uniform)
        {
            int alpha = (int)(first >> 24);
            if (alpha == 0)
            {
                return (0u, 0);
            }

            uint rgb = first & 0x00FF_FFFFu;
            if (alpha >= 128)
            {
                return (rgb, alpha);
            }

            int ur = LinearToSrgb[SrgbToLinear[(int)((first >> 16) & 0xFFu)]];
            int ug = LinearToSrgb[SrgbToLinear[(int)((first >> 8) & 0xFFu)]];
            int ub = LinearToSrgb[SrgbToLinear[(int)(first & 0xFFu)]];
            return (Blend.Argb(0xFF, (byte)ur, (byte)ug, (byte)ub), alpha);
        }

        long r = 0, g = 0, b = 0, a = 0;
        long linR = 0, linG = 0, linB = 0, linWeight = 0;
        int minR = int.MaxValue, maxR = int.MinValue;
        int minG = int.MaxValue, maxG = int.MinValue;
        int minB = int.MaxValue, maxB = int.MinValue;
        int samples = 0;
        for (int py = y0; py < y1; py++)
        {
            int row = py * sourceWidth;
            for (int px = x0; px < x1; px++)
            {
                uint pixel = pixels[row + px];
                int alpha = (int)(pixel >> 24);
                int red = (int)((pixel >> 16) & 0xFFu);
                int green = (int)((pixel >> 8) & 0xFFu);
                int blue = (int)(pixel & 0xFFu);
                r += red;
                g += green;
                b += blue;
                a += alpha;
                if (alpha > 0)
                {
                    int lr = SrgbToLinear[red];
                    int lg = SrgbToLinear[green];
                    int lb = SrgbToLinear[blue];
                    linR += lr * (long)alpha;
                    linG += lg * (long)alpha;
                    linB += lb * (long)alpha;
                    linWeight += alpha;
                    if (preserveDetail)
                    {
                        if (lr < minR) minR = lr;
                        if (lr > maxR) maxR = lr;
                        if (lg < minG) minG = lg;
                        if (lg > maxG) maxG = lg;
                        if (lb < minB) minB = lb;
                        if (lb > maxB) maxB = lb;
                    }
                }

                samples++;
            }
        }

        if (samples == 0 || a <= 0)
        {
            return (0u, 0);
        }

        int avgAlpha = (int)(a / samples);
        if (linWeight <= 0)
        {
            return (Blend.Argb(0xFF, (byte)(r / samples), (byte)(g / samples), (byte)(b / samples)), avgAlpha);
        }

        if (preserveDetail
            && Math.Max(maxR - minR, Math.Max(maxG - minG, maxB - minB)) > DetailContrastThreshold)
        {
            double meanR = linR / (double)linWeight;
            double meanG = linG / (double)linWeight;
            double meanB = linB / (double)linWeight;
            double centerX = x0 + ((x1 - x0) * 0.5);
            double centerY = y0 + ((y1 - y0) * 0.5);
            double halfW = Math.Max(1.0, (x1 - x0) * 0.5);
            double halfH = Math.Max(1.0, (y1 - y0) * 0.5);
            double meanLuma = (meanR * 299.0) + (meanG * 587.0) + (meanB * 114.0);
            double sumR = 0, sumG = 0, sumB = 0, sumWeight = 0;
            long brightR = 0, brightG = 0, brightB = 0, brightWeight = 0;
            long darkR = 0, darkG = 0, darkB = 0, darkWeight = 0;
            int brightCount = 0, darkCount = 0;
            bool brightOnEdge = false, darkOnEdge = false;
            int minLuma = 255, maxLuma = 0;
            for (int py = y0; py < y1; py++)
            {
                int row = py * source.Width;
                for (int px = x0; px < x1; px++)
                {
                    uint pixel = source.Pixels[row + px];
                    int alpha = Blend.AlphaOf(pixel);
                    if (alpha <= 0)
                    {
                        continue;
                    }

                    int red = Blend.RedOf(pixel);
                    int green = Blend.GreenOf(pixel);
                    int blue = Blend.BlueOf(pixel);
                    int luma = ((red * 299) + (green * 587) + (blue * 114)) / 1000;
                    if (luma < minLuma) minLuma = luma;
                    if (luma > maxLuma) maxLuma = luma;

                    int lr = SrgbToLinear[red];
                    int lg = SrgbToLinear[green];
                    int lb = SrgbToLinear[blue];
                    double dr = (lr - meanR) * (1.0 / 4095.0);
                    double dg = (lg - meanG) * (1.0 / 4095.0);
                    double db = (lb - meanB) * (1.0 / 4095.0);
                    double d2 = ((dr * dr) + (dg * dg) + (db * db)) / 3.0;
                    if (d2 > DetailDistanceCap)
                    {
                        d2 = DetailDistanceCap;
                    }

                    double detail = 1.0 + (DetailContrastGain * d2);
                    double nx = ((px + 0.5) - centerX) / halfW;
                    double ny = ((py + 0.5) - centerY) / halfH;
                    double center = 1.0 / (1.0 + (DetailCenterBias * ((nx * nx) + (ny * ny))));
                    double weight = center * detail * alpha;
                    sumR += lr * weight;
                    sumG += lg * weight;
                    sumB += lb * weight;
                    sumWeight += weight;

                    bool onEdge = px == x0 || py == y0 || px == x1 - 1 || py == y1 - 1;
                    long pixelLuma = (lr * 299L) + (lg * 587L) + (lb * 114L);
                    if (pixelLuma >= meanLuma)
                    {
                        brightCount++;
                        brightR += lr * (long)alpha;
                        brightG += lg * (long)alpha;
                        brightB += lb * (long)alpha;
                        brightWeight += alpha;
                        if (onEdge) brightOnEdge = true;
                    }
                    else
                    {
                        darkCount++;
                        darkR += lr * (long)alpha;
                        darkG += lg * (long)alpha;
                        darkB += lb * (long)alpha;
                        darkWeight += alpha;
                        if (onEdge) darkOnEdge = true;
                    }
                }
            }

            if (brightOnEdge
                && darkOnEdge
                && (maxLuma - minLuma) >= EdgeLumaContrastThreshold
                && brightWeight > 0
                && darkWeight > 0)
            {
                bool pickBright = brightCount > darkCount;
                if (brightCount == darkCount)
                {
                    long brightLuma = (brightR * 299L) + (brightG * 587L) + (brightB * 114L);
                    long darkLuma = (darkR * 299L) + (darkG * 587L) + (darkB * 114L);
                    pickBright = (brightLuma * darkWeight) <= (darkLuma * brightWeight);
                }

                long clusterR = pickBright ? brightR : darkR;
                long clusterG = pickBright ? brightG : darkG;
                long clusterB = pickBright ? brightB : darkB;
                double clusterWeight = pickBright ? brightWeight : darkWeight;
                int edgeR = LinearToSrgb[(int)Math.Clamp(Math.Round(clusterR / (double)clusterWeight), 0, 4095)];
                int edgeG = LinearToSrgb[(int)Math.Clamp(Math.Round(clusterG / (double)clusterWeight), 0, 4095)];
                int edgeB = LinearToSrgb[(int)Math.Clamp(Math.Round(clusterB / (double)clusterWeight), 0, 4095)];
                return (Blend.Argb(0xFF, (byte)edgeR, (byte)edgeG, (byte)edgeB), avgAlpha);
            }

            if (sumWeight > 0)
            {
                int outR = LinearToSrgb[(int)Math.Clamp(Math.Round(sumR / sumWeight), 0, 4095)];
                int outG = LinearToSrgb[(int)Math.Clamp(Math.Round(sumG / sumWeight), 0, 4095)];
                int outB = LinearToSrgb[(int)Math.Clamp(Math.Round(sumB / sumWeight), 0, 4095)];
                return (Blend.Argb(0xFF, (byte)outR, (byte)outG, (byte)outB), avgAlpha);
            }
        }

        int avgR = LinearToSrgb[(int)Math.Clamp(linR / linWeight, 0, 4095)];
        int avgG = LinearToSrgb[(int)Math.Clamp(linG / linWeight, 0, 4095)];
        int avgB = LinearToSrgb[(int)Math.Clamp(linB / linWeight, 0, 4095)];
        return (Blend.Argb(0xFF, (byte)avgR, (byte)avgG, (byte)avgB), avgAlpha);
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
        uint scaled = intensity == 1f ? argb : Blend.ScaleRgb(argb, intensity);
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

