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
/// Clean hi-bit painterly night tide: a starry layered sky with a large luminous
/// moon over a calm sea, a dark rounded rock/ice outcrop risen from the water on
/// the left with the Harbor Seal seated on its plateau as the single hero, and
/// one simple warm storm lantern on a post on the rock shoulder to its left.
/// Foam and tide lines lap at the rock base while gentle reflections and particles
/// animate. The root bakes in no text, logo, input, glitch, CRT or tear effects.
/// Keep-out rectangles use reference terminal cells (150 by 40); the centered
/// stack zone is columns 54-95, rows 26-34, kept flat dark water so the card and
/// caret stay readable.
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

    private static readonly (float Dx, float Dy, float Rx, float Ry)[] CloudPuffs =
    [
        (-0.78f, 0.10f, 0.36f, 0.52f),
        (-0.42f, -0.10f, 0.44f, 0.72f),
        (0.02f, -0.22f, 0.50f, 0.86f),
        (0.44f, -0.06f, 0.44f, 0.68f),
        (0.80f, 0.12f, 0.34f, 0.48f),
    ];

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
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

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
        int bobWavePx = (int)MathF.Round(bob * h * water);
        float lightK = 0.45f + (0.55f * light);
        float waterK = 0.45f + (0.55f * water);
        float partK = 0.35f + (0.65f * particles);
        float u = MathF.Max(0.5f, (w / 747f + h / 412f) * 0.5f);
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);

        int horizonY = Y(h, 0.640f);
        int moonCx = X(w, 0.236f);
        int moonCy = Y(h, 0.188f);
        int moonR = Math.Max(6, (int)(0.071f * w));

        DrawSky(canvas, pal, w, h, horizonY, lightK, t, frame.ReducedMotion, u);
        DrawStars(canvas, pal, w, h, moonCx, moonCy, moonR, stackPx, logoPx, t, frame.ReducedMotion, particles, partK, u);
        DrawMoon(canvas, pal, moonCx, moonCy, moonR, frame, lightK, u);
        DrawHorizon(canvas, pal, w, h, horizonY, lightK, u);
        DrawSea(canvas, pal, w, h, horizonY, moonCx, stackPx, logoPx, t, frame.ReducedMotion, water, waterK, lightK, bobWavePx, u);
        DrawRock(canvas, pal, w, h, glow, lightK, u);
        DrawFoam(canvas, pal, w, h, t, frame.ReducedMotion, water, waterK, bobWavePx, u);
        DrawLantern(canvas, pal, w, h, t, frame.ReducedMotion, glow, lightK, waterK, u);

        if (mascotI > 0f)
        {
            FillEllipse(canvas, X(w, 0.222f), Y(h, 0.821f), 0.128f * w, 0.016f * h, Alpha(0xFF020A12, 0.55f * mascotI));
        }

        ApplyBloom(canvas, w, h, lightK);

        // Whisper of grain across the root, with no rectangular seam.
        Grain.Apply(canvas, 0x6A17u, 0.009f);

        if (mascotI > 0f)
        {
            DrawMascot(canvas, frame, w, h, stackPx);
        }

        DrawAmbient(canvas, pal, w, h, t, frame.ReducedMotion, particles, partK, glow, lightK, SprayPhase(frame), u);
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
        float u)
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

        float drift = reduced ? 0f : MathF.Sin(t * 0.22f) * 0.018f;
        int bx = (int)MathF.Round(drift * w);
        int bandY1 = Y(h, 0.335f);
        int bandH1 = Math.Max(2, (int)(0.045f * h));
        uint bandCol1 = Alpha(pal.SkyBand3, 0.30f + (0.12f * lightK));
        FillStippleRect(canvas, bx, bandY1, w, bandH1, bandCol1, 0.30f);
        if (bx != 0)
        {
            FillStippleRect(canvas, bx - w, bandY1, w, bandH1, bandCol1, 0.30f);
        }

        int bandY2 = Y(h, 0.505f);
        int bandH2 = Math.Max(2, (int)(0.052f * h));
        uint bandCol2 = Alpha(pal.SkyBand5, 0.26f + (0.10f * lightK));
        int bx2 = -bx;
        FillStippleRect(canvas, bx2, bandY2, w, bandH2, bandCol2, 0.28f);
        if (bx2 != 0)
        {
            FillStippleRect(canvas, bx2 - w, bandY2, w, bandH2, bandCol2, 0.28f);
        }

        int hazeH = Math.Max(2, (int)(0.085f * h));
        int hazeY = horizonY - hazeH;
        uint hazeCol = Alpha(pal.HorizonStrip, 0.20f + (0.18f * lightK));
        FillStippleRect(canvas, 0, hazeY, w, hazeH / 2, hazeCol, 0.25f);
        FillStippleRect(canvas, 0, hazeY + (hazeH / 2), w, hazeH - (hazeH / 2), hazeCol, 0.42f);

        for (int i = 0; i < CloudBands.Length; i++)
        {
            (float cx01, float cy01, float cw01, float ch01, float ca) = CloudBands[i];
            float cloudDrift = reduced ? 0f : MathF.Sin((t * 0.09f) + (i * 1.7f)) * 0.009f;
            float cx = X(w, cx01 + cloudDrift);
            float cy = Y(h, cy01);
            float rx = MathF.Max(4f, 0.5f * cw01 * w);
            float ry = MathF.Max(3f, 0.5f * ch01 * h);
            DrawCelCloud(canvas, pal, cx, cy, rx, ry, ca, u);
        }
    }

    private static void DrawCelCloud(
        Canvas canvas,
        SealNightTidePalette pal,
        float cx,
        float cy,
        float rx,
        float ry,
        float alpha,
        float u)
    {
        float cloudA = Math.Clamp(0.52f + (Clamp01(alpha) * 0.55f), 0f, 0.92f);
        float inkW = MathF.Max(1.1f, 1.7f * u);
        uint ink = Alpha(Ink, Math.Clamp(cloudA * 0.85f, 0f, 1f));
        uint under = Alpha(Blend.Lerp(pal.SkyBand3, Ink, 0.42f), cloudA);
        uint main = Alpha(Blend.Lerp(pal.SkyBand4, pal.SkyBand5, 0.45f), cloudA * 0.92f);
        uint rim = Alpha(Blend.Lerp(pal.SkyHorizon, pal.MoonHalo, 0.32f), cloudA * 0.66f);

        for (int i = 0; i < CloudPuffs.Length; i++)
        {
            (float dx, float dy, float pRx, float pRy) = CloudPuffs[i];
            FillEllipse(canvas, cx + (dx * rx), cy + (dy * ry), (pRx * rx) + inkW, (pRy * ry) + inkW, ink);
        }

        for (int i = 0; i < CloudPuffs.Length; i++)
        {
            (float dx, float dy, float pRx, float pRy) = CloudPuffs[i];
            FillEllipse(canvas, cx + (dx * rx), cy + (dy * ry) + (ry * 0.10f), pRx * rx, pRy * ry, under);
        }

        for (int i = 0; i < CloudPuffs.Length; i++)
        {
            (float dx, float dy, float pRx, float pRy) = CloudPuffs[i];
            FillEllipse(canvas, cx + (dx * rx), cy + (dy * ry) - (ry * 0.20f), pRx * rx * 0.90f, pRy * ry * 0.78f, main);
        }

        for (int i = 1; i <= 3; i++)
        {
            (float dx, float dy, float pRx, float pRy) = CloudPuffs[i];
            FillEllipse(canvas, cx + (dx * rx) - (rx * 0.03f), cy + (dy * ry) - (ry * 0.46f),
                pRx * rx * 0.52f, pRy * ry * 0.34f, rim);
        }

        int capW = Math.Max(2, (int)MathF.Round(rx * 0.38f));
        int capH = Math.Max(1, (int)MathF.Round(1.4f * u));
        Shapes.FillCapsule(canvas, new Rect((int)MathF.Round(cx - (rx * 0.44f)), (int)MathF.Round(cy - (ry * 0.60f)), capW, capH), rim);
    }

    private static void DrawStars(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int moonCx,
        int moonCy,
        int moonR,
        Rect stackPx,
        Rect logoPx,
        float t,
        bool reduced,
        float particles,
        float partK,
        float u)
    {
        int stepX = Math.Max(6, w / 96);
        int stepY = Math.Max(6, h / 56);
        int clearR = (int)(moonR * 1.22f);
        int unit = Math.Max(1, (int)MathF.Round(u));
        int skyBottom = Y(h, 0.600f);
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

                if (stackPx.Contains(gx, gy) || logoPx.Contains(gx, gy))
                {
                    continue;
                }

                float mag = (n - 0.84f) / 0.16f;
                float twinkle = reduced ? 1f : 0.72f + (0.28f * MathF.Sin((t * 2.1f) + (n * 43f)));
                float alpha = (0.22f + (0.55f * mag)) * partK * Math.Clamp(twinkle, 0f, 1f);
                uint color = n > 0.965f
                    ? pal.Moon
                    : n > 0.925f
                        ? Blend.Lerp(pal.Moon, pal.WaveRim, 0.55f)
                        : Blend.Lerp(pal.WaveRim, pal.SkyBand5, 0.35f);
                int size = n > 0.955f ? Math.Min(5, 2 * unit) : unit;
                Shapes.FillRect(canvas, new Rect(gx, gy, size, size), Blend.WithAlpha(color, (byte)(Math.Clamp(alpha, 0f, 1f) * 255f)));
            }
        }

        for (int i = 0; i < HeroStars.Length; i++)
        {
            (float sx, float sy, float size, float phase) = HeroStars[i];
            int cx = X(w, sx);
            int cy = Y(h, sy);
            int dx = cx - moonCx;
            int dy = cy - moonCy;
            if ((dx * dx) + (dy * dy) < clearR * clearR || stackPx.Contains(cx, cy) || logoPx.Contains(cx, cy))
            {
                continue;
            }

            float pulse = reduced ? 1f : 0.70f + (0.30f * MathF.Sin((t * 1.5f) + phase));
            float alpha = Math.Clamp((0.48f + (0.28f * particles)) * pulse * (0.55f + (0.45f * partK)), 0f, 1f);
            int len = Math.Max(2, (int)MathF.Round(size * u));
            int thick = Math.Max(1, (int)MathF.Round(0.70f * u));
            uint col = Alpha(pal.Moon, alpha);
            Shapes.FillCapsule(canvas, new Rect(cx - len, cy - (thick / 2), (len * 2) + 1, thick), col);
            Shapes.FillCapsule(canvas, new Rect(cx - (thick / 2), cy - len, thick, (len * 2) + 1), col);
            Shapes.FillCircle(canvas, cx, cy, Math.Max(1, (int)MathF.Round(1.1f * u)), Alpha(pal.LanternCore, alpha));
        }
    }

    private void DrawMoon(
        Canvas canvas,
        SealNightTidePalette pal,
        int cx,
        int cy,
        int r,
        WelcomeSceneFrame frame,
        float lightK,
        float u)
    {
        float haloScale = MoonHaloScale(frame);
        uint haloRgb = pal.MoonHalo;
        int haloOuter = Math.Max(4, (int)(r * 2.9f * haloScale));
        int haloMid = Math.Max(4, (int)(r * 1.85f * haloScale));
        int haloInner = Math.Max(3, (int)(r * 1.25f * haloScale));
        FillStippleCircle(canvas, cx, cy, haloOuter, Alpha(haloRgb, 0.13f * lightK), 0.30f);
        FillStippleCircle(canvas, cx, cy, haloMid, Alpha(haloRgb, 0.18f * lightK), 0.42f);
        FillStippleCircle(canvas, cx, cy, haloInner, Alpha(0xFFFFF4D2u, 0.22f * lightK), 0.55f);

        int inkW = Math.Max(1, (int)MathF.Round(1.6f * u));
        Shapes.FillCircle(canvas, cx, cy, r + inkW, Ink);
        Shapes.FillCircle(canvas, cx, cy, r, pal.Moon);

        uint shade = Blend.Lerp(pal.Moon, pal.MoonCrater, 0.78f);
        FillCircleOverlap(canvas, cx, cy, r, cx + (int)(r * 0.58f), cy + (int)(r * 0.42f), Math.Max(2, (int)(r * 0.92f)), Blend.WithAlpha(shade, 220));
        FillCircleOverlap(canvas, cx, cy, r, cx + (int)(r * 0.74f), cy + (int)(r * 0.56f), Math.Max(2, (int)(r * 0.68f)), Blend.WithAlpha(shade, 240));

        uint crater = Blend.WithAlpha(pal.MoonCrater, 180);
        uint craterCore = Blend.WithAlpha(pal.MoonCrater, 110);
        Shapes.FillCircle(canvas, cx - (int)(r * 0.30f), cy - (int)(r * 0.25f), Math.Max(2, (int)(r * 0.16f)), crater);
        Shapes.FillCircle(canvas, cx + (int)(r * 0.22f), cy + (int)(r * 0.28f), Math.Max(2, (int)(r * 0.21f)), crater);
        Shapes.FillCircle(canvas, cx - (int)(r * 0.06f), cy + (int)(r * 0.44f), Math.Max(1, (int)(r * 0.11f)), craterCore);
        Shapes.FillCircle(canvas, cx + (int)(r * 0.38f), cy - (int)(r * 0.30f), Math.Max(1, (int)(r * 0.09f)), craterCore);
        Shapes.FillCircle(canvas, cx - (int)(r * 0.46f), cy + (int)(r * 0.12f), Math.Max(1, (int)(r * 0.08f)), craterCore);

        uint lit = Blend.Lerp(pal.Moon, pal.LanternCore, 0.72f);
        FillCircleOverlap(canvas, cx, cy, r, cx - (int)(r * 0.52f), cy - (int)(r * 0.52f), Math.Max(2, (int)(r * 0.98f)), Blend.WithAlpha(lit, 210));
        Shapes.StrokeCircle(canvas, cx, cy, Math.Max(1, r - Math.Max(1, inkW / 2)), Alpha(0xFFDDE9E4u, 0.35f + (0.25f * lightK)), 1);
    }

    private static void DrawHorizon(Canvas canvas, SealNightTidePalette pal, int w, int h, int horizonY, float lightK, float u)
    {
        int stripH = Math.Max(2, (int)(3f * u));
        uint stripA = Blend.Lerp(pal.HorizonStrip, pal.SkyHorizon, 0.35f);
        uint stripB = Blend.Lerp(pal.HorizonStrip, pal.WaveRim, 0.35f);
        FillDitherRect(canvas, 0, horizonY - stripH, w, stripH, stripA, stripB, 0.45f);
        Shapes.FillRect(canvas, new Rect(0, horizonY - Math.Max(1, (int)MathF.Round(u)), w, Math.Max(1, (int)MathF.Round(u))), Alpha(pal.WaveRim, 0.35f + (0.25f * lightK)));

        FillFractionPolygon(canvas, HeadlandPoints, w, h, 0, Ink);
        FillFractionPolygon(canvas, HeadlandPoints, w, h, 1, pal.HarborSilhouette);
        StrokeFractionPolyline(canvas, HeadlandPoints, w, h, Alpha(pal.WaveRim, 0.30f + (0.30f * lightK)), 1.2f * u);

        uint blockRim = Blend.Lerp(pal.HarborSilhouette, pal.HorizonStrip, 0.55f);
        for (int i = 0; i < HarborBlocks.Length; i++)
        {
            (float bx, float bw, float bTop) = HarborBlocks[i];
            int top = Y(h, bTop);
            int bwPx = Math.Max(1, (int)(bw * w));
            int bhPx = Math.Max(1, horizonY - top);
            Shapes.FillRect(canvas, new Rect(X(w, bx) - 1, top - 1, bwPx + 2, bhPx + 1), Ink);
            Shapes.FillRect(canvas, new Rect(X(w, bx), top, bwPx, bhPx), pal.HarborSilhouette);
            Shapes.FillRect(canvas, new Rect(X(w, bx), top, bwPx, Math.Max(1, (int)MathF.Round(1.2f * u))), Alpha(blockRim, 0.75f));
            FillStippleRect(canvas, X(w, bx), top + (bhPx / 3), bwPx, bhPx / 2, Alpha(pal.HorizonStrip, 0.20f), 0.25f);
        }

        int mastX = X(w, 0.870f);
        float mastW = MathF.Max(1f, 1.8f * u);
        Shapes.StrokeLine(canvas, new ShapePoint(mastX, horizonY), new ShapePoint(mastX, Y(h, 0.588f)), Ink, mastW + 1.6f);
        Shapes.StrokeLine(canvas, new ShapePoint(mastX, horizonY), new ShapePoint(mastX, Y(h, 0.588f)), pal.HarborSilhouette, mastW);
        Shapes.StrokeLine(canvas, new ShapePoint(mastX, Y(h, 0.592f)), new ShapePoint(X(w, 0.915f), Y(h, 0.600f)), Ink, mastW + 1.2f);
        Shapes.StrokeLine(canvas, new ShapePoint(mastX, Y(h, 0.592f)), new ShapePoint(X(w, 0.915f), Y(h, 0.600f)), pal.HarborSilhouette, mastW);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.910f), Y(h, 0.600f)), new ShapePoint(X(w, 0.910f), Y(h, 0.626f)), Ink, mastW + 1.2f);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.910f), Y(h, 0.600f)), new ShapePoint(X(w, 0.910f), Y(h, 0.626f)), pal.HarborSilhouette, mastW);

        uint warm = Alpha(pal.HarnessAmber, 0.85f * lightK);
        int dotR = Math.Max(1, (int)MathF.Round(1.4f * u));
        Shapes.FillCircle(canvas, mastX, Y(h, 0.586f), dotR + 1, Alpha(Ink, 0.8f));
        Shapes.FillCircle(canvas, mastX, Y(h, 0.586f), dotR, warm);
        FillDitherRect(canvas, X(w, 0.814f), Y(h, 0.630f), Math.Max(1, (int)(3f * u)), Math.Max(1, (int)(2f * u)), warm, Alpha(pal.LanternCore, 0.85f * lightK), 0.5f);
        FillDitherRect(canvas, X(w, 0.908f), Y(h, 0.625f), Math.Max(1, (int)(3f * u)), Math.Max(1, (int)(2f * u)), warm, Alpha(pal.LanternCore, 0.85f * lightK), 0.5f);
        FillDitherRect(canvas, X(w, 0.944f), Y(h, 0.633f), Math.Max(1, (int)(3f * u)), Math.Max(1, (int)(2f * u)), warm, Alpha(pal.LanternCore, 0.85f * lightK), 0.5f);
    }

    private static void DrawSea(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        int horizonY,
        int moonCx,
        Rect stackPx,
        Rect logoPx,
        float t,
        bool reduced,
        float water,
        float waterK,
        float lightK,
        int bobWavePx,
        float u)
    {
        int seaH = Math.Max(1, h - horizonY);
        uint sea0 = Blend.Lerp(pal.SeaSurface, pal.SkyHorizon, 0.42f);
        uint sea1 = Blend.Lerp(pal.SeaSurface, pal.SkyHorizon, 0.12f);
        uint sea2 = Blend.Lerp(pal.SeaSurface, pal.SeaDeep, 0.35f);
        uint sea3 = Blend.Lerp(pal.SeaSurface, pal.SeaDeep, 0.66f);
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

        int pocketCx = stackPx.X + (stackPx.Width / 2);
        int pocketCy = stackPx.Y + (stackPx.Height / 2);
        FillEllipse(canvas, pocketCx, pocketCy, MathF.Max(8f, stackPx.Width * 0.78f), MathF.Max(6f, stackPx.Height * 0.72f), Alpha(pal.StackCalm, 0.22f));
        FillEllipse(canvas, pocketCx, pocketCy, MathF.Max(6f, stackPx.Width * 0.56f), MathF.Max(5f, stackPx.Height * 0.52f), Alpha(pal.StackCalm, 0.30f));

        FillDitherRect(canvas, 0, horizonY, w, Math.Max(1, (int)(1.5f * u)),
            Alpha(Blend.Lerp(pal.WaveRim, pal.SkyHorizon, 0.35f), 0.35f + (0.18f * lightK)),
            Alpha(pal.WaveRim, 0.50f + (0.20f * lightK)), 0.40f);

        int pathCount = 26;
        for (int i = 0; i < pathCount; i++)
        {
            float f = i / (float)(pathCount - 1);
            int yy = Y(h, 0.648f + (f * 0.300f));
            if (yy >= h)
            {
                break;
            }

            float n = Grain.Noise01(i, 7, 0xA11CEu);
            int segW = Math.Max(2, (int)((0.022f + (f * 0.070f) + (n * 0.020f)) * w));
            int cxp = moonCx + (int)((n - 0.5f) * (0.025f + (f * 0.055f)) * w);
            float shimmer = reduced ? 1f : 0.60f + (0.40f * MathF.Sin((t * 1.9f) + (i * 0.8f)));
            float fade = (0.10f + (0.34f * (1f - f))) * waterK * (0.55f + (0.45f * lightK)) * Math.Clamp(shimmer, 0f, 1f);
            uint col = n > 0.68f ? pal.Moon : n > 0.34f ? pal.WaveRim : Blend.Lerp(pal.Moon, pal.WaveRim, 0.45f);
            int segH = Math.Max(1, (int)MathF.Round((1.3f + (f * 1.8f)) * u));
            Rect dash = new(cxp - (segW / 2), yy + bobWavePx, segW, segH);
            if (Overlaps(dash, stackPx))
            {
                fade *= 0.22f;
            }

            Shapes.FillCapsule(canvas, new Rect(dash.X, dash.Y + Math.Max(1, (int)MathF.Round(u)), dash.Width, dash.Height), Alpha(Ink, Math.Clamp(fade * 0.85f, 0f, 1f)));
            Shapes.FillCapsule(canvas, dash, Alpha(col, Math.Clamp(fade, 0f, 1f)));
        }

        int stepX = Math.Max(8, w / 82);
        int stepY = Math.Max(5, (int)(0.022f * h));
        for (int gy = Y(h, 0.655f); gy < h; gy += stepY)
        {
            for (int gx = stepX / 2; gx < w; gx += stepX)
            {
                float n = Grain.Noise01(gx, gy, 0x5EAu);
                int bayer = Dither.Bayer4(gx, gy);
                if (n < 0.86f || bayer > 6 || stackPx.Contains(gx, gy) || logoPx.Contains(gx, gy))
                {
                    continue;
                }

                float shimmer = reduced ? 1f : 0.68f + (0.32f * MathF.Sin((t * 1.7f) + (n * 31f)));
                float alpha = (0.10f + (0.26f * ((n - 0.86f) / 0.14f))) * waterK * Math.Clamp(shimmer, 0f, 1f);
                int len = Math.Max(2, (int)((0.010f + (n * 0.032f)) * w));
                int rowH = Math.Max(1, (int)MathF.Round(1.1f * u));
                int bob = reduced ? 0 : (int)MathF.Round(MathF.Sin((gy * 0.5f) + t) * u * 0.8f * water);
                uint color = n > 0.965f ? pal.WaveRim : n > 0.915f ? pal.WaveOuter : pal.WaveInner;
                Shapes.FillCapsule(canvas, new Rect(gx, gy + bob + 1, len, rowH), Alpha(Ink, Math.Clamp(alpha * 0.8f, 0f, 1f)));
                Shapes.FillCapsule(canvas, new Rect(gx, gy + bob, len, rowH), Alpha(color, Math.Clamp(alpha, 0f, 1f)));
            }
        }

        float phase = t * 0.8f;
        float amp = 0.0055f * (0.6f + (0.4f * water));
        DrawCrestLine(canvas, pal, w, h, -0.04f, 0.33f, 0.668f, amp * 0.55f, phase * 0.6f, Alpha(pal.WaveRim, 0.26f * waterK), 1.6f * u, 6, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, -0.03f, 0.33f, 0.736f, amp * 0.80f, phase * 0.75f + 0.6f, Alpha(pal.WaveOuter, 0.55f * waterK), 2.2f * u, 16, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, 0.66f, 1.04f, 0.665f, amp * 0.55f, phase * 0.5f + 1.1f, Alpha(pal.WaveRim, 0.24f * waterK), 1.6f * u, 7, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, 0.66f, 1.04f, 0.722f, amp, phase + 0.7f, Alpha(pal.WaveOuter, 0.60f * waterK), 2.4f * u, 8, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, 0.68f, 1.04f, 0.792f, amp * 1.2f, phase * 1.15f + 2.1f, Alpha(pal.WaveRim, 0.28f * waterK), 1.8f * u, 8, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, 0.64f, 1.04f, 0.862f, amp * 1.3f, phase * 0.9f + 3.2f, Alpha(pal.WaveInner, 0.65f * waterK), 2.8f * u, 8, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, 0.05f, 0.95f, 0.938f, amp * 1.4f, phase * 1.05f + 0.4f, Alpha(pal.WaveOuter, 0.55f * waterK), 2.6f * u, 20, bobWavePx, waterK, u);
        DrawCrestLine(canvas, pal, w, h, 0.02f, 0.98f, 0.972f, amp * 1.5f, phase * 0.8f + 2.6f, Alpha(pal.WaveInner, 0.60f * waterK), 3.0f * u, 20, bobWavePx, waterK, u);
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
        float width,
        int segments,
        int yOffsetPx,
        float waterK,
        float u)
    {
        DrawWaveLine(canvas, w, h, x0, x1, yFrac + (0.007f * u), ampFrac, phase, Alpha(Ink, 0.60f * waterK), width + (1.2f * u), segments, yOffsetPx);
        DrawWaveLine(canvas, w, h, x0, x1, yFrac, ampFrac, phase, color, width, segments, yOffsetPx);
        DrawWaveLine(canvas, w, h, x0, x1, yFrac - (0.004f * u), ampFrac * 0.70f, phase + 0.4f, Alpha(pal.Foam, 0.35f * waterK), MathF.Max(1f, width * 0.45f), segments, yOffsetPx);
    }

    private static void DrawRock(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        float glow,
        float lightK,
        float u)
    {
        FillFractionPolygon(canvas, RockOuterPoints, w, h, 0, Ink);
        FillFractionPolygon(canvas, RockOuterPoints, w, h, 1, RockDark);
        FillFractionPolygon(canvas, RockMidPoints, w, h, 0, RockMid);
        FillFractionPolygon(canvas, RockLitPoints, w, h, 0, RockLit);

        uint warmA = Blend.Lerp(RockMid, pal.LanternGlassBottom, 0.30f);
        uint warmB = Blend.Lerp(RockLit, pal.LanternGlassMid, 0.38f);
        FillDitherFractionPolygon(canvas, RockWarmFacePoints, w, h, warmA, warmB, 0.52f);
        FillDitherFractionPolygon(canvas, RockShadowPoints, w, h, RockShadow, RockDark, 0.70f);

        StrokeFractionPolyline(canvas, RockOuterPoints, w, h, Ink, 2.4f * u);
        StrokeFractionPolyline(canvas, RockRimPoints, w, h, Alpha(pal.WaveRim, 0.48f + (0.32f * lightK)), 2.4f * u);
        StrokeFractionPolyline(canvas, RockInnerRimPoints, w, h, Alpha(0xFFD6E7DBu, 0.26f + (0.22f * lightK)), 1.3f * u);
        StrokeFractionPolyline(canvas, RockCreaseA, w, h, Alpha(Ink, 0.85f), 1.9f * u);
        StrokeFractionPolyline(canvas, RockCreaseB, w, h, Alpha(Ink, 0.80f), 1.8f * u);
        StrokeFractionPolyline(canvas, RockCreaseC, w, h, Alpha(pal.SealMid, 0.40f), 1.4f * u);

        Shapes.FillCapsule(canvas, new Rect(X(w, 0.120f), Y(h, 0.834f), Math.Max(2, (int)(0.030f * w)), Math.Max(1, (int)MathF.Round(1.3f * u))), Alpha(pal.MoonHalo, 0.38f + (0.24f * lightK)));
        Shapes.FillCapsule(canvas, new Rect(X(w, 0.272f), Y(h, 0.821f), Math.Max(2, (int)(0.036f * w)), Math.Max(1, (int)MathF.Round(1.2f * u))), Alpha(pal.MoonHalo, 0.30f + (0.20f * lightK)));

        int lx = X(w, 0.046f);
        int haloCy = Y(h, 0.826f);
        FillStippleCircle(canvas, lx, haloCy, Math.Max(4, (int)(0.098f * w)), Alpha(pal.LanternHalo, 0.16f * glow * lightK), 0.28f);
        FillStippleCircle(canvas, lx, haloCy, Math.Max(3, (int)(0.064f * w)), Alpha(pal.LanternHalo, 0.22f * glow * lightK), 0.42f);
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
        int bobWavePx,
        float u)
    {
        float phase = t * 1.2f;
        DrawWaveLine(canvas, w, h, -0.05f, 0.375f, 0.915f, 0.0060f, phase + 2.0f, Alpha(Ink, 0.65f * waterK), 5.2f * u, 16, bobWavePx);
        DrawWaveLine(canvas, w, h, -0.05f, 0.375f, 0.907f, 0.0060f, phase + 2.0f, Alpha(pal.WaveInner, 0.75f * waterK), 4.2f * u, 16, bobWavePx);
        DrawWaveLine(canvas, w, h, -0.05f, 0.375f, 0.902f, 0.0055f, phase, Alpha(Ink, 0.55f * waterK), 3.2f * u, 18, bobWavePx);
        DrawWaveLine(canvas, w, h, -0.05f, 0.375f, 0.896f, 0.0055f, phase, Alpha(pal.Foam, 0.55f + (0.25f * waterK)), 2.4f * u, 18, bobWavePx);
        DrawWaveLine(canvas, w, h, 0.03f, 0.35f, 0.889f, 0.0040f, phase + 1.3f, Alpha(pal.FoamShade, 0.48f * waterK), 1.7f * u, 14, bobWavePx);

        for (int i = 0; i < FoamBlobs.Length; i++)
        {
            (float fx, float fy, float fr) = FoamBlobs[i];
            float lap = reduced ? 0f : MathF.Sin((t * 1.8f) + (i * 1.1f));
            float drift = reduced ? 0f : MathF.Sin((t * 1.1f) + (i * 0.9f));
            int cx = X(w, fx) + (int)MathF.Round(drift * 0.0025f * w * water);
            int cy = Y(h, fy) + bobWavePx + (int)MathF.Round(lap * 2.2f * u * water);
            float pulse = reduced ? 1f : 0.80f + (0.20f * MathF.Sin((t * 1.8f) + (i * 1.5f)));
            float alpha = Math.Clamp((0.55f + (0.30f * waterK)) * pulse, 0f, 1f);
            int rx = Math.Max(2, (int)MathF.Round(fr * w));
            int ry = Math.Max(1, (int)MathF.Round(fr * w * 0.46f));
            float inkW = MathF.Max(1f, 1.3f * u);
            FillEllipse(canvas, cx, cy + (ry * 0.25f), rx + inkW, ry + inkW, Alpha(Ink, 0.70f * alpha));
            FillEllipse(canvas, cx, cy, rx, ry, Alpha(pal.FoamShade, alpha));
            FillEllipse(canvas, cx - (rx * 0.14f), cy - (ry * 0.28f), Math.Max(1f, rx * 0.72f), Math.Max(1f, ry * 0.62f), Alpha(pal.Foam, alpha));
            Shapes.FillCapsule(canvas, new Rect(cx - Math.Max(1, rx / 2), cy - Math.Max(1, ry), Math.Max(2, (rx * 3) / 5), Math.Max(1, (int)MathF.Round(u))), Alpha(pal.LanternCore, 0.55f * alpha));
        }
    }

    private static void DrawLantern(
        Canvas canvas,
        SealNightTidePalette pal,
        int w,
        int h,
        float t,
        bool reduced,
        float glow,
        float lightK,
        float waterK,
        float u)
    {
        int lx = X(w, 0.046f);
        int glassLeft = lx - Math.Max(3, (int)MathF.Round(0.0135f * w));
        int glassRight = lx + Math.Max(3, (int)MathF.Round(0.0135f * w));
        int glassW = Math.Max(4, glassRight - glassLeft);
        int capTop = Y(h, 0.660f);
        int glassTop = Y(h, 0.688f);
        int glassBottom = Y(h, 0.762f);
        int glassH = Math.Max(4, glassBottom - glassTop);
        int postTop = Y(h, 0.760f);
        int postBottom = Y(h, 0.830f);
        float haloA = glow * lightK;

        int inkW = Math.Max(1, (int)MathF.Round(1.5f * u));

        int haloCy = glassTop + (glassH / 2);
        FillStippleCircle(canvas, lx, haloCy, Math.Max(4, (int)(0.145f * w)), Alpha(pal.LanternHalo, 0.12f * haloA), 0.28f);
        FillStippleCircle(canvas, lx, haloCy, Math.Max(4, (int)(0.088f * w)), Alpha(pal.LanternHalo, 0.20f * haloA), 0.40f);
        FillStippleCircle(canvas, lx, haloCy, Math.Max(3, (int)(0.048f * w)), Alpha(pal.LanternCore, 0.30f * haloA), 0.52f);

        int postW = Math.Max(3, (int)MathF.Round(0.009f * w));
        int footW = Math.Max(postW + 4, (int)MathF.Round(0.032f * w));
        int footH = Math.Max(2, (int)(0.016f * h));
        Shapes.FillRoundedRect(canvas, new Rect(lx - (footW / 2) - inkW, Y(h, 0.814f) - inkW, footW + (2 * inkW), footH + inkW), Math.Max(1, footW / 6 + inkW), Ink);
        Shapes.FillRoundedRect(canvas, new Rect(lx - (footW / 2), Y(h, 0.814f), footW, footH), Math.Max(1, footW / 6), pal.LanternFrame);
        Shapes.FillRect(canvas, new Rect(lx - (postW / 2) - inkW, postTop, postW + (2 * inkW), Math.Max(2, postBottom - postTop)), Ink);
        Shapes.FillRect(canvas, new Rect(lx - (postW / 2), postTop, postW, Math.Max(2, postBottom - postTop)), pal.LanternFrame);
        int edgeW = Math.Max(1, postW / 4);
        Shapes.FillRect(canvas, new Rect(lx - (postW / 2), postTop, edgeW, Math.Max(2, postBottom - postTop)), Alpha(0xFF44697Au, 0.70f));

        int plateW = Math.Max(glassW + 6, (int)MathF.Round(0.042f * w));
        int plateH = Math.Max(2, (int)(0.014f * h));
        Shapes.FillRoundedRect(canvas, new Rect(lx - (plateW / 2) - inkW, postTop - (plateH / 2) - inkW, plateW + (2 * inkW), plateH + (2 * inkW)), Math.Max(1, plateH / 3), Ink);
        Shapes.FillRoundedRect(canvas, new Rect(lx - (plateW / 2), postTop - (plateH / 2), plateW, plateH), Math.Max(1, plateH / 3), pal.LanternFrame);

        Shapes.FillRect(canvas, new Rect(glassLeft - inkW, glassTop - inkW, glassW + (2 * inkW), glassH + (2 * inkW)), Ink);
        int glassBand = Math.Max(1, glassH / 3);
        Shapes.FillRect(canvas, new Rect(glassLeft, glassTop, glassW, glassBand), pal.LanternGlassTop);
        Shapes.FillRect(canvas, new Rect(glassLeft, glassTop + glassBand, glassW, Math.Max(1, glassH - glassBand - (glassH / 3))), pal.LanternGlassMid);
        Shapes.FillRect(canvas, new Rect(glassLeft, glassBottom - glassBand, glassW, glassBand), pal.LanternGlassBottom);
        DitherSeam(canvas, glassLeft, glassW, glassTop + glassBand, pal.LanternGlassTop, pal.LanternGlassMid);
        DitherSeam(canvas, glassLeft, glassW, glassBottom - glassBand, pal.LanternGlassMid, pal.LanternGlassBottom);

        int coreW = Math.Max(2, (glassW * 46) / 100);
        int corePad = Math.Max(1, glassH / 10);
        int coreH = Math.Max(2, glassH - (2 * corePad));
        byte coreAlpha = (byte)Math.Clamp((int)MathF.Round(250f * glow), 190, 255);
        Shapes.FillCapsule(canvas, new Rect(lx - (coreW / 2), glassTop + corePad, coreW, coreH), Blend.WithAlpha(pal.LanternCore, coreAlpha));

        int barW = Math.Max(2, (int)MathF.Round(0.003f * w));
        uint frame = Blend.WithAlpha(pal.LanternFrame, 245);
        Shapes.FillRect(canvas, new Rect(glassLeft, glassTop, barW, glassH), frame);
        Shapes.FillRect(canvas, new Rect(glassLeft + glassW - barW, glassTop, barW, glassH), frame);
        Shapes.FillRect(canvas, new Rect(glassLeft, glassBottom - barW, glassW, barW), frame);
        int guardY = glassTop + ((glassH * 55) / 100);
        Shapes.FillRect(canvas, new Rect(glassLeft, guardY, glassW, Math.Max(1, barW - 1)), Blend.WithAlpha(pal.LanternFrame, 180));

        int shineW = Math.Max(1, glassW / 10);
        Shapes.FillRect(canvas, new Rect(glassLeft + barW + shineW, glassTop + (glassH / 8), shineW, Math.Max(1, glassH / 2)), Alpha(0xFFFFFBEAu, 0.55f));

        Span<ShapePoint> capInk = stackalloc ShapePoint[4];
        Span<ShapePoint> cap = stackalloc ShapePoint[4];
        int capW = Math.Max(glassW + 6, (int)MathF.Round(0.036f * w));
        int capTopW = Math.Max(3, (capW * 58) / 100);
        capInk[0] = new ShapePoint(lx - (capW / 2) - inkW, glassTop + inkW);
        capInk[1] = new ShapePoint(lx + (capW / 2) + inkW, glassTop + inkW);
        capInk[2] = new ShapePoint(lx + (capTopW / 2) + inkW, capTop - inkW);
        capInk[3] = new ShapePoint(lx - (capTopW / 2) - inkW, capTop - inkW);
        cap[0] = new ShapePoint(lx - (capW / 2), glassTop);
        cap[1] = new ShapePoint(lx + (capW / 2), glassTop);
        cap[2] = new ShapePoint(lx + (capTopW / 2), capTop);
        cap[3] = new ShapePoint(lx - (capTopW / 2), capTop);
        Shapes.FillPolygon(canvas, capInk, Ink);
        Shapes.FillPolygon(canvas, cap, pal.LanternFrame);
        Shapes.FillRect(canvas, new Rect(glassLeft - barW, glassTop - barW, glassW + (2 * barW), barW), frame);
        Shapes.StrokeLine(canvas,
            new ShapePoint(lx - (capTopW / 2) + barW, capTop + Math.Max(1f, 1.5f * u)),
            new ShapePoint(lx + (capTopW / 2) - barW, capTop + Math.Max(1f, 1.5f * u)),
            Alpha(0xFF4C7080u, 0.80f), MathF.Max(1f, 1.6f * u));

        int ringR = Math.Max(3, (int)MathF.Round(0.010f * w));
        int ringW = Math.Max(2, (int)MathF.Round(0.0025f * w));
        Shapes.StrokeCircle(canvas, lx, capTop - ringR, ringR + inkW, Ink, ringW + inkW);
        Shapes.StrokeCircle(canvas, lx, capTop - ringR, ringR, pal.LanternFrame, ringW);
        Shapes.StrokeCircle(canvas, lx, capTop - ringR, Math.Max(1, ringR - ringW), Alpha(0xFF4C7080u, 0.55f), Math.Max(1, ringW / 2));

        for (int i = 0; i < 3; i++)
        {
            int yy = Y(h, 0.944f + (i * 0.017f));
            if (yy >= h)
            {
                break;
            }

            int len = Math.Max(2, (int)((0.018f + (i * 0.010f)) * w));
            float shimmer = reduced ? 1f : 0.70f + (0.30f * MathF.Sin((t * 1.5f) + i));
            int shift = reduced ? 0 : (int)MathF.Round(MathF.Sin((t * 0.9f) + (i * 1.7f)) * 0.004f * w);
            int rowH = Math.Max(1, (int)MathF.Round(1.4f * u));
            float dashA = Math.Clamp(0.34f * haloA * shimmer * waterK, 0f, 1f);
            Shapes.FillCapsule(canvas, new Rect(lx - (len / 2) + shift, yy + Math.Max(1, (int)MathF.Round(u)), len, rowH),
                Alpha(Ink, dashA * 0.85f));
            Shapes.FillCapsule(canvas, new Rect(lx - (len / 2) + shift, yy, len, rowH),
                Alpha(pal.LanternGlassMid, dashA));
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
        float glow,
        float lightK,
        float sprayPhase,
        float u)
    {
        int lx = X(w, 0.046f);
        int glassTop = Y(h, 0.688f);
        for (int i = 0; i < 4; i++)
        {
            float cycle = reduced ? 0.18f + (i * 0.20f) : (((t * 0.16f) + (i * 0.25f)) % 1f);
            float wob = reduced ? 0f : MathF.Sin((t * 1.4f) + (i * 2.1f));
            int px = lx + (int)MathF.Round(wob * 0.018f * w) + (int)((Grain.Noise01(i, 3, 0xE4B5u) - 0.5f) * 0.030f * w);
            int py = glassTop - (int)MathF.Round(cycle * 0.085f * h);
            float alpha = Math.Clamp((1f - cycle) * 0.65f * (0.35f + (0.65f * particles)) * glow * lightK, 0f, 1f);
            int r = Math.Max(1, (int)MathF.Round((1.2f + (i * 0.25f)) * u));
            Shapes.FillCircle(canvas, px, py, r, Alpha(pal.LanternCore, alpha));
        }

        for (int i = 0; i < SprayPoints.Length; i++)
        {
            (float sx, float sy) = SprayPoints[i];
            float rise = reduced ? 0f : ((sprayPhase + (i * 0.19f)) % 1f);
            float dir = (i & 1) == 0 ? -1f : 1f;
            int px = X(w, sx) + (int)MathF.Round(rise * 0.012f * w * dir);
            int py = Y(h, sy) - (int)MathF.Round(rise * 0.030f * h);
            float alpha = Math.Clamp((1f - rise) * 0.75f * (0.35f + (0.65f * particles)) * partK, 0f, 1f);
            int r = Math.Max(1, (int)MathF.Round((1.6f + ((i % 3) * 0.4f)) * u));
            Shapes.FillCircle(canvas, px, py, r, Alpha(pal.Foam, alpha));
            Shapes.FillCircle(canvas, px - 1, py - 1, Math.Max(1, r / 2), Alpha(pal.FoamShade, alpha));
        }
    }

    private void ApplyBloom(Canvas canvas, int w, int h, float lightK)
    {
        Canvas? scratch = _bloomScratch;
        if (scratch is null || scratch.Width != w || scratch.Height != h)
        {
            scratch = new Canvas(w, h);
            _bloomScratch = scratch;
        }

        int maxSide = Math.Max(w, h);
        uint[]? rows = _bloomRows;
        if (rows is null || rows.Length < maxSide)
        {
            rows = new uint[maxSide];
            _bloomRows = rows;
        }

        int radius = Math.Clamp(w / 170, 2, 10);
        Glow.Bloom(canvas, scratch, radius, 176, 0.34f * lightK, rows);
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

    private static void DrawWaveLine(
        Canvas canvas,
        int w,
        int h,
        float x0,
        float x1,
        float yFrac,
        float ampFrac,
        float phase,
        uint color,
        float width,
        int segments,
        int yOffsetPx)
    {
        int count = Math.Clamp(segments, 1, 41);
        Span<ShapePoint> pts = stackalloc ShapePoint[42];
        for (int i = 0; i <= count; i++)
        {
            float f = x0 + ((x1 - x0) * (i / (float)count));
            float yy = yFrac
                + (ampFrac * MathF.Sin((f * 11.5f) + phase))
                + (ampFrac * 0.45f * MathF.Sin((f * 23f) - (phase * 0.7f)));
            pts[i] = new ShapePoint(f * w, (yy * h) + yOffsetPx);
        }

        Shapes.StrokePolyline(canvas, pts[..(count + 1)], color, width);
    }

    private static void FillFractionPolygon(Canvas canvas, ReadOnlySpan<ShapePoint> frac, int w, int h, int yOffsetPx, uint color)
    {
        if (frac.Length > 32)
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
        FillDitherRect(canvas, x, y - 1, width, 1, upper, lower, 0.25f);
        FillDitherRect(canvas, x, y, width, 1, upper, lower, 0.50f);
        FillDitherRect(canvas, x, y + 1, width, 1, upper, lower, 0.75f);
    }

    private static void FillDitherRect(Canvas canvas, int x, int y, int width, int height, uint baseColor, uint altColor, float mix)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        Rect bounds = new Rect(x, y, width, height).Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        int threshold = (int)MathF.Round(Clamp01(mix) * 16f);
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        bool opaque = (baseColor >> 24) == 0xFFu && (altColor >> 24) == 0xFFu;
        for (int py = bounds.Y; py < bounds.Bottom; py++)
        {
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, py) < threshold)
                {
                    mask |= 1 << k;
                }
            }

            int row = py * canvasW;
            for (int px = bounds.X; px < bounds.Right; px++)
            {
                uint color = ((mask >> (px & 3)) & 1) != 0 ? altColor : baseColor;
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

    private static void FillStippleRect(Canvas canvas, int x, int y, int width, int height, uint color, float density)
    {
        if (width <= 0 || height <= 0 || (color >> 24) == 0)
        {
            return;
        }

        Rect bounds = new Rect(x, y, width, height).Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        int threshold = Math.Clamp((int)MathF.Round(Clamp01(density) * 16f), 0, 16);
        if (threshold <= 0)
        {
            return;
        }

        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        bool opaque = (color >> 24) == 0xFFu;
        for (int py = bounds.Y; py < bounds.Bottom; py++)
        {
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, py) < threshold)
                {
                    mask |= 1 << k;
                }
            }

            int row = py * canvasW;
            for (int k = 0; k < 4; k++)
            {
                if ((mask & (1 << k)) == 0)
                {
                    continue;
                }

                int start = bounds.X + ((k - (bounds.X & 3)) & 3);
                for (int px = start; px < bounds.Right; px += 4)
                {
                    int index = row + px;
                    pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static void FillStippleCircle(Canvas canvas, int cx, int cy, int radius, uint color, float density)
    {
        if (radius <= 0 || (color >> 24) == 0)
        {
            return;
        }

        int threshold = Math.Clamp((int)MathF.Round(Clamp01(density) * 16f), 0, 16);
        if (threshold <= 0)
        {
            return;
        }

        long r2 = (long)radius * radius;
        int width = canvas.Width;
        int height = canvas.Height;
        int y0 = Math.Max(0, cy - radius);
        int y1 = Math.Min(height - 1, cy + radius);
        Span<uint> pixels = canvas.Pixels;
        bool opaque = (color >> 24) == 0xFFu;
        for (int py = y0; py <= y1; py++)
        {
            long dy = py - cy;
            long rem = r2 - (dy * dy);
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
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, py) < threshold)
                {
                    mask |= 1 << k;
                }
            }

            int row = py * width;
            for (int k = 0; k < 4; k++)
            {
                if ((mask & (1 << k)) == 0)
                {
                    continue;
                }

                int start = px0 + ((k - (px0 & 3)) & 3);
                for (int px = start; px <= px1; px += 4)
                {
                    int index = row + px;
                    pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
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
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, py) < threshold)
                {
                    mask |= 1 << k;
                }
            }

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
                    uint color = ((mask >> (px & 3)) & 1) != 0 ? colorB : colorA;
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

    private static bool Overlaps(Rect a, Rect b) =>
        a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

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

    private static uint Alpha(uint rgb, float alpha) =>
        Blend.WithAlpha(rgb, (byte)Math.Clamp((int)MathF.Round(Math.Clamp(alpha, 0f, 1f) * 255f), 0, 255));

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
