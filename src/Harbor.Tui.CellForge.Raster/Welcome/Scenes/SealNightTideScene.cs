using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Packed ARGB palette roles for the Seal of the Night Tide root.</summary>
public readonly record struct SealNightTidePalette(
    uint SkyTop,
    uint SkyBand2,
    uint SkyBand3,
    uint SkyBand4,
    uint SkyBand5,
    uint SkyHorizon,
    uint HorizonStrip,
    uint HarborSilhouette,
    uint SeaDeep,
    uint SeaSurface,
    uint Moon,
    uint MoonCrater,
    uint MoonHalo,
    uint WaveOuter,
    uint WaveInner,
    uint WaveRim,
    uint Foam,
    uint FoamShade,
    uint LanternFrame,
    uint LanternGlassTop,
    uint LanternGlassMid,
    uint LanternGlassBottom,
    uint LanternCore,
    uint LanternHalo,
    uint SealMid,
    uint SealShade,
    uint HarnessAmber,
    uint StackCalm)
{
    /// <summary>Night-tide palette sampled from the approved clean root.</summary>
    public static SealNightTidePalette Default => new(
        0xFF061020u, 0xFF09182Du, 0xFF0D213Bu, 0xFF112B47u, 0xFF173955u, 0xFF214B63u,
        0xFF0A1B2Cu, 0xFF071522u, 0xFF07182Au, 0xFF0A2136u,
        0xFFF1E7C9u, 0xFFCFC8ABu, 0xFF8DBFC4u,
        0xFF123A52u, 0xFF0B263Bu, 0xFF7FC2C8u, 0xFFE4E6D2u, 0xFF91CDD0u,
        0xFF132833u, 0xFFFFE8A8u, 0xFFF4B348u, 0xFFBC6A22u, 0xFFFFF5D0u, 0xFFDFA03Eu,
        0xFF658A9Au, 0xFF2B4E62u, 0xFFD88F32u, 0xFF07182Au);
}

/// <summary>Animated root layers a host may drive independently of the static paint.</summary>
public enum SealNightTideAnimatedLayer : byte
{
    /// <summary>Amber lantern flicker and halo.</summary>
    Lantern = 0,

    /// <summary>Rising wave bob shared by the wave, lantern arm and mascot.</summary>
    Wave = 1,

    /// <summary>Crest spray cycle.</summary>
    Spray = 2,

    /// <summary>Moon halo breathing.</summary>
    MoonHalo = 3,
}

/// <summary>Timing metadata for one animated layer.</summary>
public readonly record struct SealNightTideLayerMotion(
    string Name,
    SealNightTideAnimatedLayer Layer,
    int PeriodMs,
    bool ReducedMotionStatic);

/// <summary>
/// Clean hi-bit painterly night harbor, mirrored: the Harbor Seal rides a rising
/// wave on the left holding an amber lantern under a top-left moon, with calm
/// dark water and reflections across the lower center and right. The root bakes
/// in no text, logo, input, glitch, CRT or tear effects. Keep-out rectangles use
/// reference terminal cells (150 by 40); the centered stack zone is columns
/// 54-95, rows 26-34, kept flat dark water so the card and caret stay readable.
/// </summary>
public sealed class SealNightTideScene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Reference terminal width the cell keep-outs are authored against.</summary>
    public const int ReferenceCols = 150;

    /// <summary>Reference terminal height the cell keep-outs are authored against.</summary>
    public const int ReferenceRows = 40;

    /// <summary>Catalog palette role for this scene.</summary>
    public const string PaletteRole = "tide-teal";

    /// <summary>This scene supports the particle layer (stars and crest spray).</summary>
    public const bool SupportsParticles = true;

    /// <summary>This scene supports the water layer (sparkles and reflections).</summary>
    public const bool SupportsWater = true;

    /// <summary>Centered input stack zone: columns 54-95, rows 26-34.</summary>
    public static readonly Rect StackCellRect = new(54, 26, 42, 9);

    /// <summary>Centered logo zone above the stack.</summary>
    public static readonly Rect LogoCellRect = new(60, 21, 30, 4);

    /// <summary>Model, mode and hints line below the stack.</summary>
    public static readonly Rect HintsCellRect = new(54, 35, 42, 2);

    /// <summary>Mascot placement zone on the left wave, clear of the stack.</summary>
    public static readonly Rect MascotCellRect = new(4, 13, 40, 13);

    private static readonly Rect[] KeepOutArray = [StackCellRect, LogoCellRect, HintsCellRect];
    private static readonly IReadOnlyList<Rect> KeepOuts = Array.AsReadOnly(KeepOutArray);

    private static readonly string[] RoleArray =
    [
        "tide-teal", "sky-top", "sky-band-horizon", "sea-deep", "sea-surface",
        "moon", "moon-halo", "wave-face", "wave-rim", "foam",
        "lantern-amber", "lantern-core", "harbor-silhouette",
        "seal-mid", "harness-amber", "stack-calm",
    ];
    private static readonly IReadOnlyList<string> Roles = Array.AsReadOnly(RoleArray);

    private static readonly SealNightTideLayerMotion[] MotionArray =
    [
        new("lantern", SealNightTideAnimatedLayer.Lantern, 1100, true),
        new("wave", SealNightTideAnimatedLayer.Wave, 2800, true),
        new("spray", SealNightTideAnimatedLayer.Spray, 2400, true),
        new("moon-halo", SealNightTideAnimatedLayer.MoonHalo, 7000, true),
    ];
    private static readonly IReadOnlyList<SealNightTideLayerMotion> Motions = Array.AsReadOnly(MotionArray);

    private readonly MascotLayer _mascot = new();
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(new Rect(2, 11, 44, 17), cols, rows);

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.SealNightTide;

    /// <inheritdoc />
    public string Label => "Seal of the Night Tide";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => KeepOuts;

    /// <summary>Palette role names this scene paints with.</summary>
    public IReadOnlyList<string> PaletteRoles => Roles;

    /// <summary>Animated layer timing metadata; every layer is static under reduced motion.</summary>
    public IReadOnlyList<SealNightTideLayerMotion> AnimatedLayers => Motions;

    /// <summary>Root palette for this scene.</summary>
    public static SealNightTidePalette Palette => SealNightTidePalette.Default;

    /// <summary>Lantern output multiplier (0.84 to 1); steady 1 under reduced motion.</summary>
    public float LanternGlow(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 1f;
        }

        float t = frame.TimeMs / 1000f;
        float v = 0.92f + (0.05f * MathF.Sin(t * 6.0f)) + (0.03f * MathF.Sin((t * 11.0f) + 1.7f));
        return Math.Clamp(v, 0.84f, 1f);
    }

    /// <summary>Wave bob as a fraction of canvas height; zero under reduced motion.</summary>
    public float WaveBob(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        float t = frame.TimeMs / 1000f;
        return 0.006f * MathF.Sin(t * (MathF.PI * 2f / 2.8f));
    }

    /// <summary>Moon halo radius scale; steady 1 under reduced motion.</summary>
    public float MoonHaloScale(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 1f;
        }

        float t = frame.TimeMs / 1000f;
        return 1f + (0.04f * MathF.Sin(t * (MathF.PI * 2f / 7f)));
    }

    /// <summary>Crest spray cycle position in 0..1; zero under reduced motion.</summary>
    public float SprayPhase(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        long ms = ((frame.TimeMs % 2400) + 2400) % 2400;
        return ms / 2400f;
    }

    /// <summary>Mascot destination in canvas pixels for the given canvas size.</summary>
    public static Rect GetMascotPixelRect(int pixelWidth, int pixelHeight, float bobFraction = 0f)
    {
        int x = X(pixelWidth, 0.055f);
        int y = Y(pixelHeight, 0.405f) + (int)MathF.Round(bobFraction * pixelHeight * 0.35f);
        int width = Math.Max(16, X(pixelWidth, 0.290f));
        int height = Math.Max(16, Y(pixelHeight, 0.270f));
        return new Rect(x, y, width, height);
    }

    /// <summary>Stack keep-out mapped into canvas pixels.</summary>
    public static Rect GetStackPixelRect(int pixelWidth, int pixelHeight) =>
        CellToPixel(StackCellRect, pixelWidth, pixelHeight);

    /// <summary>Every cell keep-out mapped into canvas pixels for the given size.</summary>
    public IReadOnlyList<Rect> GetPixelKeepOuts(int pixelWidth, int pixelHeight) =>
        new Rect[]
        {
            CellToPixel(StackCellRect, pixelWidth, pixelHeight),
            CellToPixel(LogoCellRect, pixelWidth, pixelHeight),
            CellToPixel(HintsCellRect, pixelWidth, pixelHeight),
        };

    private static readonly ShapePoint[] WaveOuterPoints =
    [
        new ShapePoint(0f, 1f), new ShapePoint(0.010f, 0.880f), new ShapePoint(0.045f, 0.815f),
        new ShapePoint(0.105f, 0.765f), new ShapePoint(0.175f, 0.725f), new ShapePoint(0.240f, 0.695f),
        new ShapePoint(0.285f, 0.660f), new ShapePoint(0.325f, 0.630f), new ShapePoint(0.370f, 0.585f),
        new ShapePoint(0.420f, 0.520f), new ShapePoint(0.460f, 0.455f), new ShapePoint(0.479f, 0.393f),
        new ShapePoint(0.460f, 0.445f), new ShapePoint(0.445f, 0.495f), new ShapePoint(0.420f, 0.550f),
        new ShapePoint(0.395f, 0.600f), new ShapePoint(0.352f, 0.640f), new ShapePoint(0.322f, 0.675f),
        new ShapePoint(0.285f, 0.730f), new ShapePoint(0.255f, 0.815f), new ShapePoint(0.238f, 0.915f),
        new ShapePoint(0.232f, 1f),
    ];

    private static readonly ShapePoint[] WaveInnerPoints =
    [
        new ShapePoint(0f, 1f), new ShapePoint(0.030f, 0.890f), new ShapePoint(0.100f, 0.820f),
        new ShapePoint(0.180f, 0.770f), new ShapePoint(0.250f, 0.720f), new ShapePoint(0.300f, 0.675f),
        new ShapePoint(0.335f, 0.625f), new ShapePoint(0.348f, 0.595f), new ShapePoint(0.335f, 0.640f),
        new ShapePoint(0.300f, 0.700f), new ShapePoint(0.260f, 0.780f), new ShapePoint(0.238f, 0.890f),
        new ShapePoint(0.228f, 1f),
    ];

    private static readonly ShapePoint[] CrestPoints =
    [
        new ShapePoint(0.240f, 0.695f), new ShapePoint(0.285f, 0.660f), new ShapePoint(0.325f, 0.630f),
        new ShapePoint(0.370f, 0.585f), new ShapePoint(0.420f, 0.520f), new ShapePoint(0.460f, 0.455f),
        new ShapePoint(0.479f, 0.393f),
    ];

    private static readonly (float X, float Y, float W, uint Color)[] WaveMarks =
    [
        (0.095f, 0.860f, 0.040f, 0xE62E6C84u),
        (0.155f, 0.815f, 0.046f, 0xE62E6C84u),
        (0.070f, 0.930f, 0.048f, 0xE61C4A64u),
        (0.200f, 0.780f, 0.032f, 0xE67FC2C8u),
        (0.280f, 0.770f, 0.030f, 0xE61C4A64u),
        (0.230f, 0.930f, 0.040f, 0xE621546Eu),
    ];

    private static readonly (float X, float Y, float R)[] FoamPoints =
    [
        (0.479f, 0.393f, 0.0067f),
        (0.466f, 0.417f, 0.0054f),
        (0.447f, 0.461f, 0.0054f),
        (0.429f, 0.495f, 0.0040f),
        (0.277f, 0.641f, 0.0054f),
        (0.241f, 0.684f, 0.0040f),
        (0.203f, 0.714f, 0.0040f),
    ];

    private static readonly (float X, float Y)[] SprayPoints =
    [
        (0.462f, 0.442f),
        (0.478f, 0.408f),
        (0.490f, 0.372f),
        (0.445f, 0.478f),
        (0.425f, 0.512f),
    ];

    private static readonly (float X, float W, float Top)[] HarborBlocks =
    [
        (0.562f, 0.070f, 0.616f),
        (0.643f, 0.040f, 0.600f),
        (0.696f, 0.086f, 0.621f),
        (0.833f, 0.064f, 0.609f),
        (0.905f, 0.088f, 0.624f),
    ];

    /// <inheritdoc />
    public void Draw(Canvas canvas, WelcomeSceneFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        SealNightTidePalette pal = SealNightTidePalette.Default;
        int w = canvas.Width;
        int h = canvas.Height;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float light = Clamp01(frame.Layers.Light);
        float water = Clamp01(frame.Layers.Water);
        float particles = Clamp01(frame.Layers.Particles);
        float mascotI = Clamp01(frame.Layers.Mascot);
        float glow = LanternGlow(frame);
        float bob = WaveBob(frame);
        int bobWavePx = (int)MathF.Round(bob * h * water);
        int bobPx = (int)MathF.Round(bob * h * mascotI);
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);

        // Banded night sky: flat hi-bit planes, lightest at the horizon.
        Shapes.FillRect(canvas, new Rect(0, 0, w, Y(h, 0.131f)), pal.SkyTop);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.131f), w, Y(h, 0.262f) - Y(h, 0.131f)), pal.SkyBand2);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.262f), w, Y(h, 0.388f) - Y(h, 0.262f)), pal.SkyBand3);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.388f), w, Y(h, 0.505f) - Y(h, 0.388f)), pal.SkyBand4);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.505f), w, Y(h, 0.597f) - Y(h, 0.505f)), pal.SkyBand5);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.597f), w, Y(h, 0.636f) - Y(h, 0.597f)), pal.SkyHorizon);

        int moonCx = X(w, 0.1767f);
        int moonCy = Y(h, 0.199f);
        int moonR = Math.Max(4, (int)(0.0576f * w));

        // Deterministic stars, kept out of the moon disc and overlay zones.
        if (particles > 0f)
        {
            int stepX = Math.Max(6, w / 110);
            int stepY = Math.Max(6, h / 60);
            int clearR = (int)(moonR * 1.6f);
            for (int gy = stepY / 2; gy < Y(h, 0.600f); gy += stepY)
            {
                for (int gx = stepX / 2; gx < w; gx += stepX)
                {
                    float n = Grain.Noise01(gx, gy, 0x51A7u);
                    if (n < 0.90f)
                    {
                        continue;
                    }

                    int dx = gx - moonCx;
                    int dy = gy - moonCy;
                    if ((dx * dx) + (dy * dy) < clearR * clearR)
                    {
                        continue;
                    }

                    if (stackPx.Contains(gx, gy) || logoPx.Contains(gx, gy))
                    {
                        continue;
                    }

                    float twinkle = frame.ReducedMotion
                        ? 1f
                        : 0.75f + (0.25f * MathF.Sin((t * 2f) + (n * 40f)));
                    float alpha = (0.35f + (0.5f * ((n - 0.90f) / 0.10f))) * particles * Math.Clamp(twinkle, 0f, 1f);
                    uint color = n > 0.97f ? 0xFFDFE7D8u : n > 0.94f ? 0xFF8FC2C9u : 0xFF6F9FB2u;
                    int size = n > 0.97f ? 2 : 1;
                    Shapes.FillRect(canvas, new Rect(gx, gy, size, size), Blend.WithAlpha(color, (byte)(alpha * 255f)));
                }
            }
        }

        // Moon with flat halo rings and crater spots.
        if (light > 0f)
        {
            float haloScale = MoonHaloScale(frame);
            Gradients.FillRadial(canvas, moonCx, moonCy, Math.Max(1, (int)(0.1178f * w * haloScale)),
                Blend.Argb((byte)(20f * light), 0x8D, 0xBF, 0xC4), Blend.Argb(0, 0x8D, 0xBF, 0xC4));
            Gradients.FillRadial(canvas, moonCx, moonCy, Math.Max(1, (int)(0.0964f * w * haloScale)),
                Blend.Argb((byte)(31f * light), 0x8D, 0xBF, 0xC4), Blend.Argb(0, 0x8D, 0xBF, 0xC4));
            Gradients.FillRadial(canvas, moonCx, moonCy, Math.Max(1, (int)(0.0776f * w * haloScale)),
                Blend.Argb((byte)(41f * light), 0x8D, 0xBF, 0xC4), Blend.Argb(0, 0x8D, 0xBF, 0xC4));
        }

        Shapes.FillCircle(canvas, moonCx, moonCy, moonR, pal.Moon);
        uint crater = Blend.WithAlpha(pal.MoonCrater, 191);
        Shapes.FillCircle(canvas, moonCx + (int)(-0.0241f * w), moonCy + (int)(-0.0243f * h), Math.Max(1, (int)(0.0120f * w)), crater);
        Shapes.FillCircle(canvas, moonCx + (int)(0.0161f * w), moonCy + (int)(0.0291f * h), Math.Max(1, (int)(0.0174f * w)), crater);
        Shapes.FillCircle(canvas, moonCx + (int)(-0.0040f * w), moonCy + (int)(0.0485f * h), Math.Max(1, (int)(0.0080f * w)), crater);
        Shapes.FillCircle(canvas, moonCx + (int)(0.0214f * w), moonCy + (int)(-0.0485f * h), Math.Max(1, (int)(0.0067f * w)), crater);

        // Calm dark sea under a thin horizon strip.
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.660f), w, h - Y(h, 0.660f)), pal.SeaDeep);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.660f), w, Math.Max(1, Y(h, 0.704f) - Y(h, 0.660f))), pal.SeaSurface);
        Shapes.FillRect(canvas, new Rect(0, Y(h, 0.636f), w, Math.Max(1, Y(h, 0.665f) - Y(h, 0.636f))), pal.HorizonStrip);

        // Moon path confined to the left water; the stack zone stays flat.
        if (water > 0f)
        {
            int pathTop = Y(h, 0.675f);
            int pathStep = Math.Max(1, (int)MathF.Round(0.0097f * h));
            for (int i = 0; i < 28; i++)
            {
                int yy = pathTop + (i * pathStep);
                if (yy >= h)
                {
                    break;
                }

                float nj = Grain.Noise01(i, 7, 0xA11CEu);
                int segW = Math.Max(1, (int)(((8f + (i * 1.2f)) / 747f) * w));
                int cxp = moonCx + (int)((nj - 0.5f) * 0.048f * w);
                float fade = Math.Max(0.12f, 0.52f - (i * 0.014f)) * water;
                uint pc = nj > 0.66f ? 0xFFD8D8BDu : nj > 0.33f ? 0xFFA6C5C3u : 0xFFE5DFC5u;
                Shapes.FillRect(canvas, new Rect(cxp - (segW / 2), yy, segW, Math.Max(1, h / 300)), Blend.WithAlpha(pc, (byte)(fade * 255f)));
            }

            // Sparse sea sparkles, never inside the stack pixel rect.
            int sparkStepX = Math.Max(10, w / 70);
            int sparkStepY = Math.Max(4, h / 90);
            for (int gy = Y(h, 0.685f); gy < h; gy += sparkStepY)
            {
                for (int gx = sparkStepX / 2; gx < w; gx += sparkStepX)
                {
                    float n = Grain.Noise01(gx, gy, 0x5EAu);
                    if (n < 0.90f || stackPx.Contains(gx, gy))
                    {
                        continue;
                    }

                    float shimmer = frame.ReducedMotion ? 1f : 0.7f + (0.3f * MathF.Sin((t * 1.7f) + (n * 31f)));
                    float alpha = (0.18f + (0.30f * (n - 0.90f) / 0.10f)) * water * Math.Clamp(shimmer, 0f, 1f);
                    int len = Math.Max(2, (int)(((8f + (n * 36f)) / 747f) * w));
                    uint color = n > 0.96f ? 0xFF2D6377u : n > 0.93f ? 0xFF1B455Fu : 0xFF12324Au;
                    Shapes.FillRect(canvas, new Rect(gx, gy, len, Math.Max(1, h / 300)), Blend.WithAlpha(color, (byte)(alpha * 255f)));
                }
            }
        }

        // Distant harbor works and one quiet lit boat on the right horizon.
        int harborBottom = Y(h, 0.641f);
        foreach ((float bx, float bw, float bTop) in HarborBlocks)
        {
            int top = Y(h, bTop);
            Shapes.FillRect(canvas, new Rect(X(w, bx), top, Math.Max(1, X(w, bw)), Math.Max(1, harborBottom - top)), pal.HarborSilhouette);
        }

        uint silhouette = pal.HarborSilhouette;
        float craneW = Math.Max(1f, w / 600f);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.758f), Y(h, 0.646f)), new ShapePoint(X(w, 0.758f), Y(h, 0.563f)), silhouette, craneW);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.758f), Y(h, 0.570f)), new ShapePoint(X(w, 0.809f), Y(h, 0.553f)), silhouette, craneW);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.803f), Y(h, 0.553f)), new ShapePoint(X(w, 0.803f), Y(h, 0.621f)), silhouette, craneW);
        Span<ShapePoint> boatPts = stackalloc ShapePoint[4];
        boatPts[0] = new ShapePoint(X(w, 0.841f), Y(h, 0.646f));
        boatPts[1] = new ShapePoint(X(w, 0.884f), Y(h, 0.646f));
        boatPts[2] = new ShapePoint(X(w, 0.876f), Y(h, 0.663f));
        boatPts[3] = new ShapePoint(X(w, 0.849f), Y(h, 0.663f));
        Shapes.FillPolygon(canvas, boatPts, 0xFF061320u);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.860f), Y(h, 0.646f)), new ShapePoint(X(w, 0.860f), Y(h, 0.602f)), 0xFF061320u, craneW);
        Shapes.FillRect(canvas, new Rect(X(w, 0.865f), Y(h, 0.612f), Math.Max(1, X(w, 0.0067f)), Math.Max(1, Y(h, 0.0122f))), Blend.WithAlpha(0xFFD79A3Au, 191));

        // Rising wave on the left, curling above the mascot line. Its right edge
        // stays left of the stack zone at stack rows.
        Span<ShapePoint> wavePts = stackalloc ShapePoint[WaveOuterPoints.Length];
        for (int i = 0; i < WaveOuterPoints.Length; i++)
        {
            wavePts[i] = new ShapePoint(X(w, WaveOuterPoints[i].X), Y(h, WaveOuterPoints[i].Y) + bobWavePx);
        }

        Shapes.FillPolygon(canvas, wavePts, pal.WaveOuter);

        Span<ShapePoint> innerPts = stackalloc ShapePoint[WaveInnerPoints.Length];
        for (int i = 0; i < WaveInnerPoints.Length; i++)
        {
            innerPts[i] = new ShapePoint(X(w, WaveInnerPoints[i].X), Y(h, WaveInnerPoints[i].Y) + bobWavePx);
        }

        Shapes.FillPolygon(canvas, innerPts, pal.WaveInner);

        foreach ((float mx, float my, float mw, uint mc) in WaveMarks)
        {
            Shapes.FillRect(canvas, new Rect(X(w, mx), Y(h, my) + bobWavePx, Math.Max(1, X(w, mw)), Math.Max(1, h / 300)), mc);
        }

        Span<ShapePoint> crestPts = stackalloc ShapePoint[CrestPoints.Length];
        for (int i = 0; i < CrestPoints.Length; i++)
        {
            crestPts[i] = new ShapePoint(X(w, CrestPoints[i].X), Y(h, CrestPoints[i].Y) + bobWavePx);
        }

        Shapes.StrokePolyline(canvas, crestPts, pal.WaveRim, Math.Max(2f, w / 220f));

        int foamInset = Math.Max(1, (int)(0.0013f * w));
        foreach ((float fx, float fy, float fr) in FoamPoints)
        {
            int cx = X(w, fx);
            int cy = Y(h, fy) + bobWavePx;
            int r = Math.Max(1, (int)(fr * w));
            Shapes.FillCircle(canvas, cx, cy, r, pal.Foam);
            Shapes.FillCircle(canvas, cx - foamInset, cy - foamInset, Math.Max(1, r / 2), pal.FoamShade);
        }

        // Lantern reflection confined to the left water and wave face.
        if (water > 0f)
        {
            int reflTop = Y(h, 0.728f);
            int reflStep = Math.Max(1, (int)MathF.Round(0.0097f * h));
            for (int i = 0; i < 18; i++)
            {
                int yy = reflTop + (i * reflStep) + bobWavePx;
                if (yy >= h)
                {
                    break;
                }

                float nj = Grain.Noise01(i, 99, 0xE17u);
                int segW = Math.Max(1, (int)(((12f + i) / 747f) * w));
                int cxr = X(w, 0.1124f) + (int)((nj - 0.5f) * 0.027f * w);
                float fade = Math.Max(0.05f, 0.34f - (i * 0.016f)) * water * glow;
                uint rc = nj > 0.5f ? 0xFFE5A23Eu : 0xFFF2CB74u;
                Shapes.FillRect(canvas, new Rect(cxr - (segW / 2), yy, segW, Math.Max(1, h / 300)), Blend.WithAlpha(rc, (byte)(fade * 255f)));
            }
        }

        // Low tidal rock under the seal: the mascot perches on the waterline
        // instead of floating in the night sky.
        Span<ShapePoint> perch = stackalloc ShapePoint[6];
        perch[0] = new ShapePoint(X(w, 0.032f), Y(h, 0.712f) + bobWavePx);
        perch[1] = new ShapePoint(X(w, 0.060f), Y(h, 0.672f) + bobWavePx);
        perch[2] = new ShapePoint(X(w, 0.150f), Y(h, 0.660f) + bobWavePx);
        perch[3] = new ShapePoint(X(w, 0.245f), Y(h, 0.670f) + bobWavePx);
        perch[4] = new ShapePoint(X(w, 0.288f), Y(h, 0.708f) + bobWavePx);
        perch[5] = new ShapePoint(X(w, 0.205f), Y(h, 0.722f) + bobWavePx);
        Shapes.FillPolygon(canvas, perch, 0xFF081521u);
        Shapes.StrokePolyline(canvas, perch[..6], Blend.WithAlpha(pal.SealShade, 190), Math.Max(1f, w / 360f));
        Shapes.FillRect(canvas, new Rect(X(w, 0.048f), Y(h, 0.704f) + bobWavePx, Math.Max(1, X(w, 0.19f)), Math.Max(1, h / 190)), Blend.WithAlpha(pal.FoamShade, 150));

        // Reaching flipper from the mascot shoulder down to the lantern handle.
        Span<ShapePoint> armPts = stackalloc ShapePoint[5];
        armPts[0] = new ShapePoint(X(w, 0.170f), Y(h, 0.495f) + bobPx);
        armPts[1] = new ShapePoint(X(w, 0.135f), Y(h, 0.555f) + bobPx);
        armPts[2] = new ShapePoint(X(w, 0.118f), Y(h, 0.585f) + bobPx);
        armPts[3] = new ShapePoint(X(w, 0.150f), Y(h, 0.580f) + bobPx);
        armPts[4] = new ShapePoint(X(w, 0.180f), Y(h, 0.525f) + bobPx);
        Shapes.FillPolygon(canvas, armPts, pal.SealMid);
        Span<ShapePoint> armOutline = stackalloc ShapePoint[6];
        armPts.CopyTo(armOutline);
        armOutline[5] = armOutline[0];
        Shapes.StrokePolyline(canvas, armOutline, 0xFF06111Cu, Math.Max(1f, w / 500f));

        // Amber lantern hanging off the flipper.
        int lanternCx = X(w, 0.1124f);
        int capY = Y(h, 0.626f) + bobPx;
        int glassY = Y(h, 0.641f) + bobPx;
        int glassH = Math.Max(2, Y(h, 0.709f) - Y(h, 0.641f));
        int lanternW = Math.Max(6, X(w, 0.0375f));
        int halfW = lanternW / 2;
        int inset = Math.Max(1, lanternW / 10);
        int glassX = lanternCx - halfW + inset;
        int glassW = Math.Max(1, lanternW - (2 * inset));
        float haloA = glow * light;
        if (haloA > 0f)
        {
            int haloCy = glassY + (glassH / 2);
            Gradients.FillRadial(canvas, lanternCx, haloCy, Math.Max(1, X(w, 0.123f)),
                Blend.Argb((byte)(18f * haloA), 0xDF, 0xA0, 0x3E), Blend.Argb(0, 0xDF, 0xA0, 0x3E));
            Gradients.FillRadial(canvas, lanternCx, haloCy, Math.Max(1, X(w, 0.083f)),
                Blend.Argb((byte)(26f * haloA), 0xDF, 0xA0, 0x3E), Blend.Argb(0, 0xDF, 0xA0, 0x3E));
            Gradients.FillRadial(canvas, lanternCx, haloCy, Math.Max(1, X(w, 0.051f)),
                Blend.Argb((byte)(36f * haloA), 0xDF, 0xA0, 0x3E), Blend.Argb(0, 0xDF, 0xA0, 0x3E));
        }

        int handleR = Math.Max(2, (int)(0.008f * w));
        Span<ShapePoint> handlePts = stackalloc ShapePoint[7];
        for (int i = 0; i <= 6; i++)
        {
            float a = MathF.PI * (i / 6f);
            handlePts[i] = new ShapePoint(lanternCx - (MathF.Cos(a) * handleR), capY - (MathF.Sin(a) * handleR));
        }

        Shapes.StrokePolyline(canvas, handlePts, pal.LanternFrame, Math.Max(1f, w / 500f));
        Shapes.StrokeLine(canvas,
            new ShapePoint(X(w, 0.122f), Y(h, 0.585f) + bobPx),
            new ShapePoint(lanternCx, capY - handleR),
            pal.LanternFrame, Math.Max(1f, w / 500f));
        Shapes.FillRect(canvas, new Rect(lanternCx - halfW, capY, lanternW, Math.Max(2, h / 180)), pal.LanternFrame);
        Gradients.FillVertical(canvas, new Rect(glassX, glassY, glassW, glassH), pal.LanternGlassTop, pal.LanternGlassBottom);
        Shapes.FillRect(canvas, new Rect(glassX, glassY + (glassH / 3), glassW, Math.Max(1, glassH / 3)), Blend.WithAlpha(pal.LanternGlassMid, 140));
        int coreW = Math.Max(1, (glassW * 36) / 100);
        int coreH = Math.Max(1, (glassH * 64) / 100);
        Shapes.FillRect(canvas, new Rect(lanternCx - (coreW / 2), glassY + ((glassH - coreH) / 2), coreW, coreH),
            Blend.WithAlpha(pal.LanternCore, (byte)(242f * glow)));
        int barW = Math.Max(1, w / 600);
        uint barColor = Blend.WithAlpha(pal.LanternFrame, 242);
        Shapes.FillRect(canvas, new Rect(glassX, glassY, barW, glassH), barColor);
        Shapes.FillRect(canvas, new Rect(lanternCx - (barW / 2), glassY, barW, glassH), barColor);
        Shapes.FillRect(canvas, new Rect(glassX + glassW - barW, glassY, barW, glassH), barColor);
        int basePad = Math.Max(1, lanternW / 12);
        Shapes.FillRect(canvas, new Rect(lanternCx - halfW - basePad, glassY + glassH, lanternW + (2 * basePad), Math.Max(2, h / 160)), 0xFF101F28u);

        // Soft bloom over the moon and lantern, reusing scratch after first size.
        if (light > 0f)
        {
            if (_bloomScratch is null || _bloomScratch.Width != w || _bloomScratch.Height != h)
            {
                _bloomScratch = new Canvas(w, h);
                _bloomRows = new uint[Math.Max(w, h)];
            }
            else if (_bloomRows is null || _bloomRows.Length < Math.Max(w, h))
            {
                _bloomRows = new uint[Math.Max(w, h)];
            }

            int bloomRadius = Math.Clamp(w / 160, 2, 12);
            Glow.Bloom(canvas, _bloomScratch, bloomRadius, 175, 0.45f * light, _bloomRows!);
        }

        // Whisper of grain across the root, with no rectangular seam.
        Grain.Apply(canvas, 0x6A17u, 0.010f);

        // Harbor Seal sprite riding the wave, clear of the stack zone.
        if (mascotI > 0f)
        {
            Rect dest = GetMascotPixelRect(w, h, bob * mascotI);
            float timeSec = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
            MascotHiResScene mascotScene = new(
                MascotCandidateId.HarborSeal,
                frame.MascotState,
                timeSec,
                ReducedMotion: frame.ReducedMotion,
                ArtStyle: frame.MascotStyle);
            _mascot.Render(canvas, mascotScene, dest, stackPx);
        }

        // Crest spray rising off the rim; frozen at the base when reduced.
        if (particles > 0f)
        {
            float phase = SprayPhase(frame);
            foreach ((float sx, float sy) in SprayPoints)
            {
                float rise = frame.ReducedMotion ? 0f : phase;
                int px = X(w, sx) + (int)(rise * 0.010f * w);
                int py = Y(h, sy) + bobWavePx - (int)(rise * 0.030f * h);
                float alpha = frame.ReducedMotion ? 0.85f * particles : Math.Max(0f, 1f - rise) * particles;
                int r = Math.Max(1, (int)(0.004f * w));
                Shapes.FillCircle(canvas, px, py, r, Blend.WithAlpha(0xFFE4E6D2u, (byte)(alpha * 255f)));
                Shapes.FillCircle(canvas, px, py, Math.Max(1, r / 2), Blend.WithAlpha(0xFF91CDD0u, (byte)(alpha * 255f)));
            }
        }
    }

    private static int X(int width, float fraction) => (int)MathF.Round(fraction * width);

    private static int Y(int height, float fraction) => (int)MathF.Round(fraction * height);

    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    private static Rect CellToPixel(Rect cell, int pixelWidth, int pixelHeight)
    {
        int x = X(pixelWidth, cell.X / (float)ReferenceCols);
        int y = Y(pixelHeight, cell.Y / (float)ReferenceRows);
        int width = Math.Max(1, X(pixelWidth, cell.Width / (float)ReferenceCols));
        int height = Math.Max(1, Y(pixelHeight, cell.Height / (float)ReferenceRows));
        return new Rect(x, y, width, height);
    }

    private static Rect ScaleCellRect(Rect reference, int cols, int rows) =>
        new(
            Math.Max(0, reference.X * cols / ReferenceCols),
            Math.Max(0, reference.Y * rows / ReferenceRows),
            Math.Max(1, reference.Width * cols / ReferenceCols),
            Math.Max(1, reference.Height * rows / ReferenceRows));
}
