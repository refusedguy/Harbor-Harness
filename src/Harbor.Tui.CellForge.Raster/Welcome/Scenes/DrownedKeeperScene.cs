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
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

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

        // Minimum base brightness keeps the clean root complete with layers off.
        float rootLight = Math.Max(0.60f, light);
        float rootWater = Math.Max(0.60f, water);

        DrawSky(canvas, pal, w, h, rootLight, t, reduced);
        DrawBeam(canvas, pal, w, h, rootLight, BeamSweep(frame), particles);
        DrawHeadlandAndLighthouse(canvas, pal, w, h, rootLight, light, lensGlow);
        DrawSea(canvas, pal, w, h, rootWater, water, rootLight, lensGlow, t, reduced, stackPx);
        DrawQuayAndRail(canvas, pal, w, h, rootWater, water, rootLight, t, reduced, stackPx);

        if (mascotI > 0f)
        {
            DrawMascotLedge(canvas, pal, w, h);
        }

        if (particles > 0f)
        {
            DrawRain(canvas, pal, w, h, particles, RainPhase(frame), reduced, stackPx, logoPx);
        }

        DrawInputPocket(canvas, pal, w, h, stackPx);
        if (mascotI > 0f)
        {
            DrawMascot(canvas, frame, w, h, bob, stackPx);
        }

        FinishGrade(canvas, w, h, rootLight);
    }

    private static void DrawSky(Canvas canvas, DrownedKeeperPalette pal, int w, int h, float rootLight, float t, bool reduced)
    {
        int mid1 = Y(h, 0.30f);
        int mid2 = Y(h, 0.52f);
        int horizon = Y(h, 0.638f);
        Gradients.FillVertical(canvas, new Rect(0, 0, w, mid1), pal.SkyTop, pal.SkyMid);
        Gradients.FillVertical(canvas, new Rect(0, mid1, w, mid2 - mid1), pal.SkyMid, pal.SkyLow);
        uint horizonWarm = Blend.Lerp(pal.SkyLow, 0xFF6B5638u, 0.55f);
        Gradients.FillVertical(canvas, new Rect(0, mid2, w, horizon - mid2), pal.SkyLow, horizonWarm);

        // Sparse fixed stars drawn before cloud banks so the storm veils them.
        for (int i = 0; i < 38; i++)
        {
            int sx = (int)(Grain.Noise01(i, 11, 0x57A2u) * w * 0.96f);
            int sy = (int)(Grain.Noise01(i, 13, 0x57A2u) * h * 0.34f);
            float n = Grain.Noise01(i, 17, 0x57A2u);
            float twinkle = reduced ? 1f : 0.78f + (0.22f * MathF.Sin((t * 1.3f) + (i * 1.7f)));
            byte alpha = (byte)Math.Clamp((70f + (n * 90f)) * rootLight * Math.Clamp(twinkle, 0f, 1f), 35f, 170f);
            uint color = n > 0.72f ? pal.RainCream : 0xFFB7D6D8u;
            int size = n > 0.86f ? 2 : 1;
            Shapes.FillRect(canvas, new Rect(sx, sy, size, size), Blend.WithAlpha(color, alpha));
        }

        // Low horizon haze band adds depth behind the headland and sea.
        Gradients.FillVertical(
            canvas,
            new Rect(0, Y(h, 0.43f), w, horizon - Y(h, 0.43f)),
            Blend.WithAlpha(horizonWarm, 0),
            Blend.WithAlpha(horizonWarm, (byte)Math.Clamp(78f * rootLight, 45f, 110f)));

        Span<ShapePoint> pts = stackalloc ShapePoint[8];
        Span<ShapePoint> hi = stackalloc ShapePoint[6];
        Span<ShapePoint> shade = stackalloc ShapePoint[4];
        for (int i = 0; i < CloudBanks.Length; i++)
        {
            (float cx, float cy, float cw, float ch) = CloudBanks[i];
            int x0 = X(w, cx);
            int y0 = Y(h, cy);
            int cwid = Math.Max(8, X(w, cw));
            int chgt = Math.Max(6, Y(h, ch));
            pts[0] = new ShapePoint(x0, y0 + (chgt * 0.72f));
            pts[1] = new ShapePoint(x0 + (cwid * 0.08f), y0 + (chgt * 0.42f));
            pts[2] = new ShapePoint(x0 + (cwid * 0.26f), y0 + (chgt * 0.10f));
            pts[3] = new ShapePoint(x0 + (cwid * 0.45f), y0 + (chgt * 0.30f));
            pts[4] = new ShapePoint(x0 + (cwid * 0.64f), y0);
            pts[5] = new ShapePoint(x0 + (cwid * 0.83f), y0 + (chgt * 0.24f));
            pts[6] = new ShapePoint(x0 + cwid, y0 + (chgt * 0.58f));
            pts[7] = new ShapePoint(x0 + (cwid * 0.55f), y0 + (chgt * 0.84f));
            byte baseA = (byte)Math.Clamp(156f * rootLight, 86f, 180f);
            Shapes.FillPolygon(canvas, pts, Blend.WithAlpha(pal.StormCloud, baseA));

            shade[0] = new ShapePoint(x0 + (cwid * 0.10f), y0 + (chgt * 0.66f));
            shade[1] = new ShapePoint(x0 + (cwid * 0.55f), y0 + (chgt * 0.86f));
            shade[2] = new ShapePoint(x0 + (cwid * 0.94f), y0 + (chgt * 0.60f));
            shade[3] = new ShapePoint(x0 + (cwid * 0.52f), y0 + (chgt * 0.98f));
            Shapes.FillPolygon(canvas, shade, Blend.WithAlpha(0xFF02070Eu, (byte)Math.Clamp(95f * rootLight, 50f, 130f)));

            float tone = 0.70f + (0.50f * Grain.Noise01(i, 5, 0xC10Du));
            hi[0] = new ShapePoint(x0 + (cwid * 0.20f), y0 + (chgt * 0.36f));
            hi[1] = new ShapePoint(x0 + (cwid * 0.28f), y0 + (chgt * 0.16f));
            hi[2] = new ShapePoint(x0 + (cwid * 0.44f), y0 + (chgt * 0.32f));
            hi[3] = new ShapePoint(x0 + (cwid * 0.60f), y0 + (chgt * 0.10f));
            hi[4] = new ShapePoint(x0 + (cwid * 0.75f), y0 + (chgt * 0.30f));
            hi[5] = new ShapePoint(x0 + (cwid * 0.45f), y0 + (chgt * 0.44f));
            Shapes.FillPolygon(canvas, hi, Blend.WithAlpha(0xFF2E5A66u, (byte)Math.Clamp(46f * rootLight * tone, 16f, 100f)));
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
        (int lampX, int lampY) = GetLensCenter(w, h);
        float sweepY = sweep * 0.045f * h;
        Span<ShapePoint> beam = stackalloc ShapePoint[4];

        // Outer warm fan reaching across the left storm sky.
        beam[0] = new ShapePoint(lampX - X(w, 0.008f), lampY - Y(h, 0.012f));
        beam[1] = new ShapePoint(X(w, -0.015f), Y(h, 0.075f) + sweepY);
        beam[2] = new ShapePoint(X(w, -0.015f), Y(h, 0.535f) + (sweepY * 0.7f));
        beam[3] = new ShapePoint(lampX - X(w, 0.008f), lampY + Y(h, 0.020f));
        Shapes.FillPolygon(canvas, beam, Blend.Argb((byte)Math.Clamp((26f * rootLight) + 4f, 0f, 70f), 0xF2, 0xA1, 0x2A));

        // Mid fan, brighter and narrower.
        beam[0] = new ShapePoint(lampX - X(w, 0.010f), lampY - Y(h, 0.006f));
        beam[1] = new ShapePoint(X(w, -0.015f), Y(h, 0.165f) + sweepY);
        beam[2] = new ShapePoint(X(w, -0.015f), Y(h, 0.445f) + (sweepY * 0.8f));
        beam[3] = new ShapePoint(lampX - X(w, 0.010f), lampY + Y(h, 0.012f));
        Shapes.FillPolygon(canvas, beam, Blend.Argb((byte)Math.Clamp((34f * rootLight) + 5f, 0f, 80f), 0xE9, 0xA5, 0x40));

        // Hot core streak.
        beam[0] = new ShapePoint(lampX - X(w, 0.012f), lampY - Y(h, 0.003f));
        beam[1] = new ShapePoint(X(w, -0.015f), Y(h, 0.255f) + sweepY);
        beam[2] = new ShapePoint(X(w, -0.015f), Y(h, 0.350f) + (sweepY * 0.8f));
        beam[3] = new ShapePoint(lampX - X(w, 0.012f), lampY + Y(h, 0.006f));
        Shapes.FillPolygon(canvas, beam, Blend.Argb((byte)Math.Clamp((46f * rootLight) + 6f, 0f, 95f), 0xFF, 0xF1, 0xC0));

        if (particles <= 0f)
        {
            return;
        }

        foreach ((float bx, float by, float bl) in BeamSpecks)
        {
            int px = X(w, bx);
            int py = Y(h, by) + (int)(sweepY * 0.5f);
            int len = Math.Max(2, X(w, bl));
            int thick = Math.Max(1, len / 3);
            byte alpha = (byte)(Math.Clamp(0.18f * particles * rootLight, 0f, 0.30f) * 255f);
            uint color = Blend.WithAlpha(pal.LensCore, alpha);
            Shapes.FillRoundedRect(canvas, new Rect(px - (len / 2), py, len, thick), Math.Max(1, thick / 2), color);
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
        Span<ShapePoint> land = stackalloc ShapePoint[Math.Max(HeadlandFarPoints.Length, HeadlandNearPoints.Length)];
        for (int i = 0; i < HeadlandFarPoints.Length; i++)
        {
            land[i] = new ShapePoint(X(w, HeadlandFarPoints[i].X), Y(h, HeadlandFarPoints[i].Y));
        }

        Shapes.FillPolygon(canvas, land, 0xFF0A1D2Bu);
        for (int i = 0; i < HeadlandNearPoints.Length; i++)
        {
            land[i] = new ShapePoint(X(w, HeadlandNearPoints[i].X), Y(h, HeadlandNearPoints[i].Y));
        }

        Shapes.FillPolygon(canvas, land[..HeadlandNearPoints.Length], 0xFF061420u);
        Shapes.StrokePolyline(canvas, land[..HeadlandNearPoints.Length],
            Blend.WithAlpha(0xFF1C4652u, (byte)Math.Clamp(92f * rootLight, 50f, 120f)), Math.Max(1f, w / 700f));

        int lx = X(w, 0.155f);
        int baseY = Y(h, 0.607f);
        int topY = Y(h, 0.431f);
        int baseHalf = Math.Max(3, X(w, 0.024f));
        int topHalf = Math.Max(2, X(w, 0.015f));

        // Lighthouse plinth and tapered stone tower.
        int plinthHalf = baseHalf + Math.Max(2, X(w, 0.008f));
        Shapes.FillRect(canvas, new Rect(lx - plinthHalf, baseY - Math.Max(2, Y(h, 0.008f)), plinthHalf * 2, Math.Max(3, Y(h, 0.016f))), 0xFF08141Fu);

        Span<ShapePoint> tower = stackalloc ShapePoint[4];
        tower[0] = new ShapePoint(lx - baseHalf, baseY);
        tower[1] = new ShapePoint(lx - topHalf, topY);
        tower[2] = new ShapePoint(lx + topHalf, topY);
        tower[3] = new ShapePoint(lx + baseHalf, baseY);
        Shapes.FillPolygon(canvas, tower, Blend.Lerp(pal.QuayHighlight, pal.RainCream, 0.42f));

        // Shaded right face and warm-lit left rim.
        tower[0] = new ShapePoint(lx + (topHalf * 0.10f), topY);
        tower[1] = new ShapePoint(lx + topHalf, topY);
        tower[2] = new ShapePoint(lx + baseHalf, baseY);
        tower[3] = new ShapePoint(lx + (baseHalf * 0.36f), baseY);
        Shapes.FillPolygon(canvas, tower, Blend.WithAlpha(0xFF0A1B28u, 150));

        tower[0] = new ShapePoint(lx - (topHalf * 0.94f), topY);
        tower[1] = new ShapePoint(lx - (topHalf * 0.62f), topY);
        tower[2] = new ShapePoint(lx - (baseHalf * 0.62f), baseY);
        tower[3] = new ShapePoint(lx - (baseHalf * 0.94f), baseY);
        Shapes.FillPolygon(canvas, tower, Blend.WithAlpha(0xFFD9A75Bu, (byte)Math.Clamp(118f * rootLight, 60f, 150f)));

        // One weathered dark tower band near the top.
        float bandTop = 0.22f;
        float bandBot = 0.32f;
        int bandY0 = Y(h, 0.431f + ((0.607f - 0.431f) * bandTop));
        int bandY1 = Y(h, 0.431f + ((0.607f - 0.431f) * bandBot));
        int halfBand0 = (int)(topHalf + ((baseHalf - topHalf) * bandTop));
        int halfBand1 = (int)(topHalf + ((baseHalf - topHalf) * bandBot));
        tower[0] = new ShapePoint(lx - halfBand0, bandY0);
        tower[1] = new ShapePoint(lx + halfBand0, bandY0);
        tower[2] = new ShapePoint(lx + halfBand1, bandY1);
        tower[3] = new ShapePoint(lx - halfBand1, bandY1);
        Shapes.FillPolygon(canvas, tower, Blend.WithAlpha(0xFF263A44u, 190));

        // Narrow tower slit window.
        int slitW = Math.Max(1, X(w, 0.0022f));
        int slitH = Math.Max(2, Y(h, 0.019f));
        Shapes.FillRect(canvas, new Rect(lx - (slitW / 2), Y(h, 0.492f), slitW, slitH), 0xFF071520u);

        // Gallery deck.
        int galleryHalf = Math.Max(topHalf + Math.Max(2, w / 260), X(w, 0.026f));
        int galleryH = Math.Max(2, Y(h, 0.012f));
        Shapes.FillRect(canvas, new Rect(lx - galleryHalf, topY - galleryH, galleryHalf * 2, galleryH), pal.IronHousing);
        Shapes.FillRect(canvas, new Rect(lx - galleryHalf, topY - galleryH, galleryHalf * 2, Math.Max(1, galleryH / 3)),
            Blend.WithAlpha(0xFF4A7A84u, (byte)Math.Clamp(120f * rootLight, 60f, 150f)));

        // Lantern room with glowing amber glass.
        int lanternTop = Y(h, 0.385f);
        int lanternBottom = topY - galleryH;
        int lanternH = Math.Max(3, lanternBottom - lanternTop);
        int lanternHalf = Math.Max(2, X(w, 0.0135f));
        Shapes.FillRect(canvas, new Rect(lx - lanternHalf, lanternTop, lanternHalf * 2, lanternH), pal.IronHousing);
        int frameW = Math.Max(1, X(w, 0.0030f));
        int glassX = lx - lanternHalf + frameW;
        int glassW = Math.Max(1, (lanternHalf * 2) - (frameW * 2));
        int glassY = lanternTop + frameW;
        int glassH = Math.Max(1, lanternH - (frameW * 2));
        Gradients.FillVertical(canvas, new Rect(glassX, glassY, glassW, glassH),
            Blend.Lerp(pal.BrassLight, pal.LensHalo, 0.45f), pal.Brass);
        int barW = Math.Max(1, X(w, 0.0015f));
        Shapes.FillRect(canvas, new Rect(glassX + (glassW / 3) - (barW / 2), glassY, barW, glassH), PaleIronEdge(pal));
        Shapes.FillRect(canvas, new Rect(glassX + ((glassW * 2) / 3) - (barW / 2), glassY, barW, glassH), PaleIronEdge(pal));

        float pulse = lensGlow;
        int coreW = Math.Max(2, (glassW * 46) / 100);
        int coreH = Math.Max(2, (glassH * 58) / 100);
        Shapes.FillRoundedRect(
            canvas,
            new Rect(lx - (coreW / 2), glassY + ((glassH - coreH) / 2), coreW, coreH),
            Math.Max(1, coreW / 2),
            Blend.WithAlpha(pal.LensCore, (byte)Math.Clamp(238f * pulse, 0f, 255f)));

        // Pointed iron roof and finial.
        int roofPad = Math.Max(2, X(w, 0.006f));
        int roofH = Math.Max(3, Y(h, 0.040f));
        Span<ShapePoint> roof = stackalloc ShapePoint[3];
        roof[0] = new ShapePoint(lx - lanternHalf - roofPad, lanternTop);
        roof[1] = new ShapePoint(lx + lanternHalf + roofPad, lanternTop);
        roof[2] = new ShapePoint(lx, lanternTop - roofH);
        Shapes.FillPolygon(canvas, roof, pal.IronHousing);
        Shapes.StrokeLine(canvas, roof[0], roof[2], Blend.WithAlpha(0xFF4A7A84u, (byte)Math.Clamp(105f * rootLight, 55f, 135f)), Math.Max(1f, w / 650f));
        int finialW = Math.Max(1, X(w, 0.0018f));
        Shapes.FillRect(canvas, new Rect(lx - (finialW / 2), lanternTop - roofH - Math.Max(2, Y(h, 0.014f)), finialW, Math.Max(2, Y(h, 0.014f))), pal.IronHousing);

        // Soft warm glow around the lamp, scaled by light layer and pulse.
        (int glowX, int glowY) = GetLensCenter(w, h);
        float glowAmt = rootLight * pulse * (0.65f + (0.35f * light));
        int r1 = Math.Max(5, X(w, 0.150f));
        int r2 = Math.Max(4, X(w, 0.082f));
        int r3 = Math.Max(3, X(w, 0.038f));
        Gradients.FillRadial(canvas, glowX, glowY, r1,
            Blend.Argb((byte)Math.Clamp(24f * glowAmt, 0f, 60f), 0xF2, 0xA1, 0x2A),
            Blend.Argb(0, 0xF2, 0xA1, 0x2A));
        Gradients.FillRadial(canvas, glowX, glowY, r2,
            Blend.Argb((byte)Math.Clamp(44f * glowAmt, 0f, 90f), 0xF2, 0xA1, 0x2A),
            Blend.Argb(0, 0xF2, 0xA1, 0x2A));
        Gradients.FillRadial(canvas, glowX, glowY, r3,
            Blend.Argb((byte)Math.Clamp(76f * glowAmt, 0f, 130f), 0xFF, 0xE2, 0x92),
            Blend.Argb(0, 0xFF, 0xE2, 0x92));
    }

    private static uint PaleIronEdge(DrownedKeeperPalette pal) => Blend.WithAlpha(pal.IronEdge, 220);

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
        int midY = Y(h, 0.735f);
        Gradients.FillVertical(canvas, new Rect(0, seaTop, w, midY - seaTop),
            Blend.Lerp(pal.SeaSurface, pal.SkyLow, 0.28f), pal.SeaSurface);
        Gradients.FillVertical(canvas, new Rect(0, midY, w, h - midY), pal.SeaSurface, pal.SeaDeep);
        Shapes.FillRect(canvas, new Rect(0, seaTop, w, Math.Max(2, h / 150)),
            Blend.WithAlpha(Blend.Lerp(pal.SeaSurface, pal.WaveLine, 0.35f), (byte)Math.Clamp(120f * rootLight, 70f, 160f)));
        Shapes.FillRect(canvas, new Rect(0, seaTop, w, Math.Max(1, h / 420)),
            Blend.WithAlpha(pal.WaveLine, 120));

        float motionPhase = reduced || water <= 0f ? 0f : t * 0.85f * water;
        Span<ShapePoint> wave = stackalloc ShapePoint[27];
        for (int k = 0; k < 4; k++)
        {
            float baseF = 0.676f + (k * 0.044f);
            float ampF = 0.008f + (k * 0.002f);
            for (int i = 0; i < 25; i++)
            {
                float fx = i / 24f;
                float waveF = MathF.Sin((fx * 15f) + (k * 1.6f) + motionPhase);
                float jitter = (Grain.Noise01(i, k, 0x5EA1u) - 0.5f) * 0.004f;
                wave[i] = new ShapePoint(X(w, fx), Y(h, baseF + (waveF * ampF) + jitter));
            }

            wave[25] = new ShapePoint(w, h);
            wave[26] = new ShapePoint(0, h);
            uint body = k switch
            {
                0 => Blend.WithAlpha(Blend.Lerp(pal.SeaSurface, pal.WaveLine, 0.30f), (byte)Math.Clamp(76f * rootWater, 46f, 92f)),
                1 => Blend.WithAlpha(0xFF0B2C3Cu, 105),
                2 => Blend.WithAlpha(0xFF071B28u, 135),
                _ => Blend.WithAlpha(0xFF04111Cu, 165),
            };
            Shapes.FillPolygon(canvas, wave, body);
            uint crest = k switch
            {
                0 => Blend.WithAlpha(pal.WaveLine, (byte)Math.Clamp(104f * rootWater, 62f, 125f)),
                1 => Blend.WithAlpha(0xFF2A6A78u, (byte)Math.Clamp(78f * rootWater, 46f, 95f)),
                2 => Blend.WithAlpha(0xFF174654u, (byte)Math.Clamp(58f * rootWater, 34f, 72f)),
                _ => Blend.WithAlpha(0xFF103844u, (byte)Math.Clamp(44f * rootWater, 26f, 58f)),
            };
            Shapes.StrokePolyline(canvas, wave[..25], crest, Math.Max(1f, w / 560f));

            for (int i = 1; i < 24; i += 4)
            {
                int gx = (int)wave[i].X;
                int gy = (int)wave[i].Y;
                if (stackPx.Contains(gx, gy))
                {
                    continue;
                }

                float n = Grain.Noise01(i, k, 0xA77Eu);
                if (n < 0.52f)
                {
                    continue;
                }

                float shimmer = reduced || water <= 0f ? 1f : 0.72f + (0.28f * MathF.Sin((t * 1.5f) + (n * 42f) + (k * 1.1f)));
                int len = Math.Max(2, X(w, 0.010f + (n * 0.018f)));
                uint glint = n > 0.80f ? pal.RainCream : pal.WaveLine;
                byte alpha = (byte)Math.Clamp((0.10f + (n * 0.14f)) * rootWater * WaterScale(water) * shimmer * 255f, 0f, 100f);
                Shapes.FillRect(canvas, new Rect(gx, gy - Math.Max(1, h / 360), len, Math.Max(1, h / 320)), Blend.WithAlpha(glint, alpha));
            }
        }

        // Bold broken swell highlights, kept away from the stack center.
        foreach ((float sx, float sy, float sw, uint sc) in SwellGlints)
        {
            int gx = X(w, sx);
            int gy = Y(h, sy);
            if (stackPx.Contains(gx, gy))
            {
                continue;
            }

            float shimmer = reduced || water <= 0f ? 0f : MathF.Sin((t * 1.35f) + (sx * 38f)) * 0.04f;
            byte alpha = (byte)(Math.Clamp(0.48f + shimmer, 0.24f, 0.68f) * rootWater * 255f);
            Shapes.FillRect(canvas, new Rect(gx, gy, Math.Max(2, X(w, sw)), Math.Max(1, h / 300)), Blend.WithAlpha(sc, alpha));
        }

        // Warm lighthouse reflection path on the left water, clear of the stack.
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
            int cx = lx + (int)wob;
            uint color = i % 3 == 0 ? pal.BrassLight : i % 3 == 1 ? pal.LensHalo : pal.BeamWarm;
            byte alpha = (byte)Math.Clamp(128f * fade * rootWater * lensGlow, 0f, 190f);
            Shapes.FillRect(canvas, new Rect(cx - (segW / 2), yy, segW, Math.Max(1, h / 280)), Blend.WithAlpha(color, alpha));
        }

        // Sparse cool sea glints across the open water.
        int glintStepX = Math.Max(16, w / 46);
        int glintStepY = Math.Max(7, h / 40);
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

                float shimmer = reduced || water <= 0f ? 1f : 0.72f + (0.28f * MathF.Sin((t * 1.9f) + (n * 45f)));
                uint color = n > 0.965f ? pal.RainCream : n > 0.93f ? pal.RainCyan : pal.WaveLine;
                float alpha = (0.14f + ((n - 0.90f) * 2.2f)) * rootWater * shimmer * WaterScale(water) * Math.Max(0.55f, rootLight);
                int len = Math.Max(2, X(w, 0.006f + (n * 0.020f)));
                Shapes.FillRect(canvas, new Rect(gx, gy, len, Math.Max(1, h / 320)), Blend.WithAlpha(color, (byte)(alpha * 255f)));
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
        Shapes.FillPolygon(canvas, quay, pal.QuayStone);

        // Top deck facet catches cold sky light and gentle warm spill.
        Span<ShapePoint> deck = stackalloc ShapePoint[6];
        deck[0] = new ShapePoint(X(w, 0.440f), Y(h, 0.874f));
        deck[1] = new ShapePoint(X(w, 0.580f), Y(h, 0.828f));
        deck[2] = new ShapePoint(w, Y(h, 0.786f));
        deck[3] = new ShapePoint(w, Y(h, 0.824f));
        deck[4] = new ShapePoint(X(w, 0.580f), Y(h, 0.876f));
        deck[5] = new ShapePoint(X(w, 0.462f), Y(h, 0.904f));
        Shapes.FillPolygon(canvas, deck, Blend.Lerp(pal.QuayStone, pal.QuayHighlight, 0.55f));

        Span<ShapePoint> lip = stackalloc ShapePoint[3];
        lip[0] = new ShapePoint(X(w, 0.440f), Y(h, 0.874f));
        lip[1] = new ShapePoint(X(w, 0.580f), Y(h, 0.828f));
        lip[2] = new ShapePoint(w, Y(h, 0.786f));
        Shapes.StrokePolyline(canvas, lip,
            Blend.WithAlpha(Blend.Lerp(pal.QuayHighlight, pal.RailAmber, 0.34f), (byte)Math.Clamp(150f * rootLight, 90f, 180f)),
            Math.Max(2f, w / 420f));

        // Stone courses and vertical joints.
        float seam = Math.Max(1f, w / 680f);
        for (int k = 0; k < 3; k++)
        {
            int off = (int)(h * (0.055f + (k * 0.060f)));
            Shapes.StrokeLine(canvas,
                new ShapePoint(X(w, 0.470f), QuayTopY(h, 0.470f) + off),
                new ShapePoint(w, QuayTopY(h, 1.0f) + off),
                Blend.WithAlpha(0xFF020A10u, (byte)(200 - (k * 28))),
                seam);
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
                Blend.WithAlpha(0xFF020A10u, 150),
                seam);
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

            float shimmer = reduced || water <= 0f ? 1f : 0.72f + (0.28f * MathF.Sin(wetPhase + (i * 1.3f)));
            int len = Math.Max(2, X(w, 0.010f + (Grain.Noise01(i, 21, 0x5EEDu) * 0.034f)));
            uint color = fx < 0.66f ? pal.RailAmber : n > 0.55f ? pal.BrassLight : pal.RainCyan;
            byte alpha = (byte)Math.Clamp((0.07f + (n * 0.13f)) * rootWater * shimmer * 255f, 0f, 90f);
            Shapes.FillRect(canvas, new Rect(sx, sy, len, Math.Max(1, h / 310)), Blend.WithAlpha(color, alpha));
        }

        // Simple iron quay railing: two rails and five stanchions.
        int postHeight = Math.Max(5, Y(h, 0.098f));
        Span<ShapePoint> rail = stackalloc ShapePoint[11];
        Span<ShapePoint> railHi = stackalloc ShapePoint[11];
        for (int i = 0; i < rail.Length; i++)
        {
            float fx = 0.478f + ((i / (float)(rail.Length - 1)) * 0.518f);
            int ry = QuayTopY(h, fx) - postHeight;
            rail[i] = new ShapePoint(X(w, fx), ry);
            railHi[i] = new ShapePoint(X(w, fx), ry - Math.Max(1, h / 360));
        }

        Shapes.StrokePolyline(canvas, rail, pal.RailIron, Math.Max(3f, w / 300f));
        Shapes.StrokePolyline(canvas, railHi,
            Blend.WithAlpha(pal.RailAmber, (byte)Math.Clamp(110f + (70f * rootLight), 90f, 185f)),
            Math.Max(1f, w / 640f));

        Span<ShapePoint> midRail = stackalloc ShapePoint[11];
        for (int i = 0; i < rail.Length; i++)
        {
            midRail[i] = new ShapePoint(rail[i].X, rail[i].Y + (postHeight * 0.46f));
        }

        Shapes.StrokePolyline(canvas, midRail, Blend.WithAlpha(pal.RailIron, 238), Math.Max(2f, w / 460f));

        int postW = Math.Max(3, X(w, 0.0038f));
        int postHalf = postW / 2;
        int capH = Math.Max(2, Y(h, 0.007f));
        foreach (float fx in RailPostFractions)
        {
            int px = X(w, fx);
            int top = QuayTopY(h, fx) - postHeight;
            int bot = QuayTopY(h, fx) + Y(h, 0.010f);
            Shapes.FillRect(canvas, new Rect(px - postHalf, top, postW, Math.Max(3, bot - top)), pal.RailIron);
            Shapes.FillRect(canvas, new Rect(px - postHalf - Math.Max(1, postW / 4), top - capH, postW + Math.Max(2, postW / 2), capH), pal.RailIron);
            Shapes.FillRect(canvas,
                new Rect(px - postHalf, top, Math.Max(1, w / 760), Math.Max(3, bot - top)),
                Blend.WithAlpha(pal.RailAmber, (byte)Math.Clamp(85f * rootLight, 45f, 110f)));
        }
    }

    private static void DrawMascotLedge(Canvas canvas, DrownedKeeperPalette pal, int w, int h)
    {
        Span<ShapePoint> ledge = stackalloc ShapePoint[MascotLedgePoints.Length];
        for (int i = 0; i < MascotLedgePoints.Length; i++)
        {
            ledge[i] = new ShapePoint(X(w, MascotLedgePoints[i].X), Y(h, MascotLedgePoints[i].Y));
        }

        Shapes.FillPolygon(canvas, ledge, 0xFF050F18u);

        Span<ShapePoint> top = stackalloc ShapePoint[6];
        top[0] = ledge[1];
        top[1] = ledge[2];
        top[2] = ledge[3];
        top[3] = ledge[4];
        top[4] = ledge[5];
        top[5] = new ShapePoint(X(w, 0.790f), Y(h, 0.856f));
        Shapes.FillPolygon(canvas, top, Blend.Lerp(pal.QuayHighlight, pal.QuayStone, 0.35f));

        Shapes.StrokePolyline(canvas, top[..5],
            Blend.WithAlpha(0xFF2E5E68u, 160), Math.Max(1.5f, w / 520f));
        Shapes.StrokePolyline(canvas, top[..3],
            Blend.WithAlpha(pal.RailAmber, 130), Math.Max(1.5f, w / 560f));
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
        Rect logoPx)
    {
        DrawRainPass(canvas, pal, w, h, particles, phase, reducedMotion, stackPx, logoPx, 155, false);
        DrawRainPass(canvas, pal, w, h, particles, phase, reducedMotion, stackPx, logoPx, 32, true);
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
        int count,
        bool front)
    {
        uint seed = front ? 0xF20A7u : 0x2A1Bu;
        float slide = reducedMotion ? 0f : phase * (front ? 0.22f : 0.16f) * h;
        float width = Math.Max(1f, w / (front ? 620f : 900f));
        for (int i = 0; i < count; i++)
        {
            float n1 = Grain.Noise01(i, 1, seed);
            float n2 = Grain.Noise01(i, 2, seed);
            float n3 = Grain.Noise01(i, 3, seed);
            float n4 = Grain.Noise01(i, 4, seed);
            float fx = ((n1 * 1.06f) - 0.03f) * w;
            float fy = ((n2 * h) + slide) % h;
            float len = (front ? 14f + (n3 * 14f) : 7f + (n3 * 12f)) * (h / 412f);
            float ex = fx - (len * 0.35f);
            float ey = fy + len;
            int ix = (int)fx;
            int iy = (int)fy;
            if (stackPx.Contains(ix, iy) || stackPx.Contains((int)ex, (int)ey)
                || logoPx.Contains(ix, iy) || logoPx.Contains((int)ex, (int)ey))
            {
                continue;
            }

            uint color = front
                ? (n4 > 0.55f ? pal.BrassLight : pal.GlassTop)
                : n4 > 0.72f ? pal.RainCyan : n4 > 0.42f ? 0xFFB7D7D6u : n4 > 0.2f ? pal.RainCream : pal.BrassLight;
            float alpha = (front ? 0.08f + (n4 * 0.16f) : 0.07f + (n4 * 0.19f)) * particles;
            Shapes.StrokeLine(canvas, new ShapePoint(fx, fy), new ShapePoint(ex, ey),
                Blend.WithAlpha(color, (byte)(alpha * 255f)), width);
            if (!front && n3 < 0.18f)
            {
                Shapes.FillRect(canvas, new Rect((int)ex, (int)ey + 1, Math.Max(1, (int)(w / 900f)), Math.Max(1, (int)(w / 900f))),
                    Blend.WithAlpha(color, (byte)(alpha * 330f)));
            }
        }
    }

    private static void DrawInputPocket(Canvas canvas, DrownedKeeperPalette pal, int w, int h, Rect stackPx)
    {
        int cx = stackPx.X + (stackPx.Width / 2);
        int cy = stackPx.Y + (stackPx.Height / 2);
        int radius = Math.Max(stackPx.Width * 3 / 4, stackPx.Height * 2);
        Gradients.FillRadial(canvas, cx, cy, radius,
            Blend.WithAlpha(pal.StackCalm, 128), Blend.WithAlpha(pal.StackCalm, 0));
    }

    private void FinishGrade(
        Canvas canvas,
        int w,
        int h,
        float rootLight)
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

        int bloomRadius = Math.Clamp(w / 170, 2, 10);
        Glow.Bloom(canvas, _bloomScratch, bloomRadius, 180, (0.24f * rootLight) + 0.04f, _bloomRows!);

        Grain.Apply(canvas, 0xD40Fu, 0.006f);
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
