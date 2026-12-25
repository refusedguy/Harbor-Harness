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
        0xFF040A16u, 0xFF071527u, 0xFF0B2137u, 0xFF102F49u, 0xFF18405Au, 0xFF1E4C64u,
        0xFF2B6478u, 0xFF07131Fu, 0xFF040D1Au, 0xFF15394Fu,
        0xFFF7EFD4u, 0xFFD6CBAAu, 0xFF8FC4CCu,
        0xFF143B52u, 0xFF0A2338u, 0xFF8FCED1u, 0xFFE9ECDDu, 0xFF8CC4C8u,
        0xFF16232Bu, 0xFFFFE9ABu, 0xFFF5B54Au, 0xFFC97425u, 0xFFFFF7D8u, 0xFFE9A43Cu,
        0xFF6F93A4u, 0xFF2D4E60u, 0xFFDB9334u, 0xFF051120u);
}

/// <summary>Animated root layers a host may drive independently of the static paint.</summary>
public enum SealNightTideAnimatedLayer : byte
{
    /// <summary>Amber lantern flicker and halo.</summary>
    Lantern = 0,

    /// <summary>Rising tide bob and foam lap.</summary>
    Wave = 1,

    /// <summary>Foam spray and lantern ember cycle.</summary>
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
/// Chunky cel-shaded pixel-art night tide: a starry banded sky with a large
/// luminous moon over a calm sea, a dark rounded rock/ice outcrop risen from
/// the water on the left with the Harbor Seal seated on its plateau as the
/// single hero, and one simple warm storm lantern on a post on the rock
/// shoulder to its left. Foam and tide lines lap at the rock base while
/// stepped waves and particles animate. The root bakes in no text, logo,
/// input, glitch, CRT or tear effects. Keep-out rectangles use reference
/// terminal cells (150 by 40); the centered stack zone is columns 54-95,
/// rows 26-34, kept calm dark water so the card and caret stay readable.
/// </summary>
public sealed class SealNightTideScene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Reference terminal width the cell keep-outs are authored against.</summary>
    public const int ReferenceCols = 150;

    /// <summary>Reference terminal height the cell keep-outs are authored against.</summary>
    public const int ReferenceRows = 40;

    /// <summary>Catalog palette role for this scene.</summary>
    public const string PaletteRole = "tide-teal";

    /// <summary>This scene supports the particle layer (stars and foam spray).</summary>
    public const bool SupportsParticles = true;

    /// <summary>This scene supports the water layer (swell lines and reflections).</summary>
    public const bool SupportsWater = true;

    /// <summary>Centered input stack zone: columns 54-95, rows 26-34.</summary>
    public static readonly Rect StackCellRect = new(54, 26, 42, 9);

    /// <summary>Centered logo zone above the stack.</summary>
    public static readonly Rect LogoCellRect = new(60, 21, 30, 4);

    /// <summary>Model, mode and hints line below the stack.</summary>
    public static readonly Rect HintsCellRect = new(54, 35, 42, 2);

    /// <summary>Mascot placement zone on the left rock, clear of the stack.</summary>
    public static readonly Rect MascotCellRect = new(12, 20, 42, 15);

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

    private const uint Ink = 0xFF030B14u;
    private const uint RockDark = 0xFF06111Du;
    private const uint RockMid = 0xFF102B3Du;
    private const uint RockLit = 0xFF214356u;
    private const uint RockShadow = 0xFF030B14u;

    private static readonly (float X, float Y, float W, float H, float Alpha)[] CloudBands =
    [
        (0.100f, 0.452f, 0.170f, 0.026f, 0.55f),
        (0.335f, 0.486f, 0.220f, 0.030f, 0.50f),
        (0.625f, 0.462f, 0.200f, 0.028f, 0.55f),
        (0.845f, 0.506f, 0.180f, 0.026f, 0.55f),
        (0.020f, 0.342f, 0.140f, 0.020f, 0.40f),
        (0.720f, 0.348f, 0.160f, 0.018f, 0.36f),
        (0.455f, 0.298f, 0.130f, 0.014f, 0.30f),
    ];

    private static readonly (float X, float Y, float Size, float Phase)[] HeroStars =
    [
        (0.445f, 0.095f, 2.4f, 0.4f),
        (0.625f, 0.165f, 2.0f, 1.7f),
        (0.790f, 0.085f, 2.6f, 2.9f),
        (0.545f, 0.275f, 1.8f, 4.1f),
        (0.875f, 0.285f, 2.2f, 5.2f),
        (0.355f, 0.160f, 1.7f, 0.9f),
    ];

    private static readonly ShapePoint[] HeadlandPoints =
    [
        new(0.585f, 0.640f), new(0.615f, 0.628f), new(0.655f, 0.617f),
        new(0.700f, 0.611f), new(0.742f, 0.619f), new(0.786f, 0.608f),
        new(0.832f, 0.614f), new(0.875f, 0.606f), new(0.920f, 0.612f),
        new(0.958f, 0.620f), new(1.010f, 0.616f), new(1.010f, 0.640f),
    ];

    private static readonly (float X, float W, float Top)[] HarborBlocks =
    [
        (0.736f, 0.034f, 0.626f),
        (0.776f, 0.019f, 0.617f),
        (0.802f, 0.042f, 0.628f),
        (0.895f, 0.026f, 0.621f),
        (0.928f, 0.040f, 0.629f),
    ];

    private static readonly ShapePoint[] RockOuterPoints =
    [
        new(-0.045f, 0.900f), new(-0.038f, 0.880f), new(-0.020f, 0.850f),
        new(0.005f, 0.836f), new(0.040f, 0.828f), new(0.082f, 0.826f),
        new(0.112f, 0.816f), new(0.158f, 0.809f), new(0.212f, 0.806f),
        new(0.268f, 0.809f), new(0.318f, 0.818f), new(0.348f, 0.834f),
        new(0.360f, 0.856f), new(0.362f, 0.884f), new(0.348f, 0.900f),
        new(0.300f, 0.907f), new(0.225f, 0.911f), new(0.145f, 0.912f),
        new(0.065f, 0.908f), new(0.005f, 0.903f),
    ];

    private static readonly ShapePoint[] RockMidPoints =
    [
        new(-0.010f, 0.868f), new(0.008f, 0.852f), new(0.045f, 0.844f),
        new(0.086f, 0.840f), new(0.124f, 0.826f), new(0.170f, 0.820f),
        new(0.222f, 0.817f), new(0.276f, 0.820f), new(0.322f, 0.829f),
        new(0.348f, 0.842f), new(0.356f, 0.858f), new(0.356f, 0.884f),
        new(0.342f, 0.897f), new(0.296f, 0.903f), new(0.224f, 0.907f),
        new(0.146f, 0.908f), new(0.068f, 0.904f), new(0.012f, 0.898f),
    ];

    private static readonly ShapePoint[] RockLitPoints =
    [
        new(-0.012f, 0.853f), new(0.008f, 0.839f), new(0.042f, 0.831f),
        new(0.083f, 0.829f), new(0.113f, 0.819f), new(0.159f, 0.812f),
        new(0.212f, 0.809f), new(0.267f, 0.812f), new(0.315f, 0.821f),
        new(0.344f, 0.836f), new(0.355f, 0.856f), new(0.357f, 0.879f),
        new(0.337f, 0.874f), new(0.322f, 0.850f), new(0.286f, 0.834f),
        new(0.236f, 0.827f), new(0.184f, 0.829f), new(0.132f, 0.837f),
        new(0.090f, 0.845f), new(0.046f, 0.845f), new(0.010f, 0.857f),
        new(-0.012f, 0.868f),
    ];

    private static readonly ShapePoint[] RockWarmFacePoints =
    [
        new(0.000f, 0.855f), new(0.090f, 0.845f), new(0.140f, 0.855f),
        new(0.155f, 0.885f), new(0.110f, 0.902f), new(0.030f, 0.898f),
        new(-0.005f, 0.880f),
    ];

    private static readonly ShapePoint[] RockShadowPoints =
    [
        new(0.210f, 0.852f), new(0.330f, 0.850f), new(0.356f, 0.875f),
        new(0.340f, 0.898f), new(0.270f, 0.907f), new(0.200f, 0.895f),
        new(0.165f, 0.870f),
    ];

    private static readonly ShapePoint[] RockRimPoints =
    [
        new(-0.018f, 0.851f), new(0.005f, 0.837f), new(0.040f, 0.829f),
        new(0.082f, 0.827f), new(0.112f, 0.817f), new(0.158f, 0.810f),
        new(0.212f, 0.807f), new(0.268f, 0.810f), new(0.318f, 0.819f),
        new(0.348f, 0.835f), new(0.360f, 0.856f), new(0.362f, 0.880f),
    ];

    private static readonly ShapePoint[] RockInnerRimPoints =
    [
        new(0.115f, 0.825f), new(0.158f, 0.818f), new(0.212f, 0.815f),
        new(0.266f, 0.818f), new(0.314f, 0.827f), new(0.342f, 0.841f),
    ];

    private static readonly ShapePoint[] RockCreaseA =
    [
        new(0.142f, 0.842f), new(0.152f, 0.868f), new(0.146f, 0.892f),
    ];

    private static readonly ShapePoint[] RockCreaseB =
    [
        new(0.302f, 0.838f), new(0.314f, 0.862f), new(0.308f, 0.888f),
    ];

    private static readonly ShapePoint[] RockCreaseC =
    [
        new(0.040f, 0.860f), new(0.075f, 0.874f), new(0.090f, 0.898f),
    ];

    private static readonly (float X, float Y, float R)[] FoamBlobs =
    [
        (0.012f, 0.892f, 0.012f),
        (0.052f, 0.898f, 0.016f),
        (0.092f, 0.890f, 0.011f),
        (0.360f, 0.901f, 0.009f),
        (0.405f, 0.892f, 0.014f),
        (0.440f, 0.885f, 0.010f),
        (0.463f, 0.893f, 0.008f),
        (0.150f, 0.903f, 0.007f),
    ];

    private static readonly (float X, float Y)[] SprayPoints =
    [
        (0.028f, 0.892f),
        (0.055f, 0.899f),
        (0.088f, 0.886f),
        (0.345f, 0.897f),
        (0.372f, 0.888f),
        (0.398f, 0.894f),
    ];

    private readonly MascotLayer _mascot = new();
    private Canvas? _lowScratch;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(MascotCellRect, cols, rows);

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

    /// <summary>Tide bob as a fraction of canvas height; zero under reduced motion.</summary>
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

    /// <summary>Foam spray cycle position in 0..1; zero under reduced motion.</summary>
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
        int height = Math.Max(16, Y(pixelHeight, 0.500f));
        int width = Math.Min(pixelWidth, Math.Max(16, (int)MathF.Round(height * 1.5f)));
        int x = 0;
        int y = Y(pixelHeight, 0.320f) + (int)MathF.Round(bobFraction * pixelHeight);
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
        float lightK = 0.45f + (0.55f * light);
        float waterK = 0.45f + (0.55f * water);
        float partK = 0.35f + (0.65f * particles);
        float u = MathF.Max(0.5f, (w / 747f + h / 412f) * 0.5f);
        int block = Math.Clamp((int)MathF.Round(2f * u), 2, 4);
        int lw = Math.Max(1, (w + block - 1) / block);
        int lh = Math.Max(1, (h + block - 1) / block);

        Canvas low = _lowScratch ??= new Canvas(lw, lh);
        if (low.Width != lw || low.Height != lh)
        {
            low.Resize(lw, lh);
        }
        else
        {
            low.Clear(0);
        }

        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);
        Rect hintsPx = CellToPixel(HintsCellRect, w, h);
        SceneKeepOuts keep = new(
            ToLogicalRect(stackPx, block, lw, lh),
            ToLogicalRect(logoPx, block, lw, lh),
            ToLogicalRect(hintsPx, block, lw, lh));

        int horizonY = Y(lh, 0.640f);
        int moonCx = X(lw, 0.236f);
        int moonCy = Y(lh, 0.188f);
        int moonR = Math.Max(3, (int)MathF.Round(0.071f * lw));
        int bobLx = (int)MathF.Round(bob * lh * water);
        int glowStep = frame.ReducedMotion
            ? 2
            : Math.Clamp((int)MathF.Floor(((glow - 0.84f) / 0.16f) * 3f), 0, 2);

        DrawSky(low, pal, lw, lh, horizonY, lightK, t, frame.ReducedMotion, keep);
        DrawMoon(low, pal, moonCx, moonCy, moonR, frame, lightK);
        DrawStars(low, pal, lw, lh, moonCx, moonCy, moonR, keep, t, frame.ReducedMotion, particles, partK);
        DrawHorizon(low, pal, lw, lh, horizonY, lightK);
        DrawSea(low, pal, lw, lh, horizonY, moonCx, keep, t, frame.ReducedMotion, water, waterK, lightK, bobLx);
        DrawRock(low, pal, lw, lh, glowStep, lightK);
        DrawFoam(low, pal, lw, lh, t, frame.ReducedMotion, water, waterK, bobLx, keep);
        DrawLantern(low, pal, lw, lh, t, frame.ReducedMotion, glowStep, lightK, waterK);

        if (mascotI > 0f)
        {
            FillEllipse(low, X(lw, 0.222f), Y(lh, 0.821f), 0.128f * lw, 0.016f * lh, Alpha(0xFF020A12, 0.55f * mascotI));
        }

        Upscale(low, canvas, block);

        if (mascotI > 0f)
        {
            DrawMascot(canvas, frame, w, h, stackPx);
        }

        DrawAmbient(
            canvas, pal, w, h, t, frame.ReducedMotion, particles, partK, glowStep, lightK,
            SprayPhase(frame), block, stackPx, logoPx, hintsPx);
    }

    private static void DrawSky(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int horizonY,
        float lightK,
        float t,
        bool reduced,
        in SceneKeepOuts keep)
    {
        int yA = Y(h, 0.100f);
        int yB = Y(h, 0.240f);
        int yC = Y(h, 0.400f);
        int yD = Y(h, 0.520f);
        int yE = Y(h, 0.595f);

        uint b0 = pal.SkyTop;
        uint b1 = pal.SkyBand2;
        uint b2 = pal.SkyBand3;
        uint b3 = pal.SkyBand4;
        uint b4 = pal.SkyBand5;
        uint b5 = Blend.Lerp(pal.SkyBand5, pal.SkyHorizon, 0.55f);

        Shapes.FillRect(canvas, new Rect(0, 0, w, Math.Max(1, yA)), b0);
        Shapes.FillRect(canvas, new Rect(0, yA, w, Math.Max(1, yB - yA)), b1);
        Shapes.FillRect(canvas, new Rect(0, yB, w, Math.Max(1, yC - yB)), b2);
        Shapes.FillRect(canvas, new Rect(0, yC, w, Math.Max(1, yD - yC)), b3);
        Shapes.FillRect(canvas, new Rect(0, yD, w, Math.Max(1, yE - yD)), b4);
        Shapes.FillRect(canvas, new Rect(0, yE, w, Math.Max(1, horizonY - yE)), b5);

        DitherSeam(canvas, 0, w, yA, b0, b1);
        DitherSeam(canvas, 0, w, yB, b1, b2);
        DitherSeam(canvas, 0, w, yC, b2, b3);
        DitherSeam(canvas, 0, w, yD, b3, b4);
        DitherSeam(canvas, 0, w, yE, b4, b5);

        int drift = reduced ? 0 : (int)(MathF.Floor(MathF.Sin(t * 0.22f) * 0.018f * w / 2f) * 2f);
        int bandY1 = Y(h, 0.335f);
        int bandH1 = Math.Max(1, Y(h, 0.020f));
        uint bandCol1 = Blend.Lerp(pal.SkyBand3, pal.SkyHorizon, 0.22f + (0.15f * lightK));
        FillDitherOverlayRect(canvas, (int)drift, bandY1, w, bandH1, bandCol1, 4);
        if (drift != 0)
        {
            int wrap = drift > 0 ? drift - w : drift + w;
            FillDitherOverlayRect(canvas, wrap, bandY1, w, bandH1, bandCol1, 4);
        }

        int bandY2 = Y(h, 0.505f);
        int bandH2 = Math.Max(1, Y(h, 0.022f));
        uint bandCol2 = Blend.Lerp(pal.SkyBand5, pal.MoonHalo, 0.18f + (0.10f * lightK));
        int drift2 = -(int)drift;
        FillDitherOverlayRect(canvas, drift2, bandY2, w, bandH2, bandCol2, 3);
        if (drift2 != 0)
        {
            int wrap2 = drift2 > 0 ? drift2 - w : drift2 + w;
            FillDitherOverlayRect(canvas, wrap2, bandY2, w, bandH2, bandCol2, 3);
        }

        uint hazeCol = Blend.Lerp(pal.HorizonStrip, pal.WaveRim, 0.22f + (0.18f * lightK));
        int hazeH = Math.Max(1, Y(h, 0.030f));
        FillDitherOverlayRect(canvas, 0, horizonY - hazeH, w, hazeH, hazeCol, 3);

        for (int i = 0; i < CloudBands.Length; i++)
        {
            (float cx01, float cy01, float cw01, float ch01, float ca) = CloudBands[i];
            int driftLx = 0;
            if (!reduced)
            {
                driftLx = (int)MathF.Round(MathF.Sin((t * 0.09f) + (i * 1.7f)) * 0.009f * w);
                driftLx = (driftLx / 2) * 2;
            }

            int cx = X(w, cx01) + driftLx;
            int cy = Y(h, cy01);
            int cw = Math.Max(4, (int)MathF.Round(cw01 * w));
            int ch = Math.Max(2, (int)MathF.Round(ch01 * h));
            DrawChunkyCloud(canvas, pal, cx, cy, cw, ch, ca, keep);
        }
    }

    private static void DrawChunkyCloud(
        Canvas canvas,
        SealNightTidePalette pal,
        int cx,
        int cy,
        int width,
        int height,
        float alpha,
        in SceneKeepOuts keep)
    {
        if (width < 4 || height < 2)
        {
            return;
        }

        int x = cx - (width / 2);
        int y = cy - (height / 2);
        if (keep.Hits(new Rect(x - 1, y - 1, width + 2, height + 2)))
        {
            return;
        }

        int tier = alpha >= 0.5f ? 2 : alpha >= 0.42f ? 1 : 0;
        uint ink = Blend.Lerp(Ink, pal.SkyBand3, 0.12f);
        uint body = tier >= 2
            ? Blend.Lerp(pal.SkyHorizon, pal.WaveRim, 0.24f)
            : tier == 1
                ? Blend.Lerp(pal.SkyHorizon, pal.SkyBand3, 0.26f)
                : Blend.Lerp(pal.SkyHorizon, pal.SkyBand3, 0.50f);
        uint shade = Blend.Lerp(body, pal.SkyBand3, 0.58f);
        uint rim = Blend.Lerp(body, pal.MoonHalo, tier >= 2 ? 0.55f : 0.36f);

        int leftX = x;
        int leftY = y + ((height * 4) / 10);
        int leftW = Math.Max(2, (width * 38) / 100);
        int leftH = Math.Max(1, y + height - leftY);
        int midX = x + ((width * 24) / 100);
        int midY = y;
        int midW = Math.Max(2, (width * 50) / 100);
        int midH = height;
        int rightX = x + ((width * 62) / 100);
        int rightY = y + ((height * 3) / 10);
        int rightW = Math.Max(2, x + width - rightX);
        int rightH = Math.Max(1, y + height - rightY);

        FillBlock(canvas, leftX - 1, leftY - 1, leftW + 2, leftH + 2, ink);
        FillBlock(canvas, midX - 1, midY - 1, midW + 2, midH + 2, ink);
        FillBlock(canvas, rightX - 1, rightY - 1, rightW + 2, rightH + 2, ink);

        FillBlock(canvas, leftX, leftY, leftW, leftH, body);
        FillBlock(canvas, midX, midY, midW, midH, body);
        FillBlock(canvas, rightX, rightY, rightW, rightH, body);

        int shadeH = Math.Max(1, height / 4);
        FillBlock(canvas, leftX, leftY + leftH - shadeH, leftW, shadeH, shade);
        FillBlock(canvas, midX, midY + midH - shadeH, midW, shadeH, shade);
        FillBlock(canvas, rightX, rightY + rightH - shadeH, rightW, shadeH, shade);

        int rimW = Math.Max(2, (midW * 52) / 100);
        FillBlock(canvas, midX + ((midW - rimW) / 2), midY, rimW, 1, rim);
        FillBlock(canvas, leftX + 2, leftY, Math.Max(1, (leftW * 38) / 100), 1, rim);
        FillBlock(canvas, rightX + 1, rightY, Math.Max(1, (rightW * 30) / 100), 1, rim);
    }

    private static void DrawMoon(
        Canvas canvas,
        SealNightTidePalette pal,
        int cx,
        int cy,
        int r,
        WelcomeSceneFrame frame,
        float lightK)
    {
        float haloScale = MoonHaloScale(frame);
        int boost = frame.ReducedMotion ? 0 : (int)MathF.Round((haloScale - 1f) * 16f);
        int inner = Math.Max(r + 2, SnapEven((int)MathF.Round(r * 1.25f)) + boost);
        int mid = Math.Max(inner + 1, SnapEven((int)MathF.Round(r * 1.85f)) + (boost * 2));
        int outer = Math.Max(mid + 2, SnapEven((int)MathF.Round(r * 2.9f)) + (boost * 2));
        float haloA = Clamp01(lightK);
        uint haloOuter = Alpha(pal.MoonHalo, 0.12f * haloA);
        uint haloMid = Alpha(pal.MoonHalo, 0.18f * haloA);
        uint haloInner = Alpha(pal.Moon, 0.26f * haloA);
        FillDitherAnnulus(canvas, cx, cy, outer, outer + 2, haloOuter, 3);
        FillAnnulus(canvas, cx, cy, mid, outer, haloOuter);
        FillAnnulus(canvas, cx, cy, inner, mid, haloMid);
        Shapes.FillCircle(canvas, cx, cy, inner, haloInner);

        Shapes.FillCircle(canvas, cx, cy, r + 1, Ink);
        Shapes.FillCircle(canvas, cx, cy, r, pal.Moon);

        uint shadow = Blend.Lerp(pal.Moon, pal.MoonCrater, 0.78f);
        FillCircleOverlap(canvas, cx, cy, r, cx + (int)(r * 0.58f), cy + (int)(r * 0.42f), Math.Max(2, (int)(r * 0.92f)), shadow);
        uint deepShadow = Blend.Lerp(pal.MoonCrater, pal.SkyBand4, 0.32f);
        FillCircleOverlap(canvas, cx, cy, r, cx + (int)(r * 0.72f), cy + (int)(r * 0.56f), Math.Max(1, (int)(r * 0.55f)), deepShadow);

        uint lit = Blend.Lerp(pal.Moon, pal.LanternCore, 0.55f);
        FillCircleOverlap(canvas, cx, cy, r, cx - (int)(r * 0.46f), cy - (int)(r * 0.46f), Math.Max(2, (int)(r * 0.94f)), lit);

        uint crater = Blend.Lerp(pal.MoonCrater, pal.SkyBand4, 0.22f);
        Shapes.FillCircle(canvas, cx - (int)(r * 0.30f), cy - (int)(r * 0.25f), Math.Max(1, (int)(r * 0.16f)), crater);
        Shapes.FillCircle(canvas, cx + (int)(r * 0.22f), cy + (int)(r * 0.28f), Math.Max(1, (int)(r * 0.21f)), crater);
        Shapes.FillCircle(canvas, cx - (int)(r * 0.06f), cy + (int)(r * 0.44f), Math.Max(1, (int)(r * 0.11f)), deepShadow);
        Shapes.FillCircle(canvas, cx + (int)(r * 0.38f), cy - (int)(r * 0.30f), Math.Max(1, (int)(r * 0.09f)), deepShadow);
        Shapes.FillCircle(canvas, cx - (int)(r * 0.46f), cy + (int)(r * 0.12f), Math.Max(1, (int)(r * 0.08f)), deepShadow);

        uint glint = Blend.Lerp(pal.Moon, 0xFFFFFBEAu, 0.65f);
        int dashW = Math.Max(2, r / 4);
        FillBlock(canvas, cx - ((r * 3) / 5), cy - ((r * 3) / 5), dashW, 1, glint);
        FillBlock(canvas, cx - ((r * 7) / 10), cy - ((r * 2) / 5), 1, Math.Max(2, r / 5), glint);
        FillBlock(canvas, cx - ((r * 2) / 5), cy - ((r * 7) / 10), Math.Max(2, r / 5), 1, glint);
    }

    private static void DrawStars(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int moonCx,
        int moonCy,
        int moonR,
        in SceneKeepOuts keep,
        float t,
        bool reduced,
        float particles,
        float partK)
    {
        int stepX = Math.Max(6, w / 48);
        int stepY = Math.Max(5, h / 26);
        int clearR = Math.Max(2, (int)(moonR * 1.22f));
        int skyBottom = Y(h, 0.600f);
        float layerK = 0.55f + (0.45f * Clamp01(particles));
        for (int gy = stepY / 2; gy < skyBottom; gy += stepY)
        {
            for (int gx = stepX / 2; gx < w; gx += stepX)
            {
                float n = Grain.Noise01(gx, gy, 0x51A7u);
                if (n < 0.84f)
                {
                    continue;
                }

                int dx = gx - moonCx;
                int dy = gy - moonCy;
                if ((dx * dx) + (dy * dy) < clearR * clearR)
                {
                    continue;
                }

                int size = n > 0.955f ? 2 : 1;
                if (keep.Hits(new Rect(gx, gy, size, size)))
                {
                    continue;
                }

                int twinkleStep;
                if (reduced)
                {
                    twinkleStep = 2;
                }
                else
                {
                    float s = (MathF.Sin((t * 2.1f) + (n * 43f)) * 0.5f) + 0.5f;
                    twinkleStep = Math.Clamp((int)MathF.Floor((s * 3f) + 0.001f), 0, 2);
                }

                float bright = twinkleStep == 0 ? 0.30f : twinkleStep == 1 ? 0.65f : 1f;
                uint baseCol = n > 0.965f
                    ? pal.Moon
                    : n > 0.925f
                        ? Blend.Lerp(pal.Moon, pal.WaveRim, 0.55f)
                        : Blend.Lerp(pal.WaveRim, pal.SkyBand5, 0.35f);
                float f = Math.Clamp((0.40f + (0.60f * bright)) * (0.50f + (0.50f * partK)) * layerK, 0f, 1f);
                uint col = Blend.Lerp(pal.SkyBand4, baseCol, f);
                FillBlock(canvas, gx, gy, size, size, col);
                if (size == 2 && n > 0.985f)
                {
                    FillBlock(canvas, gx, gy, 1, 1, pal.LanternCore);
                }
            }
        }

        for (int i = 0; i < HeroStars.Length; i++)
        {
            (float sx, float sy, float size, float phase) = HeroStars[i];
            int cx = X(w, sx);
            int cy = Y(h, sy);
            int dx = cx - moonCx;
            int dy = cy - moonCy;
            if ((dx * dx) + (dy * dy) < clearR * clearR || keep.Hits(new Rect(cx - 4, cy - 4, 9, 9)))
            {
                continue;
            }

            float pulseF;
            if (reduced)
            {
                pulseF = 1f;
            }
            else
            {
                float s = (MathF.Sin((t * 1.5f) + phase) * 0.5f) + 0.5f;
                int step = Math.Clamp((int)MathF.Floor((s * 3f) + 0.001f), 0, 2);
                pulseF = step == 0 ? 0.45f : step == 1 ? 0.72f : 1f;
            }

            float k = Math.Clamp((0.48f + (0.28f * particles)) * pulseF * (0.55f + (0.45f * partK)), 0f, 1f);
            uint col = Blend.Lerp(pal.SkyBand4, pal.Moon, Math.Clamp(0.40f + (0.60f * k), 0f, 1f));
            uint coreCol = Blend.Lerp(col, pal.LanternCore, k);
            int len = Math.Max(1, (int)MathF.Round(size * 0.8f));
            FillBlock(canvas, cx - len, cy, (len * 2) + 1, 1, col);
            FillBlock(canvas, cx, cy - len, 1, (len * 2) + 1, col);
            FillBlock(canvas, cx, cy, 1, 1, coreCol);
        }
    }

    private static void DrawHorizon(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int horizonY,
        float lightK)
    {
        int stripH = Math.Min(2, Math.Max(1, horizonY));
        uint strip = Blend.Lerp(pal.HorizonStrip, pal.WaveRim, 0.25f + (0.25f * lightK));
        Shapes.FillRect(canvas, new Rect(0, horizonY - stripH, w, stripH), strip);
        uint line = Blend.Lerp(pal.WaveRim, pal.HorizonStrip, 0.25f);
        Shapes.FillRect(canvas, new Rect(0, horizonY - 1, w, 1), line);

        FillFractionPolygon(canvas, HeadlandPoints, w, h, 0, Ink);
        FillFractionPolygon(canvas, HeadlandPoints, w, h, 1, pal.HarborSilhouette);
        StrokeFractionPolyline(
            canvas,
            HeadlandPoints,
            w,
            h,
            Blend.Lerp(pal.HarborSilhouette, pal.WaveRim, 0.55f + (0.25f * lightK)),
            1f);

        uint blockRim = Blend.Lerp(pal.HarborSilhouette, pal.HorizonStrip, 0.55f + (0.25f * lightK));
        for (int i = 0; i < HarborBlocks.Length; i++)
        {
            (float bx, float bw, float bTop) = HarborBlocks[i];
            int top = Y(h, bTop);
            int bxPx = X(w, bx);
            int bwPx = Math.Max(1, (int)(bw * w));
            int bhPx = Math.Max(1, horizonY - top);
            FillBlock(canvas, bxPx - 1, top - 1, bwPx + 2, bhPx + 2, Ink);
            FillBlock(canvas, bxPx, top, bwPx, bhPx, pal.HarborSilhouette);
            FillBlock(canvas, bxPx, top, bwPx, 1, blockRim);
        }

        int mastX = X(w, 0.870f);
        int mastTop = Y(h, 0.588f);
        int tramTop = Y(h, 0.592f);
        int boomEndX = X(w, 0.915f);
        int boomEndY = Y(h, 0.600f);
        int stayX = X(w, 0.910f);
        int stayBottom = Y(h, 0.626f);
        DrawPixelLine(canvas, mastX, mastTop, mastX, horizonY, Ink, 3);
        DrawPixelLine(canvas, mastX, mastTop, mastX, horizonY, pal.HarborSilhouette, 1);
        DrawPixelLine(canvas, mastX, tramTop, boomEndX, boomEndY, Ink, 3);
        DrawPixelLine(canvas, mastX, tramTop, boomEndX, boomEndY, pal.HarborSilhouette, 1);
        DrawPixelLine(canvas, stayX, boomEndY, stayX, stayBottom, Ink, 3);
        DrawPixelLine(canvas, stayX, boomEndY, stayX, stayBottom, pal.HarborSilhouette, 1);

        uint warm = Blend.Lerp(pal.HarnessAmber, pal.LanternCore, 0.25f + (0.45f * lightK));
        int lightY = Y(h, 0.586f);
        FillBlock(canvas, mastX - 1, lightY - 1, 3, 3, Ink);
        FillBlock(canvas, mastX, lightY, 1, 1, warm);
        DrawAmberDash(canvas, X(w, 0.814f), Y(h, 0.630f), 2, warm);
        DrawAmberDash(canvas, X(w, 0.908f), Y(h, 0.625f), 2, warm);
        DrawAmberDash(canvas, X(w, 0.944f), Y(h, 0.633f), 2, warm);
    }

    private static void DrawAmberDash(Canvas canvas, int x, int y, int width, uint color)
    {
        FillBlock(canvas, x, y + 1, width, 1, Ink);
        FillBlock(canvas, x, y, width, 1, color);
    }

    private static void DrawPixelLine(Canvas canvas, int x0, int y0, int x1, int y1, uint color, int thickness)
    {
        int dx = Math.Abs(x1 - x0);
        int sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0);
        int sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int t = Math.Max(1, thickness);
        int offset = t / 2;
        while (true)
        {
            FillBlock(canvas, x0 - offset, y0 - offset, t, t, color);
            if (x0 == x1 && y0 == y1)
            {
                break;
            }

            int e2 = 2 * err;
            if (e2 >= dy)
            {
                err += dy;
                x0 += sx;
            }

            if (e2 <= dx)
            {
                err += dx;
                y0 += sy;
            }
        }
    }

    private static void DrawSea(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int horizonY,
        int moonCx,
        in SceneKeepOuts keep,
        float t,
        bool reduced,
        float water,
        float waterK,
        float lightK,
        int bobLx)
    {
        int seaH = Math.Max(1, h - horizonY);
        uint sea0 = Blend.Lerp(pal.SeaSurface, pal.SkyHorizon, 0.50f);
        uint sea1 = Blend.Lerp(pal.SeaSurface, pal.SkyHorizon, 0.18f);
        uint sea2 = Blend.Lerp(pal.SeaSurface, pal.SeaDeep, 0.42f);
        uint sea3 = Blend.Lerp(pal.SeaSurface, pal.SeaDeep, 0.72f);
        uint sea4 = pal.SeaDeep;

        int sA = horizonY + (int)(seaH * 0.10f);
        int sB = horizonY + (int)(seaH * 0.28f);
        int sC = horizonY + (int)(seaH * 0.52f);
        int sD = horizonY + (int)(seaH * 0.78f);

        Shapes.FillRect(canvas, new Rect(0, horizonY, w, Math.Max(1, sA - horizonY)), sea0);
        Shapes.FillRect(canvas, new Rect(0, sA, w, Math.Max(1, sB - sA)), sea1);
        Shapes.FillRect(canvas, new Rect(0, sB, w, Math.Max(1, sC - sB)), sea2);
        Shapes.FillRect(canvas, new Rect(0, sC, w, Math.Max(1, sD - sC)), sea3);
        Shapes.FillRect(canvas, new Rect(0, sD, w, Math.Max(1, h - sD)), sea4);

        DitherSeam(canvas, 0, w, sA, sea0, sea1);
        DitherSeam(canvas, 0, w, sB, sea1, sea2);
        DitherSeam(canvas, 0, w, sC, sea2, sea3);
        DitherSeam(canvas, 0, w, sD, sea3, sea4);

        uint horizonLine = Blend.Lerp(pal.WaveRim, pal.SkyHorizon, 0.25f);
        FillDitherOverlayRect(canvas, 0, horizonY, w, Math.Max(1, Y(h, 0.012f)), horizonLine, 6);

        if (keep.Stack.Width > 0 && keep.Stack.Height > 0)
        {
            int pocketCx = keep.Stack.X + (keep.Stack.Width / 2);
            int pocketCy = keep.Stack.Y + (keep.Stack.Height / 2);
            int pocketRx = Math.Max(3, (keep.Stack.Width * 78) / 100);
            int pocketRy = Math.Max(2, (keep.Stack.Height * 72) / 100);
            FillEllipse(canvas, pocketCx, pocketCy, pocketRx, pocketRy, Alpha(pal.StackCalm, 0.22f));
            FillEllipse(canvas, pocketCx, pocketCy, Math.Max(2, (pocketRx * 72) / 100), Math.Max(2, (pocketRy * 72) / 100), Alpha(pal.StackCalm, 0.30f));
        }

        int pathCount = 12;
        for (int i = 0; i < pathCount; i++)
        {
            float f = i / (pathCount - 1f);
            int yy = Y(h, 0.652f + (f * 0.290f)) + bobLx;
            if (yy >= h)
            {
                break;
            }

            float n = Grain.Noise01(i, 7, 0xA11CEu);
            int segW = Math.Max(3, (int)MathF.Round((0.030f + (f * 0.075f) + (n * 0.020f)) * w));
            int cxp = moonCx + (int)MathF.Round((n - 0.5f) * (0.025f + (f * 0.055f)) * w);
            int segH = f < 0.45f ? 1 : 2;
            Rect dash = new(cxp - (segW / 2), yy, segW, segH);
            if (keep.Hits(dash))
            {
                continue;
            }

            float shimmer;
            if (reduced)
            {
                shimmer = 1f;
            }
            else
            {
                float s = 0.5f + (0.5f * MathF.Sin((t * 1.9f) + (i * 0.8f)));
                shimmer = s < 0.34f ? 0.35f : s < 0.67f ? 0.65f : 1f;
            }

            float fade = (0.35f + (0.65f * (1f - f))) * (0.45f + (0.55f * waterK)) * (0.55f + (0.45f * lightK));
            uint baseCol = n > 0.68f ? pal.Moon : n > 0.34f ? pal.WaveRim : Blend.Lerp(pal.Moon, pal.WaveRim, 0.45f);
            uint col = Blend.Lerp(Blend.Lerp(pal.SeaSurface, baseCol, 0.35f), baseCol, Math.Clamp(shimmer * fade * 1.35f, 0f, 1f));
            uint shadow = Blend.Lerp(Ink, pal.SeaDeep, 0.30f);
            FillBlock(canvas, dash.X, dash.Y + segH, dash.Width, 1, shadow);
            FillBlock(canvas, dash.X, dash.Y, dash.Width, segH, col);
            if (f > 0.40f)
            {
                int coreW = Math.Max(1, dash.Width / 2);
                FillBlock(canvas, dash.X + (dash.Width / 4), dash.Y, coreW, 1, Blend.Lerp(col, pal.LanternCore, 0.45f));
            }
        }

        int stepX = Math.Max(6, w / 52);
        int stepY = Math.Max(4, h / 34);
        uint glintInk = Blend.Lerp(Ink, pal.SeaDeep, 0.25f);
        for (int gy = Y(h, 0.655f); gy < h; gy += stepY)
        {
            for (int gx = stepX / 2; gx < w; gx += stepX)
            {
                float n = Grain.Noise01(gx, gy, 0x5EAu);
                if (n < 0.86f)
                {
                    continue;
                }

                int len = Math.Max(2, (int)MathF.Round((0.012f + (n * 0.030f)) * w));
                int bob = reduced ? 0 : (int)MathF.Round(MathF.Sin((gy * 0.5f) + t) * 1.2f);
                Rect glint = new(gx, gy + bob, len, 2);
                if (keep.Hits(glint))
                {
                    continue;
                }

                float shimmer;
                if (reduced)
                {
                    shimmer = 1f;
                }
                else
                {
                    float s = MathF.Sin((t * 1.7f) + (n * 31f));
                    shimmer = s < -0.33f ? 0.35f : s < 0.33f ? 0.65f : 1f;
                }

                float k = Clamp01(shimmer * waterK * (0.55f + (0.45f * lightK)));
                uint baseGlint = n > 0.965f
                    ? pal.WaveRim
                    : n > 0.915f
                        ? pal.WaveOuter
                        : pal.WaveInner;
                uint col = Blend.Lerp(pal.SeaDeep, baseGlint, 0.35f + (0.65f * k));
                FillBlock(canvas, gx, gy + bob + 1, len, 1, glintInk);
                FillBlock(canvas, gx, gy + bob, len, 1, col);
            }
        }

        float phase = t * 0.8f;
        float amp = 0.012f * (0.55f + (0.45f * water));
        uint rim = Blend.Lerp(Blend.Lerp(pal.WaveRim, pal.SeaSurface, 0.35f), pal.WaveRim, waterK);
        uint outer = Blend.Lerp(Blend.Lerp(pal.WaveOuter, pal.SeaSurface, 0.30f), pal.WaveOuter, waterK);
        uint inner = Blend.Lerp(Blend.Lerp(pal.WaveInner, pal.SeaDeep, 0.35f), pal.WaveInner, waterK);
        DrawCrestLine(canvas, pal, w, h, -0.04f, 0.33f, 0.668f, amp * 0.55f, phase * 0.6f, rim, 1, 5, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, -0.03f, 0.33f, 0.736f, amp * 0.80f, (phase * 0.75f) + 0.6f, outer, 2, 7, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, 0.66f, 1.04f, 0.665f, amp * 0.55f, (phase * 0.5f) + 1.1f, rim, 1, 5, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, 0.66f, 1.04f, 0.722f, amp, phase + 0.7f, outer, 2, 7, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, 0.68f, 1.04f, 0.792f, amp * 1.2f, (phase * 1.15f) + 2.1f, rim, 1, 6, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, 0.64f, 1.04f, 0.862f, amp * 1.3f, (phase * 0.9f) + 3.2f, inner, 2, 7, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, 0.05f, 0.95f, 0.938f, amp * 1.4f, (phase * 1.05f) + 0.4f, outer, 2, 8, bobLx, keep);
        DrawCrestLine(canvas, pal, w, h, 0.02f, 0.98f, 0.972f, amp * 1.5f, (phase * 0.8f) + 2.6f, inner, 2, 8, bobLx, keep);
    }

    private static void DrawCrestLine(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        float x0,
        float x1,
        float yFrac,
        float ampFrac,
        float phase,
        uint color,
        int thickness,
        int segmentBlocks,
        int yOffsetPx,
        in SceneKeepOuts keep)
    {
        DrawChunkyWave(canvas, w, h, x0, x1, yFrac + 0.006f, ampFrac, phase, Ink, thickness, segmentBlocks, yOffsetPx, keep, 0);
        DrawChunkyWave(canvas, w, h, x0, x1, yFrac, ampFrac, phase, color, thickness, segmentBlocks, yOffsetPx, keep, 0);
        uint highlight = Blend.Lerp(color, pal.Foam, 0.45f);
        DrawChunkyWave(canvas, w, h, x0, x1, yFrac - 0.006f, ampFrac * 0.70f, phase + 0.4f, highlight, 1, segmentBlocks, yOffsetPx, keep, 2);
    }

    private static void DrawChunkyWave(
        Canvas canvas,
        int w,
        int h,
        float x0,
        float x1,
        float yFrac,
        float ampFrac,
        float phase,
        uint color,
        int thickness,
        int segmentBlocks,
        int yOffsetPx,
        in SceneKeepOuts keep,
        int dashEvery)
    {
        int startX = X(w, x0);
        int endX = X(w, x1);
        int totalW = endX - startX;
        if (totalW <= 0)
        {
            return;
        }

        int seg = Math.Max(2, segmentBlocks);
        int count = Math.Max(1, (totalW + seg - 1) / seg);
        int prevY = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            if (dashEvery > 0 && (i % dashEvery) != 0)
            {
                prevY = int.MinValue;
                continue;
            }

            int sx = startX + (i * seg);
            int ex = Math.Min(endX, sx + seg + 1);
            if (ex <= sx)
            {
                break;
            }

            float f = x0 + ((x1 - x0) * (i / (float)Math.Max(1, count - 1)));
            float yy = yFrac
                + (ampFrac * MathF.Sin((f * 11.5f) + phase))
                + (ampFrac * 0.45f * MathF.Sin((f * 23f) - (phase * 0.7f)));
            int y = Y(h, yy) + yOffsetPx;
            Rect part = new(sx, y, ex - sx, thickness);
            if (keep.Hits(part))
            {
                prevY = int.MinValue;
                continue;
            }

            if (prevY != int.MinValue && prevY != y)
            {
                int top = Math.Min(prevY, y);
                int bot = Math.Max(prevY, y) + thickness;
                Rect link = new Rect(sx - 1, top, thickness + 1, bot - top);
                if (!keep.Hits(link))
                {
                    FillBlock(canvas, link.X, link.Y, link.Width, link.Height, color);
                }
            }

            FillBlock(canvas, sx, y, ex - sx, thickness, color);
            prevY = y;
        }
    }

    private static void DrawRock(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int glowStep,
        float lightK)
    {
        FillFractionPolygon(canvas, RockOuterPoints, w, h, 0, Ink);
        FillFractionPolygon(canvas, RockOuterPoints, w, h, 1, RockDark);
        FillFractionPolygon(canvas, RockMidPoints, w, h, 0, RockMid);
        FillFractionPolygon(canvas, RockLitPoints, w, h, 0, RockLit);

        uint warmA = Blend.Lerp(RockMid, pal.LanternGlassBottom, 0.28f + (0.04f * glowStep));
        uint warmB = Blend.Lerp(RockLit, pal.LanternGlassMid, 0.26f + (0.06f * glowStep));
        FillDitherFractionPolygon(canvas, RockWarmFacePoints, w, h, warmA, warmB, 0.25f);
        FillFractionPolygon(canvas, RockShadowPoints, w, h, 0, RockShadow);

        StrokeFractionPolyline(canvas, RockOuterPoints, w, h, Ink, 1.5f);
        int rimW = lightK >= 0.78f ? 2 : 1;
        StrokeFractionPolyline(
            canvas,
            RockRimPoints,
            w,
            h,
            Blend.Lerp(pal.WaveRim, pal.SkyHorizon, 0.10f + (0.20f * lightK)),
            rimW);
        StrokeFractionPolyline(
            canvas,
            RockInnerRimPoints,
            w,
            h,
            Blend.Lerp(pal.WaveRim, pal.Moon, 0.35f + (0.25f * lightK)),
            1f);
        StrokeFractionPolyline(canvas, RockCreaseA, w, h, Ink, 1f);
        StrokeFractionPolyline(canvas, RockCreaseB, w, h, Ink, 1f);
        StrokeFractionPolyline(canvas, RockCreaseC, w, h, Blend.Lerp(RockMid, pal.SealMid, 0.35f), 1f);

        uint dash = Blend.Lerp(pal.MoonHalo, pal.WaveRim, 0.35f + (0.30f * lightK));
        int dashW1 = Math.Max(2, (int)MathF.Round(0.030f * w));
        FillBlock(canvas, X(w, 0.120f), Y(h, 0.834f), dashW1, 1, dash);
        int dashW2 = Math.Max(2, (int)MathF.Round(0.036f * w));
        FillBlock(canvas, X(w, 0.272f), Y(h, 0.821f), dashW2, 1, dash);
    }

    private static void DrawFoam(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        float t,
        bool reduced,
        float water,
        float waterK,
        int bobLx,
        in SceneKeepOuts keep)
    {
        float phase = t * 1.2f;
        uint ink = Ink;
        uint waveInner = Blend.Lerp(Blend.Lerp(pal.WaveInner, pal.SeaDeep, 0.30f), pal.WaveInner, waterK);
        uint foam = Blend.Lerp(pal.FoamShade, pal.Foam, 0.55f + (0.35f * waterK));
        uint foamHi = Blend.Lerp(pal.Foam, pal.LanternCore, 0.35f);
        DrawChunkyWave(canvas, w, h, -0.06f, 0.38f, 0.918f, 0.010f, phase + 2f, ink, 3, 6, bobLx, keep, 0);
        DrawChunkyWave(canvas, w, h, -0.06f, 0.38f, 0.913f, 0.010f, phase + 2f, waveInner, 2, 6, bobLx, keep, 0);
        DrawChunkyWave(canvas, w, h, -0.06f, 0.38f, 0.902f, 0.008f, phase, ink, 2, 7, bobLx, keep, 0);
        DrawChunkyWave(canvas, w, h, -0.06f, 0.38f, 0.898f, 0.008f, phase, foam, 2, 7, bobLx, keep, 0);
        DrawChunkyWave(canvas, w, h, 0.02f, 0.35f, 0.889f, 0.006f, phase + 1.3f, foamHi, 1, 6, bobLx, keep, 2);

        for (int i = 0; i < FoamBlobs.Length; i++)
        {
            (float fx, float fy, float fr) = FoamBlobs[i];
            float lap = reduced ? 0f : MathF.Sin((t * 1.8f) + (i * 1.1f));
            float drift = reduced ? 0f : MathF.Sin((t * 1.1f) + (i * 0.9f));
            int cx = X(w, fx) + (int)MathF.Round(drift * 0.0025f * w);
            int cy = Y(h, fy) + bobLx + (int)MathF.Round(lap * 1.6f);
            int rx = Math.Max(2, (int)MathF.Round(fr * w));
            int ry = Math.Max(1, (int)MathF.Round(fr * w * 0.48f));
            Rect bounds = new(cx - rx - 1, cy - ry - 1, (rx + 1) * 2, (ry + 1) * 2);
            if (keep.Hits(bounds))
            {
                continue;
            }

            float pulse = reduced ? 1f : MathF.Sin((t * 1.8f) + (i * 1.5f)) > 0f ? 1f : 0.72f;
            uint body = Blend.Lerp(pal.FoamShade, pal.Foam, pulse);
            uint shade = Blend.Lerp(pal.FoamShade, pal.WaveInner, 0.25f);
            FillEllipse(canvas, cx, cy, rx + 1, ry + 1, ink);
            FillEllipse(canvas, cx, cy, rx, ry, shade);
            FillEllipse(canvas, cx - (rx * 0.12f), cy - (ry * 0.25f), Math.Max(1f, rx * 0.72f), Math.Max(1f, ry * 0.65f), body);
            int hiW = Math.Max(1, (rx * 3) / 5);
            FillBlock(canvas, cx - (hiW / 2), cy - ry, hiW, 1, Blend.Lerp(pal.LanternCore, foamHi, 0.25f));
        }
    }

    private static void DrawLantern(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        float t,
        bool reduced,
        int glowStep,
        float lightK,
        float waterK)
    {
        int lx = X(w, 0.046f);
        int glassHalf = Math.Max(2, (int)MathF.Round(0.0135f * w));
        int glassLeft = lx - glassHalf;
        int glassRight = lx + glassHalf;
        int glassW = Math.Max(4, glassRight - glassLeft);
        int capTop = Y(h, 0.660f);
        int glassTop = Y(h, 0.688f);
        int glassBottom = Y(h, 0.762f);
        int glassH = Math.Max(4, glassBottom - glassTop);
        int postTop = Y(h, 0.760f);
        int postBottom = Y(h, 0.830f);

        int haloCy = glassTop + (glassH / 2);
        int haloOuter = Math.Max(3, (int)MathF.Round(0.145f * w));
        int haloMid = Math.Max(2, (int)MathF.Round(0.088f * w));
        int haloInner = Math.Max(2, (int)MathF.Round(0.048f * w));
        float haloA = (0.84f + (0.08f * glowStep)) * lightK;
        uint haloOuterCol = Alpha(pal.LanternHalo, 0.12f * haloA);
        uint haloMidCol = Alpha(pal.LanternHalo, 0.20f * haloA);
        uint haloInnerCol = Alpha(pal.LanternCore, 0.28f * haloA);
        FillDitherAnnulus(canvas, lx, haloCy, haloOuter, haloOuter + 2, haloOuterCol, 3);
        FillAnnulus(canvas, lx, haloCy, haloMid, haloOuter, haloOuterCol);
        FillAnnulus(canvas, lx, haloCy, haloInner, haloMid, haloMidCol);
        Shapes.FillCircle(canvas, lx, haloCy, haloInner, haloInnerCol);

        int postH = Math.Max(2, postBottom - postTop);
        int postW = Math.Max(2, (int)MathF.Round(0.009f * w));
        int footW = Math.Max(postW + 4, (int)MathF.Round(0.032f * w));
        int footH = Math.Max(2, (int)MathF.Round(0.016f * h));
        int footY = Y(h, 0.814f);
        uint frame = Blend.Lerp(pal.LanternFrame, Ink, 0.08f);
        uint frameLight = Blend.Lerp(pal.LanternFrame, 0xFF4C7080u, 0.70f);

        FillBlock(canvas, lx - (footW / 2) - 1, footY - 1, footW + 2, footH + 2, Ink);
        FillBlock(canvas, lx - (footW / 2), footY, footW, footH, pal.LanternFrame);
        FillBlock(canvas, lx - (footW / 2), footY, footW, 1, frameLight);
        FillBlock(canvas, lx - (postW / 2) - 1, postTop, postW + 2, postH, Ink);
        FillBlock(canvas, lx - (postW / 2), postTop, postW, postH, pal.LanternFrame);
        int edgeW = Math.Max(1, postW / 4);
        FillBlock(canvas, lx - (postW / 2), postTop, edgeW, postH, frameLight);

        int plateW = Math.Max(glassW + 6, (int)MathF.Round(0.042f * w));
        int plateH = Math.Max(2, (int)MathF.Round(0.014f * h));
        int plateY = postTop - (plateH / 2);
        FillBlock(canvas, lx - (plateW / 2) - 1, plateY - 1, plateW + 2, plateH + 2, Ink);
        FillBlock(canvas, lx - (plateW / 2), plateY, plateW, plateH, pal.LanternFrame);
        FillBlock(canvas, lx - (plateW / 2), plateY, plateW, 1, frameLight);

        FillBlock(canvas, glassLeft - 1, glassTop - 1, glassW + 2, glassH + 2, Ink);
        int glassBand = Math.Max(1, glassH / 3);
        int midY = glassTop + glassBand;
        int midH = Math.Max(1, glassH - (glassBand * 2));
        FillBlock(canvas, glassLeft, glassTop, glassW, glassBand, pal.LanternGlassTop);
        FillBlock(canvas, glassLeft, midY, glassW, midH, pal.LanternGlassMid);
        int bottomY = Math.Max(midY + midH, glassBottom - glassBand);
        FillBlock(canvas, glassLeft, bottomY, glassW, Math.Max(1, glassBottom - bottomY), pal.LanternGlassBottom);
        DitherSeam(canvas, glassLeft, glassW, midY, pal.LanternGlassTop, pal.LanternGlassMid);
        DitherSeam(canvas, glassLeft, glassW, bottomY, pal.LanternGlassMid, pal.LanternGlassBottom);

        int coreW = Math.Max(2, (glassW * 46) / 100);
        int corePad = Math.Max(1, glassH / 10);
        int coreH = Math.Max(2, glassH - (corePad * 2));
        uint coreColor = glowStep >= 2
            ? pal.LanternCore
            : glowStep == 1
                ? Blend.Lerp(pal.LanternCore, pal.LanternGlassMid, 0.18f)
                : Blend.Lerp(pal.LanternCore, pal.LanternGlassMid, 0.35f);
        FillBlock(canvas, lx - (coreW / 2), glassTop + corePad, coreW, coreH, coreColor);
        if (coreW >= 3)
        {
            FillBlock(canvas, lx - (coreW / 2) + 1, glassTop + corePad + 1, 1, Math.Max(1, coreH - 2), 0xFFFFFBEAu);
        }

        int barW = Math.Max(1, (int)MathF.Round(0.003f * w));
        FillBlock(canvas, glassLeft, glassTop, barW, glassH, frame);
        FillBlock(canvas, glassLeft + glassW - barW, glassTop, barW, glassH, frame);
        FillBlock(canvas, glassLeft, glassBottom - barW, glassW, barW, frame);
        int guardY = glassTop + ((glassH * 55) / 100);
        FillBlock(canvas, glassLeft, guardY, glassW, 1, Blend.Lerp(pal.LanternFrame, pal.LanternGlassBottom, 0.55f));

        int shineW = Math.Max(1, glassW / 10);
        FillBlock(canvas, glassLeft + barW + shineW, glassTop + (glassH / 8), shineW, Math.Max(1, glassH / 2), 0xFFFFFBEAu);

        Span<ShapePoint> capInk = stackalloc ShapePoint[4];
        Span<ShapePoint> cap = stackalloc ShapePoint[4];
        int capW = Math.Max(glassW + 4, (int)MathF.Round(0.036f * w));
        int capTopW = Math.Max(3, (capW * 58) / 100);
        capInk[0] = new ShapePoint(lx - (capW / 2) - 1, glassTop + 1);
        capInk[1] = new ShapePoint(lx + (capW / 2) + 1, glassTop + 1);
        capInk[2] = new ShapePoint(lx + (capTopW / 2) + 1, capTop - 1);
        capInk[3] = new ShapePoint(lx - (capTopW / 2) - 1, capTop - 1);
        cap[0] = new ShapePoint(lx - (capW / 2), glassTop);
        cap[1] = new ShapePoint(lx + (capW / 2), glassTop);
        cap[2] = new ShapePoint(lx + (capTopW / 2), capTop);
        cap[3] = new ShapePoint(lx - (capTopW / 2), capTop);
        Shapes.FillPolygon(canvas, capInk, Ink);
        Shapes.FillPolygon(canvas, cap, pal.LanternFrame);
        FillBlock(canvas, glassLeft - barW, glassTop - barW, glassW + (barW * 2), barW, frame);
        int capHiStart = lx - (capTopW / 2) + Math.Max(1, barW);
        int capHiEnd = lx + (capTopW / 2) - Math.Max(1, barW);
        if (capHiEnd >= capHiStart)
        {
            DrawPixelLine(canvas, capHiStart, capTop + 1, capHiEnd, capTop + 1, 0xFF4C7080u, 1);
        }

        int ringR = Math.Max(2, (int)MathF.Round(0.010f * w));
        int ringW = Math.Max(1, (int)MathF.Round(0.0025f * w));
        int ringCy = capTop - ringR;
        Shapes.StrokeCircle(canvas, lx, ringCy, ringR + 1, Ink, ringW + 2);
        Shapes.StrokeCircle(canvas, lx, ringCy, ringR, pal.LanternFrame, ringW);
        if (ringR - ringW >= 1)
        {
            Shapes.StrokeCircle(canvas, lx, ringCy, Math.Max(1, ringR - ringW), 0xFF4C7080u, 1);
        }

        uint inkShadow = Blend.Lerp(Ink, pal.SeaDeep, 0.25f);
        for (int i = 0; i < 3; i++)
        {
            int yy = Y(h, 0.944f + (i * 0.017f));
            if (yy >= h)
            {
                break;
            }

            int len = Math.Max(2, (int)((0.018f + (i * 0.010f)) * w));
            int shimmerStep;
            if (reduced)
            {
                shimmerStep = 2;
            }
            else
            {
                float s = (MathF.Sin((t * 1.5f) + i) * 0.5f) + 0.5f;
                shimmerStep = Math.Clamp((int)MathF.Floor((s * 3f) + 0.001f), 0, 2);
            }

            int shift = reduced ? 0 : (int)MathF.Round(MathF.Sin((t * 0.9f) + (i * 1.7f)) * 0.004f * w);
            float shimmerK = (shimmerStep == 0 ? 0.15f : shimmerStep == 1 ? 0.35f : 0.55f) * (0.50f + (0.50f * waterK));
            uint dashColor = Blend.Lerp(pal.LanternGlassBottom, pal.LanternCore, Math.Clamp(shimmerK, 0f, 1f));
            FillBlock(canvas, lx - (len / 2) + shift, yy + 1, len, 1, inkShadow);
            FillBlock(canvas, lx - (len / 2) + shift, yy, len, 1, dashColor);
        }
    }

    private static void DrawAmbient(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        float t,
        bool reduced,
        float particles,
        float partK,
        int glowStep,
        float lightK,
        float sprayPhase,
        int block,
        Rect stackPx,
        Rect logoPx,
        Rect hintsPx)
    {
        int lw = Math.Max(1, (w + block - 1) / block);
        int lh = Math.Max(1, (h + block - 1) / block);
        int size = Math.Max(1, block);
        int lx = X(lw, 0.046f);
        int glassTop = Y(lh, 0.688f);
        float glowF = glowStep >= 2 ? 1f : glowStep == 1 ? 0.93f : 0.86f;
        for (int i = 0; i < 4; i++)
        {
            float cycle = reduced ? 0.18f + (i * 0.20f) : (((t * 0.16f) + (i * 0.25f)) % 1f);
            float wob = reduced ? 0f : MathF.Sin((t * 1.4f) + (i * 2.1f));
            int px = lx + (int)MathF.Round(wob * 0.018f * lw) + (int)MathF.Round((Grain.Noise01(i, 3, 0xE4B5u) - 0.5f) * 0.030f * lw);
            int py = glassTop - (int)MathF.Round(cycle * 0.085f * lh);
            float alpha = Clamp01((1f - cycle) * 0.65f * (0.35f + (0.65f * particles)) * glowF * lightK);
            byte a = alpha > 0.45f ? (byte)230 : alpha > 0.22f ? (byte)165 : alpha > 0.08f ? (byte)105 : (byte)0;
            if (a == 0)
            {
                continue;
            }

            Rect r = new(px * block, py * block, size, size);
            if (Overlaps(r, stackPx) || Overlaps(r, logoPx) || Overlaps(r, hintsPx))
            {
                continue;
            }

            Shapes.FillRect(canvas, r, Blend.WithAlpha(pal.LanternCore, a));
        }

        for (int i = 0; i < SprayPoints.Length; i++)
        {
            (float sx, float sy) = SprayPoints[i];
            float rise = reduced ? 0f : ((sprayPhase + (i * 0.19f)) % 1f);
            float dir = (i & 1) == 0 ? -1f : 1f;
            int px = X(lw, sx) + (int)MathF.Round(rise * 0.012f * lw * dir);
            int py = Y(lh, sy) - (int)MathF.Round(rise * 0.030f * lh);
            float alpha = Clamp01((1f - rise) * 0.75f * (0.35f + (0.65f * particles)) * partK);
            byte a = alpha > 0.45f ? (byte)225 : alpha > 0.22f ? (byte)160 : alpha > 0.08f ? (byte)100 : (byte)0;
            if (a == 0)
            {
                continue;
            }

            Rect r = new(px * block, py * block, size, size);
            if (Overlaps(r, stackPx) || Overlaps(r, logoPx) || Overlaps(r, hintsPx))
            {
                continue;
            }

            Shapes.FillRect(canvas, r, Blend.WithAlpha(pal.Foam, a));
        }
    }

    private void DrawMascot(Canvas canvas, WelcomeSceneFrame frame, int w, int h, Rect stackPx)
    {
        Rect dest = GetMascotPixelRect(w, h);
        float timeSec = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        MascotHiResScene mascotScene = new(
            MascotCandidateId.HarborSeal,
            frame.MascotState,
            timeSec,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        _mascot.Render(canvas, mascotScene, dest, stackPx);
    }

    private static void Upscale(Canvas source, Canvas destination, int block)
    {
        int sw = source.Width;
        int sh = source.Height;
        int dw = destination.Width;
        int dh = destination.Height;
        Span<uint> src = source.Pixels;
        Span<uint> dst = destination.Pixels;
        for (int y = 0; y < dh; y++)
        {
            int sy = Math.Min(sh - 1, y / block);
            int sourceRow = sy * sw;
            int destRow = y * dw;
            int x = 0;
            for (int lx = 0; lx < sw && x < dw; lx++)
            {
                uint color = src[sourceRow + lx];
                int run = Math.Min(block, dw - x);
                dst.Slice(destRow + x, run).Fill(color);
                x += run;
            }
        }
    }

    private static Rect ToLogicalRect(Rect px, int block, int width, int height)
    {
        int x0 = Math.Clamp(px.X / block, 0, Math.Max(0, width - 1));
        int y0 = Math.Clamp(px.Y / block, 0, Math.Max(0, height - 1));
        int x1 = Math.Clamp((px.Right + block - 1) / block, x0 + 1, width);
        int y1 = Math.Clamp((px.Bottom + block - 1) / block, y0 + 1, height);
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    private static void FillBlock(Canvas canvas, int x, int y, int width, int height, uint color)
    {
        if (width <= 0 || height <= 0 || (color >> 24) == 0)
        {
            return;
        }

        Shapes.FillRect(canvas, new Rect(x, y, width, height), color);
    }

    private static void FillFractionPolygon(Canvas canvas, ReadOnlySpan<ShapePoint> frac, int w, int h, int yOffsetPx, uint color)
    {
        if (frac.Length < 3 || frac.Length > 32)
        {
            return;
        }

        Span<ShapePoint> pts = stackalloc ShapePoint[32];
        for (int i = 0; i < frac.Length; i++)
        {
            pts[i] = new ShapePoint(X(w, frac[i].X), Y(h, frac[i].Y) + yOffsetPx);
        }

        Shapes.FillPolygon(canvas, pts[..frac.Length], color);
    }

    private static void StrokeFractionPolyline(Canvas canvas, ReadOnlySpan<ShapePoint> frac, int w, int h, uint color, float width)
    {
        if (frac.Length > 32)
        {
            return;
        }

        Span<ShapePoint> pts = stackalloc ShapePoint[32];
        for (int i = 0; i < frac.Length; i++)
        {
            pts[i] = new ShapePoint(X(w, frac[i].X), Y(h, frac[i].Y));
        }

        Shapes.StrokePolyline(canvas, pts[..frac.Length], color, width);
    }

    private static void DitherSeam(Canvas canvas, int x, int width, int y, uint upper, uint lower)
    {
        FillDitherRow(canvas, x, width, y - 1, upper, lower, 4);
        FillDitherRow(canvas, x, width, y, lower, upper, 4);
    }

    private static void FillDitherRow(Canvas canvas, int x, int width, int y, uint baseColor, uint altColor, int threshold16)
    {
        if (width <= 0 || threshold16 <= 0 || (uint)y >= (uint)canvas.Height)
        {
            return;
        }

        Rect bounds = new Rect(x, y, width, 1).Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        int row = bounds.Y * canvasW;
        bool opaque = (baseColor >> 24) == 0xFFu && (altColor >> 24) == 0xFFu;
        for (int px = bounds.X; px < bounds.Right; px++)
        {
            uint color = Dither.Bayer4(px, bounds.Y) < threshold16 ? altColor : baseColor;
            int index = row + px;
            if (opaque)
            {
                pixels[index] = color;
            }
            else
            {
                canvas.Plot(px, bounds.Y, color);
            }
        }
    }

    private static void FillDitherOverlayRect(
        Canvas canvas,
        int x,
        int y,
        int width,
        int height,
        uint color,
        int threshold16)
    {
        if (width <= 0 || height <= 0 || threshold16 <= 0 || (color >> 24) == 0)
        {
            return;
        }

        Rect bounds = new Rect(x, y, width, height).Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        bool opaque = (color >> 24) == 0xFFu;
        for (int py = bounds.Y; py < bounds.Bottom; py++)
        {
            int row = py * canvasW;
            for (int px = bounds.X; px < bounds.Right; px++)
            {
                if (Dither.Bayer4(px, py) < threshold16)
                {
                    int index = row + px;
                    if (opaque)
                    {
                        pixels[index] = color;
                    }
                    else
                    {
                        canvas.Plot(px, py, color);
                    }
                }
            }
        }
    }

    private static void FillAnnulus(Canvas canvas, int cx, int cy, int innerRadius, int outerRadius, uint color)
    {
        if (outerRadius <= innerRadius || outerRadius <= 0 || (color >> 24) == 0)
        {
            return;
        }

        long outer2 = (long)outerRadius * outerRadius;
        long inner2 = Math.Max(0, (long)innerRadius * innerRadius);
        int width = canvas.Width;
        int height = canvas.Height;
        int y0 = Math.Max(0, cy - outerRadius);
        int y1 = Math.Min(height - 1, cy + outerRadius);
        Span<uint> pixels = canvas.Pixels;
        bool opaque = (color >> 24) == 0xFFu;
        for (int py = y0; py <= y1; py++)
        {
            long dy = py - cy;
            long rem = outer2 - (dy * dy);
            if (rem < 0)
            {
                continue;
            }

            int maxDx = (int)Math.Sqrt(rem);
            while ((long)(maxDx + 1) * (maxDx + 1) <= rem)
            {
                maxDx++;
            }

            while ((long)maxDx * maxDx > rem)
            {
                maxDx--;
            }

            int px0 = Math.Max(0, cx - maxDx);
            int px1 = Math.Min(width - 1, cx + maxDx);
            int row = py * width;
            for (int px = px0; px <= px1; px++)
            {
                long dx = px - cx;
                long d2 = (dx * dx) + (dy * dy);
                if (d2 <= inner2)
                {
                    continue;
                }

                int index = row + px;
                if (opaque)
                {
                    pixels[index] = color;
                }
                else
                {
                    pixels[index] = Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static void FillDitherAnnulus(
        Canvas canvas,
        int cx,
        int cy,
        int innerRadius,
        int outerRadius,
        uint color,
        int threshold16)
    {
        if (outerRadius <= innerRadius || outerRadius <= 0 || threshold16 <= 0 || (color >> 24) == 0)
        {
            return;
        }

        int threshold = Math.Clamp(threshold16, 0, 16);
        long outer2 = (long)outerRadius * outerRadius;
        long inner2 = Math.Max(0, (long)innerRadius * innerRadius);
        int width = canvas.Width;
        int height = canvas.Height;
        int y0 = Math.Max(0, cy - outerRadius);
        int y1 = Math.Min(height - 1, cy + outerRadius);
        Span<uint> pixels = canvas.Pixels;
        bool opaque = (color >> 24) == 0xFFu;
        for (int py = y0; py <= y1; py++)
        {
            long dy = py - cy;
            long rem = outer2 - (dy * dy);
            if (rem < 0)
            {
                continue;
            }

            int maxDx = (int)Math.Sqrt(rem);
            while ((long)(maxDx + 1) * (maxDx + 1) <= rem)
            {
                maxDx++;
            }

            while ((long)maxDx * maxDx > rem)
            {
                maxDx--;
            }

            int px0 = Math.Max(0, cx - maxDx);
            int px1 = Math.Min(width - 1, cx + maxDx);
            int row = py * width;
            for (int px = px0; px <= px1; px++)
            {
                long dx = px - cx;
                long d2 = (dx * dx) + (dy * dy);
                if (d2 <= inner2 || Dither.Bayer4(px, py) >= threshold)
                {
                    continue;
                }

                int index = row + px;
                if (opaque)
                {
                    pixels[index] = color;
                }
                else
                {
                    pixels[index] = Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static void FillCircleOverlap(Canvas canvas, int cx, int cy, int r, int sx, int sy, int sr, uint color)
    {
        if (r <= 0 || sr <= 0)
        {
            return;
        }

        long r2 = (long)r * r;
        long sr2 = (long)sr * sr;
        int x0 = Math.Max(0, Math.Max(cx - r, sx - sr));
        int x1 = Math.Min(canvas.Width - 1, Math.Max(cx + r, sx + sr));
        int y0 = Math.Max(0, Math.Max(cy - r, sy - sr));
        int y1 = Math.Min(canvas.Height - 1, Math.Max(cy + r, sy + sr));
        for (int py = y0; py <= y1; py++)
        {
            for (int px = x0; px <= x1; px++)
            {
                long dx = px - cx;
                long dy = py - cy;
                if (((dx * dx) + (dy * dy)) > r2)
                {
                    continue;
                }

                long ex = px - sx;
                long ey = py - sy;
                if (((ex * ex) + (ey * ey)) <= sr2)
                {
                    canvas.Plot(px, py, color);
                }
            }
        }
    }

    private static void FillDitherFractionPolygon(
        Canvas canvas,
        ReadOnlySpan<ShapePoint> frac,
        int w,
        int h,
        uint colorA,
        uint colorB,
        float mix)
    {
        if (frac.Length < 3 || frac.Length > 32)
        {
            return;
        }

        Span<ShapePoint> pts = stackalloc ShapePoint[32];
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < frac.Length; i++)
        {
            float px = X(w, frac[i].X);
            float py = Y(h, frac[i].Y);
            pts[i] = new ShapePoint(px, py);
            minX = Math.Min(minX, px);
            minY = Math.Min(minY, py);
            maxX = Math.Max(maxX, px);
            maxY = Math.Max(maxY, py);
        }

        int x0 = Math.Max(0, (int)MathF.Floor(minX));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(0, (int)MathF.Floor(minY));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(maxY));
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        int threshold = (int)MathF.Round(Clamp01(mix) * 16f);
        ReadOnlySpan<ShapePoint> span = pts[..frac.Length];
        Span<float> xs = stackalloc float[32];
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        bool opaque = (colorA >> 24) == 0xFFu && (colorB >> 24) == 0xFFu;
        for (int py = y0; py <= y1; py++)
        {
            float fy = py + 0.5f;
            int count = 0;
            for (int i = 0, j = span.Length - 1; i < span.Length; j = i++)
            {
                ShapePoint a = span[i];
                ShapePoint b = span[j];
                if ((a.Y > fy) != (b.Y > fy))
                {
                    xs[count++] = a.X + (((fy - a.Y) / (b.Y - a.Y)) * (b.X - a.X));
                }
            }

            if (count == 0)
            {
                continue;
            }

            xs[..count].Sort();
            int row = py * canvasW;
            bool inside = (count & 1) == 1;
            int next = 0;
            for (int px = x0; px <= x1; px++)
            {
                float fx = px + 0.5f;
                while (next < count && !(fx < xs[next]))
                {
                    inside = !inside;
                    next++;
                }

                if (inside)
                {
                    uint color = Dither.Bayer4(px, py) < threshold ? colorB : colorA;
                    int index = row + px;
                    if (opaque)
                    {
                        pixels[index] = color;
                    }
                    else
                    {
                        canvas.Plot(px, py, color);
                    }
                }
            }
        }
    }

    private static void FillEllipse(Canvas canvas, float cx, float cy, float rx, float ry, uint color)
    {
        const int Steps = 24;
        Span<ShapePoint> pts = stackalloc ShapePoint[Steps];
        for (int i = 0; i < Steps; i++)
        {
            float a = (MathF.Tau * i) / Steps;
            pts[i] = new ShapePoint(cx + (MathF.Cos(a) * rx), cy + (MathF.Sin(a) * ry));
        }

        Shapes.FillPolygon(canvas, pts, color);
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

    private static uint Alpha(uint rgb, float alpha) =>
        Blend.WithAlpha(rgb, (byte)Math.Clamp((int)MathF.Round(Math.Clamp(alpha, 0f, 1f) * 255f), 0, 255));

    private static int SnapEven(int value) => (value / 2) * 2;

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

    private readonly record struct SceneKeepOuts(Rect Stack, Rect Logo, Rect Hints)
    {
        internal bool Hits(Rect rect) =>
            SealNightTideScene.Overlaps(rect, Stack)
            || SealNightTideScene.Overlaps(rect, Logo)
            || SealNightTideScene.Overlaps(rect, Hints);
    }
}
