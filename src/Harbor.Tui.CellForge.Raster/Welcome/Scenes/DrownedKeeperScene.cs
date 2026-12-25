using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Packed ARGB palette roles for the Drowned Keeper lighthouse gallery root.</summary>
public readonly record struct DrownedKeeperPalette(
    uint SkyTop,
    uint SkyMid,
    uint SkyLow,
    uint StormCloud,
    uint SeaDeep,
    uint SeaSurface,
    uint WaveLine,
    uint GlassTop,
    uint GlassMid,
    uint GlassBottom,
    uint Brass,
    uint BrassLight,
    uint BrassDark,
    uint IronHousing,
    uint IronEdge,
    uint LensCore,
    uint LensHalo,
    uint BeamWarm,
    uint QuayStone,
    uint QuayHighlight,
    uint RailIron,
    uint RailAmber,
    uint KeeperCoral,
    uint KeeperTeal,
    uint RainCyan,
    uint RainCream,
    uint StackCalm)
{
    /// <summary>Lighthouse storm palette sampled from the approved clean root.</summary>
    public static DrownedKeeperPalette Default => new(
        0xFF03080Eu, 0xFF071B27u, 0xFF0D3440u, 0xFF030A10u,
        0xFF03090Fu, 0xFF0B2A36u, 0xFF1A4D59u,
        0xFF9AF0ECu, 0xFF35A9BAu, 0xFF092D3Bu,
        0xFFB77728u, 0xFFFFD27Au, 0xFF3B220Eu,
        0xFF050F17u, 0xFF0C2632u,
        0xFFFFF1BDu, 0xFFF2A12Au, 0xFFE9A540u,
        0xFF06151Du, 0xFF143B45u,
        0xFF020C12u, 0xFFF2A12Au,
        0xFFD75C32u, 0xFF1E91A3u,
        0xFF8EE8E5u, 0xFFEFE3C4u, 0xFF020B12u);
}

/// <summary>Animated root layers a host may drive independently of the static paint.</summary>
public enum DrownedKeeperAnimatedLayer : byte
{
    /// <summary>Distant lighthouse lamp core pulse and halo.</summary>
    Lens = 0,

    /// <summary>Warm beam sweep across the storm sky.</summary>
    Beam = 1,

    /// <summary>Drifting rain streaks.</summary>
    Rain = 2,

    /// <summary>Quay wet-glint shimmer slot retained for catalog parity.</summary>
    Gear = 3,

    /// <summary>Portopus keeper bob and tentacle sway.</summary>
    Portopus = 4,
}

/// <summary>Timing metadata for one animated layer.</summary>
public readonly record struct DrownedKeeperLayerMotion(
    DrownedKeeperAnimatedLayer Layer,
    string Name,
    int PeriodMs,
    bool ReducedMotionStatic);

/// <summary>
/// Clean hi-bit painterly night harbor: storm sky and rolling sea across the
/// left, a distant lighthouse on a rocky headland casting one warm beam, and
/// the Portopus keeper standing large as the hero on the stone quay at the
/// right. The root bakes in no text, logo, input, glitch, CRT, tear or heavy
/// grain. Keep-outs use reference terminal cells (150 by 40); the stack zone is
/// columns 54-95, rows 26-34, painted as a calm dark pocket.
/// </summary>
public sealed class DrownedKeeperScene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Reference terminal width the cell keep-outs are authored against.</summary>
    public const int ReferenceCols = 150;

    /// <summary>Reference terminal height the cell keep-outs are authored against.</summary>
    public const int ReferenceRows = 40;

    /// <summary>Catalog palette role for this scene.</summary>
    public const string PaletteRole = "keeper-blue";

    /// <summary>This scene supports the particle layer (rain and beam motes).</summary>
    public const bool SupportsParticles = true;

    /// <summary>This scene supports the water layer (swell drift and wet glints).</summary>
    public const bool SupportsWater = true;

    /// <summary>Centered input stack zone: columns 54-95, rows 26-34.</summary>
    public static readonly Rect StackCellRect = new(54, 26, 42, 9);

    /// <summary>Centered logo zone above the stack.</summary>
    public static readonly Rect LogoCellRect = new(60, 21, 30, 4);

    /// <summary>Model, mode and hints line below the stack.</summary>
    public static readonly Rect HintsCellRect = new(54, 35, 42, 2);

    /// <summary>Mascot placement zone on the right quay, clear of the stack.</summary>
    public static readonly Rect MascotCellRect = new(100, 20, 42, 18);

    private const uint InkContour = 0xFF030B14u;

    private static readonly Rect[] KeepOutArray = [StackCellRect, LogoCellRect, HintsCellRect];
    private static readonly IReadOnlyList<Rect> KeepOuts = Array.AsReadOnly(KeepOutArray);

    private static readonly string[] RoleArray =
    [
        "keeper-blue", "sky-storm", "storm-cloud", "sea-deep", "sea-surface",
        "fresnel-glass", "brass-ring", "brass-highlight", "lens-core", "lens-halo",
        "beam-warm", "iron-housing", "quay-stone", "rail-amber",
        "keeper-coral", "keeper-teal", "rain-cyan", "stack-calm",
    ];
    private static readonly IReadOnlyList<string> Roles = Array.AsReadOnly(RoleArray);

    private static readonly DrownedKeeperLayerMotion[] MotionArray =
    [
        new(DrownedKeeperAnimatedLayer.Lens, "lens", 2600, true),
        new(DrownedKeeperAnimatedLayer.Beam, "beam", 9000, true),
        new(DrownedKeeperAnimatedLayer.Rain, "rain", 1800, true),
        new(DrownedKeeperAnimatedLayer.Gear, "gear", 12000, true),
        new(DrownedKeeperAnimatedLayer.Portopus, "portopus", 3200, true),
    ];
    private static readonly IReadOnlyList<DrownedKeeperLayerMotion> Motions = Array.AsReadOnly(MotionArray);

    private static readonly (float X, float Y, float W, float H)[] CloudBanks =
    [
        (-0.020f, 0.070f, 0.270f, 0.088f),
        (0.200f, 0.032f, 0.230f, 0.072f),
        (0.420f, 0.072f, 0.250f, 0.082f),
        (0.690f, 0.028f, 0.290f, 0.076f),
        (-0.030f, 0.215f, 0.290f, 0.082f),
        (0.230f, 0.180f, 0.250f, 0.072f),
        (0.530f, 0.165f, 0.220f, 0.064f),
        (0.790f, 0.205f, 0.220f, 0.062f),
        (0.060f, 0.330f, 0.220f, 0.060f),
        (0.360f, 0.310f, 0.240f, 0.058f),
        (0.660f, 0.330f, 0.220f, 0.052f),
    ];

    private static readonly (float X, float Y, float W, uint Color)[] SwellGlints =
    [
        (0.045f, 0.672f, 0.075f, 0xFF2F7C88u),
        (0.160f, 0.706f, 0.090f, 0xFF1C5664u),
        (0.080f, 0.752f, 0.060f, 0xFF3E93A0u),
        (0.245f, 0.688f, 0.080f, 0xFF225E6Cu),
        (0.280f, 0.795f, 0.070f, 0xFF103846u),
        (0.040f, 0.845f, 0.110f, 0xFF0C2C39u),
        (0.315f, 0.872f, 0.085f, 0xFF174654u),
        (0.180f, 0.905f, 0.095f, 0xFF0C2C39u),
    ];

    private static readonly (float X, float Y, float Len)[] BeamSpecks =
    [
        (0.035f, 0.180f, 0.014f),
        (0.075f, 0.255f, 0.018f),
        (0.115f, 0.150f, 0.012f),
        (0.055f, 0.330f, 0.016f),
        (0.150f, 0.220f, 0.015f),
        (0.100f, 0.415f, 0.020f),
        (0.190f, 0.120f, 0.013f),
        (0.030f, 0.455f, 0.012f),
    ];

    private static readonly float[] RailPostFractions = [0.500f, 0.585f, 0.670f, 0.905f, 0.985f];

    private static readonly ShapePoint[] HeadlandFarPoints =
    [
        new(0f, 0.640f), new(0f, 0.598f), new(0.050f, 0.588f),
        new(0.110f, 0.575f), new(0.170f, 0.582f), new(0.240f, 0.600f),
        new(0.310f, 0.618f), new(0.360f, 0.640f),
    ];

    private static readonly ShapePoint[] HeadlandNearPoints =
    [
        new(0f, 0.640f), new(0f, 0.618f), new(0.040f, 0.610f),
        new(0.080f, 0.594f), new(0.130f, 0.588f), new(0.185f, 0.592f),
        new(0.230f, 0.606f), new(0.275f, 0.622f), new(0.310f, 0.640f),
    ];

    private static readonly ShapePoint[] MascotLedgePoints =
    [
        new(0.648f, 0.871f), new(0.668f, 0.845f), new(0.705f, 0.833f),
        new(0.790f, 0.834f), new(0.848f, 0.840f), new(0.886f, 0.852f),
        new(0.896f, 0.873f), new(0.770f, 0.882f),
    ];

    private readonly MascotLayer _mascot = new();
    private Canvas? _lowRes;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(new Rect(96, 17, 46, 23), cols, rows);

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.DrownedKeeper;

    /// <inheritdoc />
    public string Label => "Drowned Keeper";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => KeepOuts;

    /// <summary>Palette role names this scene paints with.</summary>
    public IReadOnlyList<string> PaletteRoles => Roles;

    /// <summary>Animated layer timing metadata; every layer is static under reduced motion.</summary>
    public IReadOnlyList<DrownedKeeperLayerMotion> AnimatedLayers => Motions;

    /// <summary>Root palette for this scene.</summary>
    public static DrownedKeeperPalette Palette => DrownedKeeperPalette.Default;

    /// <summary>Lighthouse lamp pulse multiplier (0.88 to 1.06); steady 1 under reduced motion.</summary>
    public float LensGlow(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 1f;
        }

        float t = frame.TimeMs / 1000f;
        float v = 0.97f + (0.05f * MathF.Sin(t * (MathF.PI * 2f / 2.6f))) + (0.02f * MathF.Sin(t * 7.1f));
        return Math.Clamp(v, 0.88f, 1.06f);
    }

    /// <summary>Beam sweep offset in -1..1 across the sky; zero under reduced motion.</summary>
    public float BeamSweep(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        float t = frame.TimeMs / 1000f;
        return MathF.Sin(t * (MathF.PI * 2f / 9f));
    }

    /// <summary>Rain cycle position in 0..1; zero under reduced motion.</summary>
    public float RainPhase(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        long ms = ((frame.TimeMs % 1800) + 1800) % 1800;
        return ms / 1800f;
    }

    /// <summary>Keeper bob as a fraction of canvas height; zero under reduced motion.</summary>
    public float PortopusBob(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        float t = frame.TimeMs / 1000f;
        return 0.004f * MathF.Sin(t * (MathF.PI * 2f / 3.2f));
    }

    /// <summary>Tentacle sway in canvas pixels at the given width; zero under reduced motion.</summary>
    public float TentacleSwayPixels(WelcomeSceneFrame frame, int pixelWidth)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        float t = frame.TimeMs / 1000f;
        return MathF.Sin(t * (MathF.PI * 2f / 3.2f)) * 0.006f * pixelWidth;
    }

    /// <summary>Mascot destination in canvas pixels for the given canvas size.</summary>
    public static Rect GetMascotPixelRect(int pixelWidth, int pixelHeight, float bobFraction = 0f)
    {
        int width = Math.Max(16, X(pixelWidth, 0.680f));
        int height = Math.Max(16, (width * 2) / 3);
        int x = X(pixelWidth, 0.478f);
        int bottom = Y(pixelHeight, 0.862f) + (int)MathF.Round(bobFraction * pixelHeight);
        int y = bottom - height;
        return new Rect(x, y, width, height);
    }

    /// <summary>Distant lighthouse lamp center in canvas pixels for the given canvas size.</summary>
    public static (int X, int Y) GetLensCenter(int pixelWidth, int pixelHeight) =>
        (X(pixelWidth, 0.155f), Y(pixelHeight, 0.402f));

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
        DrownedKeeperPalette pal = DrownedKeeperPalette.Default;
        int w = canvas.Width;
        int h = canvas.Height;
        bool reduced = frame.ReducedMotion;
        float t = reduced ? 0f : frame.TimeMs / 1000f;
        float light = Clamp01(frame.Layers.Light);
        float water = Clamp01(frame.Layers.Water);
        float particles = Clamp01(frame.Layers.Particles);
        float mascotI = Clamp01(frame.Layers.Mascot);
        float lensGlow = LensGlow(frame);
        float bob = PortopusBob(frame) * mascotI;
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);
        Rect mascotPx = CellToPixel(GetMascotCellRect(ReferenceCols, ReferenceRows), w, h);

        // Minimum base brightness keeps the clean root complete with layers off.
        float rootLight = Math.Max(0.60f, light);
        float rootWater = Math.Max(0.60f, water);

        int block = BackgroundBlock(w, h);
        int lw = Math.Max(1, (w + block - 1) / block);
        int lh = Math.Max(1, (h + block - 1) / block);
        Canvas low = GetLowResCanvas(lw, lh);
        Rect lowStack = ToLowRect(stackPx, block);
        Rect lowLogo = ToLowRect(logoPx, block);
        Rect lowMascot = ToLowRect(mascotPx, block);

        DrawSky(low, pal, lw, lh, rootLight, t, reduced);
        DrawBeam(low, pal, lw, lh, rootLight, BeamSweep(frame), particles);
        DrawHeadlandAndLighthouse(low, pal, lw, lh, rootLight, light, lensGlow);
        DrawSea(low, pal, lw, lh, rootWater, water, rootLight, lensGlow, t, reduced, lowStack);
        DrawQuayAndRail(low, pal, lw, lh, rootWater, water, rootLight, t, reduced, lowStack);

        if (mascotI > 0f)
        {
            DrawMascotLedge(low, pal, lw, lh);
        }

        if (particles > 0f)
        {
            DrawRain(low, pal, lw, lh, particles, RainPhase(frame), reduced, lowStack, lowLogo, lowMascot);
        }

        DrawInputPocket(low, pal, lw, lh, lowStack);
        UpscaleNearest(low, canvas, block);

        if (mascotI > 0f)
        {
            DrawMascot(canvas, frame, w, h, bob, stackPx);
        }
    }

    private static void DrawSky(Canvas canvas, DrownedKeeperPalette pal, int w, int h, float rootLight, float t, bool reduced)
    {
        int b0 = Math.Max(1, Y(h, 0.20f));
        int b1 = Math.Max(b0 + 1, Y(h, 0.39f));
        int b2 = Math.Max(b1 + 1, Y(h, 0.53f));
        int b3 = Math.Max(b2 + 1, Y(h, 0.60f));
        int horizon = Math.Max(b3 + 1, Y(h, 0.638f));

        uint sky0 = Blend.Lerp(0xFF02060Eu, 0xFF061421u, rootLight);
        uint sky1 = Blend.Lerp(0xFF051521u, 0xFF0B2A3Bu, rootLight);
        uint sky2 = Blend.Lerp(0xFF0A2634u, 0xFF134558u, rootLight);
        uint sky3 = Blend.Lerp(0xFF0F3A47u, 0xFF1C5F6Du, rootLight);
        uint horizonWarm = Blend.Lerp(0xFF4A3E2Au, 0xFF8A6237u, rootLight);
        uint horizonGlow = Blend.Lerp(horizonWarm, 0xFFD18A3Au, 0.32f);

        FillBand(canvas, 0, b0, sky0);
        FillBand(canvas, b0, b1, sky1);
        FillBand(canvas, b1, b2, sky2);
        FillBand(canvas, b2, b3, sky3);
        FillBand(canvas, b3, horizon, horizonWarm);
        int glowRows = Math.Max(1, (horizon - b3) / 2);
        FillBand(canvas, horizon - glowRows, horizon, horizonGlow);

        FillDitherSeam(canvas, 0, w, b0 - 1, 2, sky0, sky1);
        FillDitherSeam(canvas, 0, w, b1 - 1, 2, sky1, sky2);
        FillDitherSeam(canvas, 0, w, b2 - 1, 2, sky2, sky3);
        FillDitherSeam(canvas, 0, w, b3 - 1, 2, sky3, horizonWarm);
        FillDitherSeam(canvas, 0, w, horizon - glowRows - 1, 2, horizonWarm, horizonGlow);

        // Sparse fixed stars drawn before cloud banks so the storm veils them.
        for (int i = 0; i < 38; i++)
        {
            int sx = (int)(Grain.Noise01(i, 11, 0x57A2u) * w * 0.96f);
            int sy = (int)(Grain.Noise01(i, 13, 0x57A2u) * h * 0.34f);
            if (sx < 1 || sx >= w - 1 || sy < 1 || sy >= h - 1)
            {
                continue;
            }

            float n = Grain.Noise01(i, 17, 0x57A2u);
            bool twinkle = reduced || MathF.Sin((t * 1.3f) + (i * 1.7f)) > 0f;
            uint baseColor = n > 0.72f ? pal.RainCream : 0xFFB7D6D8u;
            uint color = twinkle ? baseColor : Blend.Lerp(0xFF315865u, baseColor, 0.45f);
            color = Blend.Lerp(0xFF274A58u, color, rootLight);
            Shapes.FillRect(canvas, new Rect(sx, sy, 1, 1), color);
            if (n > 0.90f)
            {
                uint arm = Blend.Lerp(sky0, color, 0.55f);
                Shapes.FillRect(canvas, new Rect(sx - 1, sy, 3, 1), arm);
                Shapes.FillRect(canvas, new Rect(sx, sy - 1, 1, 3), arm);
                Shapes.FillRect(canvas, new Rect(sx, sy, 1, 1), color);
            }
        }

        // Warm horizon haze as sparse ordered dither blocks.
        int hazeTop = Y(h, 0.56f);
        int hazeH = Math.Max(1, horizon - hazeTop);
        FillStippleRect(canvas, new Rect(0, hazeTop, w, hazeH),
            Blend.WithAlpha(horizonWarm, 205), 0.16f * rootLight);

        uint cloudShade = Blend.Lerp(0xFF07131Eu, 0xFF0D2330u, rootLight);
        uint cloudBody = Blend.Lerp(0xFF0E2C3Au, 0xFF1B4C5Eu, rootLight);
        uint cloudLight = Blend.Lerp(0xFF184252u, 0xFF2E6F82u, rootLight);
        uint cloudRim = Blend.Lerp(0xFF3E7C88u, 0xFF7CC4C8u, rootLight);

        Span<ShapePoint> cloud = stackalloc ShapePoint[14];
        Span<ShapePoint> shade = stackalloc ShapePoint[8];
        Span<ShapePoint> lit = stackalloc ShapePoint[6];
        for (int i = 0; i < CloudBanks.Length; i++)
        {
            (float cx, float cy, float cw, float ch) = CloudBanks[i];
            int driftX = reduced ? 0 : (int)MathF.Round(MathF.Sin((t * 0.09f) + (i * 1.3f)) * 0.018f * w);
            int x0 = X(w, cx) + driftX;
            int y0 = Y(h, cy);
            int cwid = Math.Max(8, X(w, cw));
            int chgt = Math.Max(5, Y(h, ch));

            cloud[0] = P(x0, y0 + (chgt * 0.74f));
            cloud[1] = P(x0 + (cwid * 0.04f), y0 + (chgt * 0.46f));
            cloud[2] = P(x0 + (cwid * 0.13f), y0 + (chgt * 0.34f));
            cloud[3] = P(x0 + (cwid * 0.20f), y0 + (chgt * 0.10f));
            cloud[4] = P(x0 + (cwid * 0.34f), y0 + (chgt * 0.02f));
            cloud[5] = P(x0 + (cwid * 0.45f), y0 + (chgt * 0.22f));
            cloud[6] = P(x0 + (cwid * 0.55f), y0);
            cloud[7] = P(x0 + (cwid * 0.70f), y0 + (chgt * 0.04f));
            cloud[8] = P(x0 + (cwid * 0.80f), y0 + (chgt * 0.22f));
            cloud[9] = P(x0 + (cwid * 0.92f), y0 + (chgt * 0.38f));
            cloud[10] = P(x0 + cwid, y0 + (chgt * 0.68f));
            cloud[11] = P(x0 + (cwid * 0.86f), y0 + (chgt * 0.86f));
            cloud[12] = P(x0 + (cwid * 0.55f), y0 + chgt);
            cloud[13] = P(x0 + (cwid * 0.20f), y0 + (chgt * 0.90f));

            Shapes.FillPolygon(canvas, cloud, cloudBody);

            shade[0] = P(x0 + (cwid * 0.05f), y0 + (chgt * 0.66f));
            shade[1] = P(x0 + (cwid * 0.30f), y0 + (chgt * 0.60f));
            shade[2] = P(x0 + (cwid * 0.52f), y0 + (chgt * 0.68f));
            shade[3] = P(x0 + (cwid * 0.78f), y0 + (chgt * 0.62f));
            shade[4] = P(x0 + (cwid * 0.94f), y0 + (chgt * 0.70f));
            shade[5] = P(x0 + (cwid * 0.86f), y0 + (chgt * 0.86f));
            shade[6] = P(x0 + (cwid * 0.55f), y0 + chgt);
            shade[7] = P(x0 + (cwid * 0.20f), y0 + (chgt * 0.90f));
            Shapes.FillPolygon(canvas, shade, cloudShade);

            lit[0] = P(x0 + (cwid * 0.14f), y0 + (chgt * 0.42f));
            lit[1] = P(x0 + (cwid * 0.21f), y0 + (chgt * 0.16f));
            lit[2] = P(x0 + (cwid * 0.34f), y0 + (chgt * 0.08f));
            lit[3] = P(x0 + (cwid * 0.44f), y0 + (chgt * 0.26f));
            lit[4] = P(x0 + (cwid * 0.32f), y0 + (chgt * 0.28f));
            lit[5] = P(x0 + (cwid * 0.23f), y0 + (chgt * 0.40f));
            Shapes.FillPolygon(canvas, lit, cloudLight);

            lit[0] = P(x0 + (cwid * 0.56f), y0 + (chgt * 0.18f));
            lit[1] = P(x0 + (cwid * 0.62f), y0 + (chgt * 0.08f));
            lit[2] = P(x0 + (cwid * 0.73f), y0 + (chgt * 0.12f));
            lit[3] = P(x0 + (cwid * 0.80f), y0 + (chgt * 0.26f));
            lit[4] = P(x0 + (cwid * 0.68f), y0 + (chgt * 0.22f));
            lit[5] = P(x0 + (cwid * 0.60f), y0 + (chgt * 0.22f));
            Shapes.FillPolygon(canvas, lit, cloudLight);

            StrokeInkLoop(canvas, cloud, 1f);

            int dashLen = Math.Max(2, cwid / 12);
            int dashX = x0 + (int)(cwid * 0.23f);
            int dashY = y0 + (int)(chgt * 0.12f);
            Shapes.FillRect(canvas, new Rect(dashX, Math.Max(y0, dashY), dashLen, 1), cloudRim);
            Shapes.FillRect(canvas, new Rect(x0 + (int)(cwid * 0.64f), y0 + (int)(chgt * 0.06f), dashLen, 1), cloudRim);
            Shapes.FillRect(canvas, new Rect(x0 + (int)(cwid * 0.17f), y0 + (int)(chgt * 0.44f), Math.Max(2, dashLen - 1), 1),
                Blend.Lerp(cloudLight, cloudRim, 0.5f));
        }
    }

    private static void DrawBeam(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float rootLight,
        float sweep,
        float particles)
    {
        int lampX = X(w, 0.155f);
        int lampY = Y(h, 0.402f);
        int sweepY = (int)MathF.Round(sweep * 0.045f * h);
        Span<ShapePoint> beam = stackalloc ShapePoint[4];

        // Outer warm fan reaching across the left storm sky.
        uint outer = Blend.WithAlpha(Blend.Lerp(0xFF5A3E1Eu, 0xFFC07A28u, rootLight), 215);
        beam[0] = new ShapePoint(lampX - 1, lampY - 1);
        beam[1] = new ShapePoint(0, Y(h, 0.075f) + sweepY);
        beam[2] = new ShapePoint(0, Y(h, 0.535f) + (int)MathF.Round(sweepY * 0.7f));
        beam[3] = new ShapePoint(lampX - 1, lampY + 2);
        FillDitherPolygon(canvas, beam, outer, 0.38f);

        // Mid fan, denser and brighter.
        uint mid = Blend.WithAlpha(Blend.Lerp(0xFF8A5A24u, pal.BeamWarm, rootLight), 240);
        beam[1] = new ShapePoint(0, Y(h, 0.165f) + sweepY);
        beam[2] = new ShapePoint(0, Y(h, 0.445f) + (int)MathF.Round(sweepY * 0.8f));
        beam[3] = new ShapePoint(lampX - 1, lampY + 1);
        FillDitherPolygon(canvas, beam, mid, 0.55f);

        // Hot core streak.
        uint core = Blend.WithAlpha(Blend.Lerp(pal.BrassLight, pal.LensCore, 0.55f), 245);
        beam[0] = new ShapePoint(lampX - 1, lampY);
        beam[1] = new ShapePoint(0, Y(h, 0.255f) + sweepY);
        beam[2] = new ShapePoint(0, Y(h, 0.350f) + (int)MathF.Round(sweepY * 0.8f));
        beam[3] = new ShapePoint(lampX - 1, lampY + 1);
        FillDitherPolygon(canvas, beam, core, 0.80f);

        if (particles <= 0f)
        {
            return;
        }

        for (int i = 0; i < BeamSpecks.Length; i++)
        {
            if (particles < 1f && Grain.Noise01(i, 7, 0xBEA3u) > particles)
            {
                continue;
            }

            (float bx, float by, float bl) = BeamSpecks[i];
            int px = X(w, bx);
            int py = Y(h, by) + (int)MathF.Round(sweepY * 0.5f);
            int len = Math.Max(2, X(w, bl));
            int x = px - (len / 2);
            Shapes.FillRect(canvas, new Rect(x, py, len, 1), Blend.Lerp(pal.BeamWarm, pal.LensCore, 0.55f));
            if (len >= 3)
            {
                Shapes.FillRect(canvas, new Rect(x + len - 2, py, 2, 1), pal.LensCore);
            }
        }
    }

    private static void DrawHeadlandAndLighthouse(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float rootLight,
        float light,
        float lensGlow)
    {
        Span<ShapePoint> far = stackalloc ShapePoint[HeadlandFarPoints.Length];
        for (int i = 0; i < HeadlandFarPoints.Length; i++)
        {
            far[i] = P(X(w, HeadlandFarPoints[i].X), Y(h, HeadlandFarPoints[i].Y));
        }

        uint rockFar = Blend.Lerp(0xFF030B13u, 0xFF0C2230u, rootLight);
        uint rockNearTop = Blend.Lerp(0xFF081A27u, 0xFF1A4052u, rootLight);
        uint rockNearLow = Blend.Lerp(0xFF020A11u, 0xFF071722u, rootLight);
        uint rockRim = Blend.Lerp(0xFF2B5B66u, 0xFF5E9FA6u, rootLight);

        Shapes.FillPolygon(canvas, far, rockFar);
        StrokeInkLoop(canvas, far, 1f);

        Span<ShapePoint> near = stackalloc ShapePoint[HeadlandNearPoints.Length];
        for (int i = 0; i < HeadlandNearPoints.Length; i++)
        {
            near[i] = P(X(w, HeadlandNearPoints[i].X), Y(h, HeadlandNearPoints[i].Y));
        }

        Shapes.FillPolygon(canvas, near, rockNearLow);

        int bandH = Math.Max(2, Y(h, 0.018f));
        int baseClamp = Y(h, 0.640f);
        Span<ShapePoint> ridge = stackalloc ShapePoint[18];
        for (int i = 0; i < near.Length; i++)
        {
            ridge[i] = near[i];
        }

        for (int i = 0; i < near.Length; i++)
        {
            ShapePoint src = near[near.Length - 1 - i];
            ridge[near.Length + i] = new ShapePoint(src.X, Math.Min(baseClamp, (int)src.Y + bandH));
        }

        Shapes.FillPolygon(canvas, ridge[..(near.Length * 2)], rockNearTop);
        StrokeInkLoop(canvas, near, 1f);

        Span<ShapePoint> rockHi = stackalloc ShapePoint[5];
        rockHi[0] = P(X(w, 0.055f), Y(h, 0.615f));
        rockHi[1] = P(X(w, 0.105f), Y(h, 0.601f));
        rockHi[2] = P(X(w, 0.160f), Y(h, 0.597f));
        rockHi[3] = P(X(w, 0.215f), Y(h, 0.607f));
        rockHi[4] = P(X(w, 0.265f), Y(h, 0.623f));
        Shapes.StrokePolyline(canvas, rockHi, rockRim, 1f);
        Shapes.StrokeLine(canvas, P(X(w, 0.120f), Y(h, 0.606f)),
            P(X(w, 0.100f), Y(h, 0.628f)), InkContour, 1f);
        Shapes.StrokeLine(canvas, P(X(w, 0.200f), Y(h, 0.603f)),
            P(X(w, 0.222f), Y(h, 0.626f)), InkContour, 1f);

        int lx = X(w, 0.155f);
        int baseY = Y(h, 0.607f);
        int topY = Y(h, 0.431f);
        int baseHalf = Math.Max(3, X(w, 0.024f));
        int topHalf = Math.Max(2, X(w, 0.015f));

        // Lighthouse plinth and tapered stone tower.
        int plinthHalf = baseHalf + Math.Max(1, X(w, 0.008f));
        int plinthH = Math.Max(2, Y(h, 0.016f));
        Rect plinthRect = new(lx - plinthHalf, baseY - Math.Max(1, Y(h, 0.008f)), plinthHalf * 2, plinthH);
        Shapes.FillRect(canvas, plinthRect, 0xFF08141Fu);
        Shapes.StrokeRect(canvas, plinthRect, InkContour, 1);

        uint towerTone = Blend.Lerp(0xFF8EA3A3u, 0xFFE5DCC0u, rootLight);
        uint towerShade = Blend.Lerp(0xFF10293Au, 0xFF0A1B28u, rootLight);
        uint towerRim = Blend.Lerp(0xFF6A4A22u, 0xFFE6B45Au, rootLight);
        Span<ShapePoint> tower = stackalloc ShapePoint[4];
        tower[0] = new ShapePoint(lx - baseHalf, baseY);
        tower[1] = new ShapePoint(lx - topHalf, topY);
        tower[2] = new ShapePoint(lx + topHalf, topY);
        tower[3] = new ShapePoint(lx + baseHalf, baseY);
        Shapes.FillPolygon(canvas, tower, towerTone);

        Span<ShapePoint> face = stackalloc ShapePoint[4];
        face[0] = new ShapePoint(lx + (topHalf / 3), topY);
        face[1] = new ShapePoint(lx + topHalf, topY);
        face[2] = new ShapePoint(lx + baseHalf, baseY);
        face[3] = new ShapePoint(lx + (baseHalf / 3), baseY);
        Shapes.FillPolygon(canvas, face, towerShade);

        int rimW = Math.Max(1, topHalf / 3);
        face[0] = new ShapePoint(lx - topHalf, topY);
        face[1] = new ShapePoint(lx - topHalf + rimW, topY);
        face[2] = new ShapePoint(lx - baseHalf + rimW, baseY);
        face[3] = new ShapePoint(lx - baseHalf, baseY);
        Shapes.FillPolygon(canvas, face, towerRim);

        const float bandTop = 0.22f;
        const float bandBot = 0.32f;
        int bandY0 = Y(h, 0.431f + ((0.607f - 0.431f) * bandTop));
        int bandY1 = Y(h, 0.431f + ((0.607f - 0.431f) * bandBot));
        int halfBand0 = (int)(topHalf + ((baseHalf - topHalf) * bandTop));
        int halfBand1 = (int)(topHalf + ((baseHalf - topHalf) * bandBot));
        face[0] = new ShapePoint(lx - halfBand0, bandY0);
        face[1] = new ShapePoint(lx + halfBand0, bandY0);
        face[2] = new ShapePoint(lx + halfBand1, bandY1);
        face[3] = new ShapePoint(lx - halfBand1, bandY1);
        Shapes.FillPolygon(canvas, face, Blend.Lerp(0xFF1A2B36u, 0xFF375764u, rootLight));

        StrokeInkLoop(canvas, tower, 1f);

        int slitW = Math.Max(1, X(w, 0.0022f));
        int slitH = Math.Max(2, Y(h, 0.019f));
        Shapes.FillRect(canvas, new Rect(lx - (slitW / 2), Y(h, 0.492f), slitW, slitH), InkContour);
        Shapes.FillRect(canvas, new Rect(lx - (slitW / 2), Y(h, 0.492f), slitW, 1),
            Blend.Lerp(pal.BrassDark, pal.Brass, 0.6f));

        // Gallery deck.
        int galleryHalf = Math.Max(topHalf + 1, X(w, 0.026f));
        int galleryH = Math.Max(3, Y(h, 0.012f));
        Rect galleryRect = new(lx - galleryHalf, topY - galleryH, galleryHalf * 2, galleryH);
        Shapes.FillRect(canvas, galleryRect, pal.IronHousing);
        Shapes.StrokeRect(canvas, galleryRect, InkContour, 1);
        if (galleryRect.Height > 2 && galleryRect.Width > 2)
        {
            Shapes.FillRect(canvas, new Rect(galleryRect.X + 1, galleryRect.Y + 1, galleryRect.Width - 2, 1),
                Blend.Lerp(0xFF2A4D58u, 0xFF7AB8BEu, rootLight));
        }

        // Lantern room with hard cel amber glass.
        int lanternH = Math.Max(4, Y(h, 0.030f));
        int lanternBottom = topY - galleryH;
        int lanternTop = lanternBottom - lanternH;
        int lanternHalf = Math.Max(2, X(w, 0.0135f));
        Rect lanternRect = new(lx - lanternHalf, lanternTop, lanternHalf * 2, lanternH);
        Shapes.FillRect(canvas, lanternRect, pal.IronHousing);

        int glassX = lanternRect.X + 1;
        int glassY = lanternRect.Y + 1;
        int glassW = Math.Max(1, lanternRect.Width - 2);
        int glassH = Math.Max(1, lanternRect.Height - 2);
        Rect glassRect = new(glassX, glassY, glassW, glassH);
        uint glassTop = Blend.Lerp(pal.BrassLight, pal.LensHalo, 0.45f);
        uint glassBottom = Blend.Lerp(pal.BrassDark, pal.Brass, 0.65f);
        Shapes.FillRect(canvas, glassRect, glassBottom);
        Shapes.FillRect(canvas, new Rect(glassX, glassY, glassW, Math.Max(1, glassH / 2)), glassTop);

        int barW = 1;
        int barX1 = glassX + (glassW / 3);
        int barX2 = glassX + ((glassW * 2) / 3);
        Shapes.FillRect(canvas, new Rect(barX1, glassY, barW, glassH), pal.IronEdge);
        Shapes.FillRect(canvas, new Rect(barX2, glassY, barW, glassH), pal.IronEdge);

        float pulse = lensGlow;
        uint coreColor = Blend.Lerp(pal.BrassLight, 0xFFFFF6D0u, Math.Clamp((pulse - 0.88f) / 0.22f, 0f, 1f));
        int coreW = Math.Max(2, (glassW * 46) / 100);
        int coreH = Math.Max(1, (glassH * 58) / 100);
        Rect coreRect = new(lx - (coreW / 2), glassY + ((glassH - coreH) / 2), coreW, coreH);
        Shapes.FillRect(canvas, coreRect, coreColor);
        Shapes.FillRect(canvas, new Rect(coreRect.X, coreRect.Y, coreRect.Width, Math.Max(1, coreRect.Height / 2)), pal.LensCore);
        Shapes.StrokeRect(canvas, lanternRect, InkContour, 1);

        // Pointed iron roof and finial.
        int roofPad = Math.Max(1, X(w, 0.006f));
        int roofH = Math.Max(3, Y(h, 0.040f));
        Span<ShapePoint> roof = stackalloc ShapePoint[3];
        roof[0] = new ShapePoint(lx - lanternHalf - roofPad, lanternTop);
        roof[1] = new ShapePoint(lx + lanternHalf + roofPad, lanternTop);
        roof[2] = new ShapePoint(lx, lanternTop - roofH);
        Shapes.FillPolygon(canvas, roof, pal.IronHousing);
        StrokeInkLoop(canvas, roof, 1f);
        Shapes.StrokeLine(canvas,
            new ShapePoint(roof[0].X + 2, lanternTop - 1),
            new ShapePoint(lx - 1, lanternTop - roofH + 2),
            Blend.Lerp(0xFF2E5560u, 0xFF7AB8BEu, rootLight), 1f);
        int finialH = Math.Max(2, Y(h, 0.014f));
        int finialW = Math.Max(1, X(w, 0.0018f));
        int finialX = lx - (finialW / 2);
        int finialY = lanternTop - roofH - finialH;
        Shapes.FillRect(canvas, new Rect(finialX - 1, finialY, finialW + 2, finialH), InkContour);
        Shapes.FillRect(canvas, new Rect(finialX, finialY + 1, finialW, Math.Max(1, finialH - 1)), pal.IronEdge);

        // Ordered-stipple lamp glow, scaled by light layer and pulse.
        (int glowX, int glowY) = (X(w, 0.155f), Y(h, 0.402f));
        float glowAmt = rootLight * pulse * (0.65f + (0.35f * light));
        int r1 = Math.Max(8, X(w, 0.150f));
        int r2 = Math.Max(5, X(w, 0.082f));
        int r3 = Math.Max(3, X(w, 0.038f));
        FillStippleDisc(canvas, glowX, glowY, r1,
            Blend.WithAlpha(0xFFF2A12Au, (byte)Math.Clamp(56f * glowAmt, 0f, 80f)), 0.20f, 1, 0);
        FillStippleDisc(canvas, glowX, glowY, r2,
            Blend.WithAlpha(0xFFF2A12Au, (byte)Math.Clamp(96f * glowAmt, 0f, 150f)), 0.34f, 2, 1);
        FillStippleDisc(canvas, glowX, glowY, r3,
            Blend.WithAlpha(0xFFFFE292u, (byte)Math.Clamp(150f * glowAmt, 0f, 210f)), 0.52f, 3, 2);
    }

    private static void DrawSea(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float rootWater,
        float water,
        float rootLight,
        float lensGlow,
        float t,
        bool reduced,
        Rect stackPx)
    {
        int seaTop = Y(h, 0.638f);
        int seaMid = Y(h, 0.735f);
        int seaLow = Y(h, 0.845f);

        uint seaBand0 = Blend.Lerp(0xFF134754u, 0xFF1C6676u, rootLight);
        uint seaBand1 = Blend.Lerp(0xFF0A2633u, 0xFF0E3442u, rootLight);
        uint seaBand2 = Blend.Lerp(0xFF061823u, 0xFF081F2Cu, rootLight);
        uint seaBand3 = Blend.Lerp(0xFF030C14u, 0xFF05131Cu, rootLight);

        FillBand(canvas, seaTop, seaMid, seaBand0);
        FillBand(canvas, seaMid, seaLow, seaBand1);
        FillBand(canvas, seaLow, h, seaBand2);
        int deepTop = Math.Max(seaLow, h - Math.Max(2, h / 8));
        FillBand(canvas, deepTop, h, seaBand3);
        FillDitherSeam(canvas, 0, w, seaMid - 1, 2, seaBand0, seaBand1);
        FillDitherSeam(canvas, 0, w, seaLow - 1, 2, seaBand1, seaBand2);
        FillDitherSeam(canvas, 0, w, deepTop - 1, 2, seaBand2, seaBand3);

        int horizonInk = Math.Max(1, h / 300);
        Shapes.FillRect(canvas, new Rect(0, seaTop, w, horizonInk), InkContour);
        Shapes.FillRect(canvas, new Rect(0, seaTop + horizonInk, w, 1),
            Blend.Lerp(seaBand0, pal.WaveLine, 0.65f * rootLight));

        float motionPhase = reduced || water <= 0f ? 0f : t * 0.85f * water;
        Span<ShapePoint> wave = stackalloc ShapePoint[19];
        Span<ShapePoint> crest = stackalloc ShapePoint[17];
        uint waveInk = InkContour;
        float lightWater = Math.Clamp(rootWater, 0.55f, 1f);
        const int segments = 16;
        for (int k = 0; k < 5; k++)
        {
            float baseF = 0.664f + (k * 0.049f);
            float ampF = 0.0065f + (k * 0.0022f);
            float phase = motionPhase * (1f + (k * 0.12f));
            for (int i = 0; i <= segments; i++)
            {
                float fx = i / (float)segments;
                float waveF = MathF.Sin((fx * (14f + (k * 1.7f))) + (k * 1.5f) + phase);
                float jitter = (Grain.Noise01(i, k, 0x5EA1u) - 0.5f) * 0.003f;
                int wx = X(w, fx);
                int wy = Y(h, baseF + (waveF * ampF) + jitter);
                wave[i] = new ShapePoint(wx, wy);
                crest[i] = new ShapePoint(wx, Math.Min(h - 1, wy + 1));
            }

            wave[segments + 1] = new ShapePoint(w, h);
            wave[segments + 2] = new ShapePoint(0, h);

            uint body = k switch
            {
                0 => Blend.Lerp(0xFF0B2A36u, seaBand1, lightWater),
                1 => Blend.Lerp(0xFF081F2Bu, 0xFF0E3443u, lightWater),
                2 => Blend.Lerp(0xFF061925u, 0xFF0A2735u, lightWater),
                3 => Blend.Lerp(0xFF04121Bu, 0xFF071D28u, lightWater),
                _ => Blend.Lerp(0xFF020A11u, 0xFF04121Au, lightWater),
            };
            uint bodyHi = k switch
            {
                0 => Blend.Lerp(0xFF155563u, 0xFF3A8D9Bu, lightWater),
                1 => Blend.Lerp(0xFF103E4Du, 0xFF2A7282u, lightWater),
                2 => Blend.Lerp(0xFF0C3040u, 0xFF1F5F6Eu, lightWater),
                3 => Blend.Lerp(0xFF092431u, 0xFF174957u, lightWater),
                _ => Blend.Lerp(0xFF061A25u, 0xFF113B47u, lightWater),
            };

            Shapes.FillPolygon(canvas, wave, body);
            Shapes.StrokePolyline(canvas, wave[..(segments + 1)], waveInk, 1.2f);
            Shapes.StrokePolyline(canvas, crest[..(segments + 1)], bodyHi, 1f);

            for (int i = 2; i < segments; i += 3)
            {
                float fx = i / (float)segments;
                float waveF = MathF.Sin((fx * (14f + (k * 1.7f))) + (k * 1.5f) + phase);
                if (waveF < 0.55f)
                {
                    continue;
                }

                int gx = (int)wave[i].X;
                int gy = (int)wave[i].Y;
                if (stackPx.Contains(gx, gy))
                {
                    continue;
                }

                bool bright = reduced || water <= 0f || MathF.Sin((t * 1.2f) + i + k) > 0f;
                uint foam = k < 2 ? pal.RainCream : pal.RainCyan;
                if (!bright)
                {
                    foam = Blend.Lerp(foam, bodyHi, 0.5f);
                }

                int len = Math.Max(2, X(w, 0.010f));
                Shapes.FillRect(canvas, new Rect(gx - 1, gy, len, 1), foam);
                Shapes.FillRect(canvas, new Rect(gx + len - 2, gy + 1, 1, 1), Blend.Lerp(foam, body, 0.35f));
            }
        }

        // Bold broken swell highlights with ink under-shadow, kept away from the stack center.
        uint glintShadow = Blend.Lerp(InkContour, seaBand3, 0.25f);
        foreach ((float sx, float sy, float sw, uint sc) in SwellGlints)
        {
            int gx = X(w, sx);
            int gy = Y(h, sy);
            if (stackPx.Contains(gx, gy))
            {
                continue;
            }

            bool bright = reduced || water <= 0f || MathF.Sin((t * 1.35f) + (sx * 38f)) >= 0f;
            uint col = Blend.Lerp(sc, pal.WaveLine, 0.35f);
            col = Blend.Lerp(seaBand2, col, rootWater);
            if (!bright)
            {
                col = Blend.Lerp(col, seaBand2, 0.35f);
            }

            int len = Math.Max(3, X(w, sw));
            int gap = Math.Max(1, len / 5);
            int lenA = Math.Max(2, (len - gap) / 2);
            int lenB = Math.Max(0, len - gap - lenA);
            Shapes.FillRect(canvas, new Rect(gx, gy + 1, len, 1), glintShadow);
            Shapes.FillRect(canvas, new Rect(gx, gy, lenA, 1), col);
            if (lenB > 0)
            {
                Shapes.FillRect(canvas, new Rect(gx + lenA + gap, gy, lenB, 1), col);
            }
        }

        // Warm lighthouse reflection path on the left water, broken into crisp dashes.
        int lx = X(w, 0.155f);
        int reflTop = seaTop + Y(h, 0.008f);
        int reflStep = Math.Max(2, Y(h, 0.024f));
        float reflShim = reduced || water <= 0f ? 0f : t * 1.2f * water;
        for (int i = 0; i < 14; i++)
        {
            int yy = reflTop + (i * reflStep);
            if (yy >= h)
            {
                break;
            }

            float fade = 1f - (i / 14f);
            int segW = Math.Max(2, X(w, 0.012f + (0.050f * (i / 14f))));
            float wob = (MathF.Sin((i * 1.7f) + reflShim) * 0.008f * w)
                + ((Grain.Noise01(i, 3, 0xBEA2u) - 0.5f) * 0.018f * w);
            int cx = lx + (int)MathF.Round(wob);
            uint color = i % 3 == 0 ? pal.BrassLight : i % 3 == 1 ? pal.LensHalo : pal.BeamWarm;
            color = Blend.Lerp(seaBand2, color, Math.Clamp((0.40f + (0.60f * fade)) * rootWater * lensGlow, 0f, 1f));
            int dash = (i % 2 == 0) ? segW : Math.Max(2, (segW * 2) / 3);
            int dashX = cx - (dash / 2);
            Shapes.FillRect(canvas, new Rect(dashX + 1, yy + 1, dash, 1), glintShadow);
            Shapes.FillRect(canvas, new Rect(dashX, yy, dash, 1), color);
        }

        // Sparse cool sea glints across the open water.
        int glintStepX = Math.Max(8, w / 46);
        int glintStepY = Math.Max(4, h / 40);
        for (int gy = Y(h, 0.66f); gy < h; gy += glintStepY)
        {
            for (int gx = glintStepX / 2; gx < X(w, 0.72f); gx += glintStepX)
            {
                if (stackPx.Contains(gx, gy))
                {
                    continue;
                }

                float n = Grain.Noise01(gx, gy, 0xC0DEu);
                if (n < 0.90f)
                {
                    continue;
                }

                bool bright = reduced || water <= 0f || MathF.Sin((t * 1.9f) + (n * 45f)) >= 0f;
                uint color = n > 0.965f ? pal.RainCream : n > 0.93f ? pal.RainCyan : pal.WaveLine;
                float mix = Math.Clamp((0.40f + ((n - 0.90f) * 3.5f)) * rootWater * WaterScale(water), 0f, 1f);
                color = Blend.Lerp(seaBand2, color, mix);
                if (!bright)
                {
                    color = Blend.Lerp(seaBand2, color, 0.55f);
                }

                int len = Math.Max(1, X(w, 0.006f + (n * 0.020f)));
                Shapes.FillRect(canvas, new Rect(gx, gy, len, 1), color);
            }
        }
    }

    private static float WaterScale(float water) => 0.55f + (0.45f * water);

    private static void DrawQuayAndRail(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float rootWater,
        float water,
        float rootLight,
        float t,
        bool reduced,
        Rect stackPx)
    {
        Span<ShapePoint> quay = stackalloc ShapePoint[6];
        quay[0] = new ShapePoint(X(w, 0.440f), Y(h, 0.874f));
        quay[1] = new ShapePoint(X(w, 0.580f), Y(h, 0.828f));
        quay[2] = new ShapePoint(w, Y(h, 0.786f));
        quay[3] = new ShapePoint(w, h);
        quay[4] = new ShapePoint(X(w, 0.380f), h);
        quay[5] = new ShapePoint(X(w, 0.402f), Y(h, 0.915f));

        uint stoneMid = Blend.Lerp(0xFF06141Du, 0xFF123542u, rootWater);
        uint stoneDeep = Blend.Lerp(0xFF030B12u, 0xFF07161Fu, rootWater);
        uint stoneRim = Blend.Lerp(0xFF143C48u, 0xFF2A6673u, rootLight);
        Shapes.FillPolygon(canvas, quay, stoneDeep);

        int bandOff = Math.Max(3, Y(h, 0.090f));
        Span<ShapePoint> slab = stackalloc ShapePoint[6];
        slab[0] = quay[0];
        slab[1] = quay[1];
        slab[2] = quay[2];
        slab[3] = new ShapePoint(w, (int)quay[2].Y + bandOff);
        slab[4] = new ShapePoint((int)quay[1].X, (int)quay[1].Y + bandOff);
        slab[5] = new ShapePoint((int)quay[0].X, (int)quay[0].Y + bandOff);
        Shapes.FillPolygon(canvas, slab, stoneMid);
        StrokeInkLoop(canvas, quay, 1.4f);

        // Top deck facet catches cold sky light and warm spill.
        Span<ShapePoint> deck = stackalloc ShapePoint[6];
        deck[0] = new ShapePoint(X(w, 0.440f), Y(h, 0.874f));
        deck[1] = new ShapePoint(X(w, 0.580f), Y(h, 0.828f));
        deck[2] = new ShapePoint(w, Y(h, 0.786f));
        deck[3] = new ShapePoint(w, Y(h, 0.824f));
        deck[4] = new ShapePoint(X(w, 0.580f), Y(h, 0.876f));
        deck[5] = new ShapePoint(X(w, 0.462f), Y(h, 0.904f));
        uint deckHi = Blend.Lerp(0xFF17414Du, 0xFF327886u, rootLight);
        uint deckLo = Blend.Lerp(0xFF0A202Bu, 0xFF164350u, rootLight);
        Shapes.FillPolygon(canvas, deck, deckLo);
        StrokeInkLoop(canvas, deck, 1f);
        for (int i = 0; i < 5; i++)
        {
            float fx = 0.52f + (i * 0.09f);
            int dx = X(w, fx);
            int dy = QuayTopY(h, fx) + Math.Max(2, Y(h, 0.012f)) + ((i % 2) * Math.Max(1, Y(h, 0.008f)));
            Shapes.FillRect(canvas, new Rect(dx, dy, Math.Max(2, X(w, 0.020f)), 1), deckHi);
        }

        Span<ShapePoint> lip = stackalloc ShapePoint[3];
        lip[0] = quay[0];
        lip[1] = quay[1];
        lip[2] = quay[2];
        Shapes.StrokePolyline(canvas, lip, InkContour, 1f);
        Span<ShapePoint> lipHi = stackalloc ShapePoint[3];
        lipHi[0] = new ShapePoint(lip[0].X, lip[0].Y + 1f);
        lipHi[1] = new ShapePoint(lip[1].X, lip[1].Y + 1f);
        lipHi[2] = new ShapePoint(lip[2].X, lip[2].Y + 1f);
        Shapes.StrokePolyline(canvas, lipHi, Blend.Lerp(pal.RailAmber, pal.LensHalo, 0.25f), 1f);

        // Stone courses and vertical joints.
        for (int k = 0; k < 3; k++)
        {
            int off = (int)(h * (0.055f + (k * 0.060f)));
            Shapes.StrokeLine(canvas,
                new ShapePoint(X(w, 0.470f), QuayTopY(h, 0.470f) + off),
                new ShapePoint(w, QuayTopY(h, 1.0f) + off),
                Blend.Lerp(InkContour, stoneDeep, 0.2f),
                1f);
        }

        for (int i = 0; i < 8; i++)
        {
            float fx = 0.520f + (i * 0.062f);
            int jx = X(w, fx);
            int jy = QuayTopY(h, fx) + Y(h, 0.016f);
            int len = Math.Max(2, Y(h, 0.050f + ((i % 2) * 0.025f)));
            Shapes.StrokeLine(canvas,
                new ShapePoint(jx, jy),
                new ShapePoint(jx - X(w, 0.004f), jy + len),
                Blend.Lerp(InkContour, stoneDeep, 0.2f),
                1f);
            Shapes.StrokeLine(canvas,
                new ShapePoint(jx + 1, jy + 1),
                new ShapePoint(jx + 1 - X(w, 0.004f), jy + len),
                stoneRim,
                1f);
        }

        // Wet glints across the stone deck.
        float wetPhase = reduced || water <= 0f ? 0f : t * 1.1f * water;
        for (int i = 0; i < 18; i++)
        {
            float n = Grain.Noise01(i, 3, 0x5EEDu);
            float fx = 0.490f + (n * 0.480f);
            int sx = X(w, fx);
            int topY = QuayTopY(h, fx);
            int sy = topY + Y(h, 0.020f + (Grain.Noise01(i, 9, 0x5EEDu) * 0.150f));
            if (stackPx.Contains(sx, sy))
            {
                continue;
            }

            bool bright = reduced || water <= 0f || MathF.Sin(wetPhase + (i * 1.3f)) > 0f;
            int len = Math.Max(2, X(w, 0.010f + (Grain.Noise01(i, 21, 0x5EEDu) * 0.034f)));
            uint color = fx < 0.66f ? pal.RailAmber : n > 0.55f ? pal.BrassLight : pal.RainCyan;
            color = Blend.Lerp(stoneMid, color, Math.Clamp((0.55f + (n * 0.35f)) * rootWater, 0f, 1f));
            if (!bright)
            {
                color = Blend.Lerp(stoneMid, color, 0.55f);
            }

            Shapes.FillRect(canvas, new Rect(sx, sy, len, 1), color);
        }

        // Simple iron quay railing: two rails and five stanchions.
        int postHeight = Math.Max(5, Y(h, 0.098f));
        Span<ShapePoint> rail = stackalloc ShapePoint[11];
        Span<ShapePoint> railInk = stackalloc ShapePoint[11];
        for (int i = 0; i < rail.Length; i++)
        {
            float fx = 0.478f + ((i / (float)(rail.Length - 1)) * 0.518f);
            int rx = X(w, fx);
            int ry = QuayTopY(h, fx) - postHeight;
            rail[i] = new ShapePoint(rx, ry);
            railInk[i] = new ShapePoint(rx, ry + 1);
        }

        Shapes.StrokePolyline(canvas, railInk, InkContour, 1f);
        Shapes.StrokePolyline(canvas, rail, pal.RailIron, 1f);
        uint railHi = Blend.Lerp(pal.RailAmber, pal.LensHalo, 0.25f);
        for (int i = 0; i < rail.Length - 1; i += 2)
        {
            Shapes.StrokeLine(canvas, rail[i], rail[i + 1], railHi, 1f);
        }

        Span<ShapePoint> midRail = stackalloc ShapePoint[11];
        Span<ShapePoint> midInk = stackalloc ShapePoint[11];
        for (int i = 0; i < rail.Length; i++)
        {
            int my = (int)MathF.Round(rail[i].Y + (postHeight * 0.46f));
            midRail[i] = new ShapePoint(rail[i].X, my);
            midInk[i] = new ShapePoint(rail[i].X, my + 1);
        }

        Shapes.StrokePolyline(canvas, midInk, InkContour, 1f);
        Shapes.StrokePolyline(canvas, midRail, Blend.Lerp(pal.RailIron, 0xFF1A3E49u, 0.35f), 1f);

        int postW = Math.Max(2, X(w, 0.0038f));
        int postHalf = postW / 2;
        int capH = Math.Max(1, Y(h, 0.007f));
        foreach (float fx in RailPostFractions)
        {
            int px = X(w, fx);
            int top = QuayTopY(h, fx) - postHeight;
            int bot = QuayTopY(h, fx) + Y(h, 0.010f);
            Rect postRect = new(px - postHalf, top, postW, Math.Max(3, bot - top));
            Rect capRect = new(px - postHalf - Math.Max(1, postW / 2), top - capH, postW + Math.Max(2, postW), capH);
            Shapes.FillRect(canvas,
                new Rect(postRect.X - 1, postRect.Y - 1, postRect.Width + 2, postRect.Height + 2), InkContour);
            Shapes.FillRect(canvas,
                new Rect(capRect.X - 1, capRect.Y - 1, capRect.Width + 2, capRect.Height + 2), InkContour);
            Shapes.FillRect(canvas, postRect, pal.RailIron);
            Shapes.FillRect(canvas, capRect, pal.RailIron);
            Shapes.FillRect(canvas,
                new Rect(postRect.X, postRect.Y, 1, postRect.Height),
                Blend.Lerp(pal.RailAmber, pal.LensHalo, 0.15f));
            Shapes.FillRect(canvas,
                new Rect(capRect.X + 1, capRect.Y, Math.Max(1, capRect.Width - 2), 1),
                Blend.Lerp(pal.BrassLight, pal.RailAmber, 0.45f));
            Shapes.FillRect(canvas,
                new Rect(postRect.X + postRect.Width - 1, postRect.Y, 1, postRect.Height),
                Blend.Lerp(pal.RailIron, InkContour, 0.45f));
        }
    }

    private static void DrawMascotLedge(Canvas canvas, DrownedKeeperPalette pal, int w, int h)
    {
        Span<ShapePoint> ledge = stackalloc ShapePoint[MascotLedgePoints.Length];
        for (int i = 0; i < MascotLedgePoints.Length; i++)
        {
            ledge[i] = P(X(w, MascotLedgePoints[i].X), Y(h, MascotLedgePoints[i].Y));
        }

        Shapes.FillPolygon(canvas, ledge, 0xFF050F18u);

        Span<ShapePoint> top = stackalloc ShapePoint[6];
        top[0] = ledge[1];
        top[1] = ledge[2];
        top[2] = ledge[3];
        top[3] = ledge[4];
        top[4] = ledge[5];
        top[5] = new ShapePoint(X(w, 0.790f), Y(h, 0.856f));
        uint topHi = Blend.Lerp(pal.QuayHighlight, 0xFF3A7C89u, 0.55f);
        uint topLo = Blend.Lerp(topHi, pal.QuayStone, 0.55f);
        Shapes.FillPolygon(canvas, top, topLo);

        Span<ShapePoint> topLit = stackalloc ShapePoint[4];
        topLit[0] = ledge[1];
        topLit[1] = ledge[2];
        topLit[2] = ledge[3];
        topLit[3] = new ShapePoint(X(w, 0.790f), Y(h, 0.856f));
        Shapes.FillPolygon(canvas, topLit, topHi);
        StrokeInkLoop(canvas, ledge, 1.2f);
        Shapes.StrokePolyline(canvas, top[..5], Blend.Lerp(0xFF3E727Cu, 0xFF76B8BEu, 0.5f), 1f);
        Shapes.StrokePolyline(canvas, top[..3], pal.RailAmber, 1f);
    }

    private void DrawMascot(Canvas canvas, WelcomeSceneFrame frame, int w, int h, float bob, Rect stackPx)
    {
        Rect dest = GetMascotPixelRect(w, h, bob);
        float timeSec = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        MascotHiResScene mascotScene = new(
            frame.MascotCandidate,
            frame.MascotState,
            timeSec,
            LookX: -0.28f,
            LookY: -0.14f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        _mascot.Render(canvas, mascotScene, dest, stackPx);
    }

    private static void DrawRain(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float particles,
        float phase,
        bool reducedMotion,
        Rect stackPx,
        Rect logoPx,
        Rect mascotPx)
    {
        DrawRainPass(canvas, pal, w, h, particles, phase, reducedMotion, stackPx, logoPx, mascotPx, 130, false);
        DrawRainPass(canvas, pal, w, h, particles, phase, reducedMotion, stackPx, logoPx, mascotPx, 20, true);
    }

    private static void DrawRainPass(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float particles,
        float phase,
        bool reducedMotion,
        Rect stackPx,
        Rect logoPx,
        Rect mascotPx,
        int count,
        bool front)
    {
        uint seed = front ? 0xF20A7u : 0x2A1Bu;
        int slide = reducedMotion ? 0 : (int)MathF.Round(phase * (front ? 0.22f : 0.16f) * h);
        for (int i = 0; i < count; i++)
        {
            if (particles < 1f && Grain.Noise01(i, 5, seed) > particles)
            {
                continue;
            }

            float n1 = Grain.Noise01(i, 1, seed);
            float n2 = Grain.Noise01(i, 2, seed);
            float n3 = Grain.Noise01(i, 3, seed);
            float n4 = Grain.Noise01(i, 4, seed);
            int px = (int)MathF.Round(((n1 * 1.06f) - 0.03f) * w);
            int py = (int)MathF.Round(((n2 * h) + slide) % h);
            int len = front
                ? Math.Max(3, (int)MathF.Round((5f + (n3 * 5f)) * (h / 160f)))
                : Math.Max(2, (int)MathF.Round((3f + (n3 * 4f)) * (h / 160f)));
            int ex = px - (len / 3);
            int ey = py + len;
            if (SegmentHitsRect(stackPx, px, py, ex, ey)
                || SegmentHitsRect(logoPx, px, py, ex, ey)
                || SegmentHitsRect(mascotPx, px, py, ex, ey))
            {
                continue;
            }

            uint color = front
                ? (n4 > 0.55f ? pal.BrassLight : pal.GlassTop)
                : n4 > 0.72f ? pal.RainCyan : n4 > 0.42f ? 0xFFB7D7D6u : n4 > 0.2f ? pal.RainCream : pal.BrassLight;
            if (!front && n3 < 0.18f
                && !stackPx.Contains(ex, ey + 1)
                && !logoPx.Contains(ex, ey + 1)
                && !mascotPx.Contains(ex, ey + 1))
            {
                Shapes.FillRect(canvas, new Rect(ex, ey + 1, 1, 1), color);
            }

            if (front)
            {
                Shapes.StrokeLine(canvas, new ShapePoint(px + 1, py), new ShapePoint(ex + 1, ey), InkContour, 1f);
            }

            Shapes.StrokeLine(canvas, new ShapePoint(px, py), new ShapePoint(ex, ey), color, 1f);
        }
    }

    private static void DrawInputPocket(Canvas canvas, DrownedKeeperPalette pal, int w, int h, Rect stackPx)
    {
        Rect panel = stackPx.Intersect(new Rect(0, 0, w, h));
        if (panel.Width <= 0 || panel.Height <= 0)
        {
            return;
        }

        int cx = panel.X + (panel.Width / 2);
        int cy = panel.Y + (panel.Height / 2);
        int rx = Math.Max(4, (panel.Width * 68) / 100);
        int ry = Math.Max(3, (panel.Height * 72) / 100);
        FillBlockDitherEllipse(canvas, cx, cy, rx, ry, Blend.WithAlpha(pal.StackCalm, 150), 0.36f);
    }

    private static bool SegmentHitsRect(Rect rect, int x0, int y0, int x1, int y1)
    {
        int minX = Math.Min(x0, x1);
        int maxX = Math.Max(x0, x1);
        int minY = Math.Min(y0, y1);
        int maxY = Math.Max(y0, y1);
        return minX < rect.Right && maxX >= rect.X && minY < rect.Bottom && maxY >= rect.Y;
    }

    private static void FillBlockDitherEllipse(
        Canvas canvas,
        int cx,
        int cy,
        int rx,
        int ry,
        uint color,
        float density)
    {
        if ((color >> 24) == 0u || rx <= 0 || ry <= 0)
        {
            return;
        }

        float maxAmount = Math.Clamp(density, 0f, 1f) * 16f;
        if (maxAmount <= 0f)
        {
            return;
        }

        int width = canvas.Width;
        int height = canvas.Height;
        int x0 = Math.Max(0, cx - rx);
        int x1 = Math.Min(width - 1, cx + rx);
        int y0 = Math.Max(0, cy - ry);
        int y1 = Math.Min(height - 1, cy + ry);
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        float invRx = 1f / rx;
        float invRy = 1f / ry;
        Span<uint> pixels = canvas.Pixels;
        bool opaque = (color >> 24) == 0xFFu;
        for (int y = y0; y <= y1; y++)
        {
            float ny = (y - cy) * invRy;
            int row = y * width;
            for (int x = x0; x <= x1; x++)
            {
                float nx = (x - cx) * invRx;
                float d2 = (nx * nx) + (ny * ny);
                if (d2 >= 1f)
                {
                    continue;
                }

                float fall = 1f - d2;
                if (Dither.Bayer4(x, y) >= maxAmount * fall * fall)
                {
                    continue;
                }

                int index = row + x;
                pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
            }
        }
    }

    private Canvas GetLowResCanvas(int width, int height)
    {
        Canvas? low = _lowRes;
        if (low is null)
        {
            low = new Canvas(width, height);
            _lowRes = low;
        }
        else if (low.Width != width || low.Height != height)
        {
            low.Resize(width, height);
        }
        else
        {
            low.Clear(0);
        }

        return low;
    }

    private static int BackgroundBlock(int width, int height)
    {
        float scale = MathF.Min(width / 300f, height / 160f);
        return Math.Clamp((int)MathF.Round(scale), 2, 4);
    }

    private static Rect ToLowRect(Rect rect, int block) =>
        new(
            rect.X / block,
            rect.Y / block,
            Math.Max(1, (rect.Width + block - 1) / block),
            Math.Max(1, (rect.Height + block - 1) / block));

    private static void UpscaleNearest(Canvas low, Canvas target, int block)
    {
        Span<uint> src = low.Pixels;
        Span<uint> dst = target.Pixels;
        int lowWidth = low.Width;
        int lowHeight = low.Height;
        int canvasWidth = target.Width;
        int canvasHeight = target.Height;
        int dstY = 0;
        for (int ly = 0; ly < lowHeight && dstY < canvasHeight; ly++)
        {
            int srcRow = ly * lowWidth;
            int rows = Math.Min(block, canvasHeight - dstY);
            for (int lx = 0; lx < lowWidth; lx++)
            {
                int dstX = lx * block;
                if (dstX >= canvasWidth)
                {
                    break;
                }

                int cols = Math.Min(block, canvasWidth - dstX);
                uint color = src[srcRow + lx];
                if ((color >> 24) == 0xFFu)
                {
                    for (int ry = 0; ry < rows; ry++)
                    {
                        dst.Slice(((dstY + ry) * canvasWidth) + dstX, cols).Fill(color);
                    }
                }
                else if ((color >> 24) != 0u)
                {
                    for (int ry = 0; ry < rows; ry++)
                    {
                        int row = (dstY + ry) * canvasWidth;
                        for (int rx = 0; rx < cols; rx++)
                        {
                            int index = row + dstX + rx;
                            dst[index] = Blend.Over(dst[index], color);
                        }
                    }
                }
            }

            dstY += block;
        }
    }

    private static void FillBand(Canvas canvas, int y0, int y1, uint color)
    {
        if (y1 <= y0)
        {
            return;
        }

        Shapes.FillRect(canvas, new Rect(0, y0, canvas.Width, y1 - y0), color);
    }

    private static void FillDitherSeam(Canvas canvas, int x0, int x1, int y, int rows, uint upper, uint lower)
    {
        Span<uint> pixels = canvas.Pixels;
        int width = canvas.Width;
        int height = canvas.Height;
        int ya = Math.Max(0, y);
        int yb = Math.Min(height, y + rows);
        int xa = Math.Max(0, x0);
        int xb = Math.Min(width, x1);
        int r = Math.Max(1, rows);
        for (int yy = ya; yy < yb; yy++)
        {
            int threshold = (int)(((yy - y + 0.5f) / r) * 16f);
            int row = yy * width;
            for (int xx = xa; xx < xb; xx++)
            {
                pixels[row + xx] = Dither.Bayer4(xx, yy) < threshold ? lower : upper;
            }
        }
    }

    private static void FillDitherPolygon(Canvas canvas, ReadOnlySpan<ShapePoint> points, uint color, float density)
    {
        if (points.Length < 3 || points.Length > 32 || (color >> 24) == 0u)
        {
            return;
        }

        float amount = Math.Clamp(density, 0f, 1f) * 16f;
        if (amount <= 0f)
        {
            return;
        }

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < points.Length; i++)
        {
            ShapePoint p = points[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        int x0 = Math.Max(0, (int)MathF.Floor(minX));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(0, (int)MathF.Floor(minY));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(maxY));
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        Span<float> xs = stackalloc float[32];
        Span<uint> pixels = canvas.Pixels;
        int width = canvas.Width;
        bool opaque = (color >> 24) == 0xFFu;
        for (int y = y0; y <= y1; y++)
        {
            float py = y + 0.5f;
            int count = 0;
            for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
            {
                ShapePoint a = points[i];
                ShapePoint b = points[j];
                if ((a.Y > py) != (b.Y > py))
                {
                    xs[count++] = a.X + (((py - a.Y) / (b.Y - a.Y)) * (b.X - a.X));
                }
            }

            if (count == 0)
            {
                continue;
            }

            xs[..count].Sort();
            int row = y * width;
            bool inside = (count & 1) == 1;
            int next = 0;
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f;
                while (next < count && !(px < xs[next]))
                {
                    inside = !inside;
                    next++;
                }

                if (!inside || Dither.Bayer4(x, y) >= amount)
                {
                    continue;
                }

                int index = row + x;
                pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
            }
        }
    }

    private static void FillStippleRect(Canvas canvas, Rect bounds, uint color, float density)
    {
        if ((color >> 24) == 0u)
        {
            return;
        }

        float amount = Math.Clamp(density, 0f, 1f) * 16f;
        if (amount <= 0f)
        {
            return;
        }

        Rect clip = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        Span<uint> pixels = canvas.Pixels;
        int width = canvas.Width;
        bool opaque = (color >> 24) == 0xFFu;
        for (int y = clip.Y; y < clip.Bottom; y++)
        {
            int row = y * width;
            for (int x = clip.X; x < clip.Right; x++)
            {
                if (Dither.Bayer4(x, y) >= amount)
                {
                    continue;
                }

                int index = row + x;
                pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
            }
        }
    }

    private static ShapePoint P(float x, float y) => new(MathF.Round(x), MathF.Round(y));

    private static void StrokeInkLoop(Canvas canvas, ReadOnlySpan<ShapePoint> points, float width)
    {
        if (points.Length == 0)
        {
            return;
        }

        Shapes.StrokePolyline(canvas, points, InkContour, width);
        if (points.Length > 2)
        {
            Shapes.StrokeLine(canvas, points[^1], points[0], InkContour, width);
        }
    }

    private static void FillStippleDisc(
        Canvas canvas,
        int cx,
        int cy,
        int radius,
        uint color,
        float density,
        int offsetX,
        int offsetY)
    {
        int r = Math.Max(0, radius);
        if ((color >> 24) == 0)
        {
            return;
        }

        long r2 = (long)r * r;
        float amount = Math.Clamp(density, 0f, 1f) * 16f;
        if (amount <= 0f)
        {
            return;
        }

        int width = canvas.Width;
        int height = canvas.Height;
        int yStart = Math.Max(0, cy - r);
        int yEnd = Math.Min(height - 1, cy + r);
        Span<uint> pixels = canvas.Pixels;
        bool opaque = (color >> 24) == 0xFFu;
        for (int y = yStart; y <= yEnd; y++)
        {
            long dy = y - cy;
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

            int xStart = Math.Max(0, cx - maxDx);
            int xEnd = Math.Min(width - 1, cx + maxDx);
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y + offsetY) < amount)
                {
                    mask |= 1 << k;
                }
            }

            int row = y * width;
            for (int key = 0; key < 4; key++)
            {
                if ((mask & (1 << key)) == 0)
                {
                    continue;
                }

                int residue = (key - offsetX) & 3;
                int start = xStart + ((residue - (xStart & 3)) & 3);
                for (int x = start; x <= xEnd; x += 4)
                {
                    int index = row + x;
                    pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static int QuayTopY(int h, float fx)
    {
        float fy = fx < 0.58f
            ? 0.874f - (0.046f * ((fx - 0.44f) / 0.14f))
            : 0.828f - (0.042f * ((fx - 0.58f) / 0.42f));
        return Y(h, fy);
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
