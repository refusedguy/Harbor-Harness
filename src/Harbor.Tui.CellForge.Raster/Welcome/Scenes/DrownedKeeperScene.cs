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
    /// <summary>Fresnel lens core pulse and halo.</summary>
    Lens = 0,

    /// <summary>Warm beam sweep across the storm sky and sea.</summary>
    Beam = 1,

    /// <summary>Drifting rain streaks.</summary>
    Rain = 2,

    /// <summary>Slow rotation of the brass gear beside the keeper.</summary>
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
/// Clean hi-bit painterly lighthouse gallery at night: a storm sea and sky on
/// the left, a warm Fresnel lens and brass gear on the right, and the Portopus
/// keeper braced under the lens beside the gear. Focus stays center-right, clear
/// of the centered overlay stack. The root bakes in no text, logo, input, glitch,
/// CRT, tear or heavy grain. Keep-outs use reference terminal cells (150 by 40);
/// the stack zone is columns 54-95, rows 26-34, painted as a calm dark pocket.
/// </summary>
public sealed class DrownedKeeperScene : IWelcomeScene
{
    /// <summary>Reference terminal width the cell keep-outs are authored against.</summary>
    public const int ReferenceCols = 150;

    /// <summary>Reference terminal height the cell keep-outs are authored against.</summary>
    public const int ReferenceRows = 40;

    /// <summary>Catalog palette role for this scene.</summary>
    public const string PaletteRole = "keeper-blue";

    /// <summary>This scene supports the particle layer (rain and lens embers).</summary>
    public const bool SupportsParticles = true;

    /// <summary>This scene supports the water layer (swell lines and wet glints).</summary>
    public const bool SupportsWater = true;

    /// <summary>Centered input stack zone: columns 54-95, rows 26-34.</summary>
    public static readonly Rect StackCellRect = new(54, 26, 42, 9);

    /// <summary>Centered logo zone above the stack.</summary>
    public static readonly Rect LogoCellRect = new(60, 21, 30, 4);

    /// <summary>Model, mode and hints line below the stack.</summary>
    public static readonly Rect HintsCellRect = new(54, 35, 42, 2);

    /// <summary>Mascot placement zone on the right gallery, clear of the stack.</summary>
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

    private static readonly (float Radius, int Width, uint Color, byte Alpha)[] LensRings =
    [
        (1.00f, 5, 0xFF081B25u, 255),
        (0.96f, 2, 0xFFF2A12Au, 190),
        (0.845f, 10, 0xFF123642u, 255),
        (0.805f, 2, 0xFF9AF0ECu, 140),
        (0.68f, 8, 0xFF0B2632u, 255),
        (0.64f, 2, 0xFFF2A12Au, 205),
        (0.515f, 7, 0xFF164955u, 255),
        (0.474f, 2, 0xFFFFE6A8u, 215),
        (0.35f, 7, 0xFF0A202Bu, 255),
    ];

    private static readonly (float X, float Y, uint Color)[] HousingRivets =
    [
        (0.688f, 0.122f, 0xFF8EE8E5u),
        (0.723f, 0.085f, 0xFF8EE8E5u),
        (0.817f, 0.056f, 0xFF8EE8E5u),
        (0.884f, 0.063f, 0xFF8EE8E5u),
        (0.929f, 0.133f, 0xFF8EE8E5u),
        (0.953f, 0.485f, 0xFFF2A12Au),
        (0.937f, 0.583f, 0xFFF2A12Au),
        (0.710f, 0.539f, 0xFFF2A12Au),
    ];

    private static readonly (float X, float Y)[] RailPosts =
    [
        (0.586f, 0.808f),
        (0.733f, 0.784f),
        (0.894f, 0.762f),
        (0.975f, 0.752f),
    ];

    private readonly MascotLayer _mascot = new();
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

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

    /// <summary>Fresnel core pulse multiplier (0.88 to 1.06); steady 1 under reduced motion.</summary>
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

    /// <summary>Brass gear rotation in radians; fixed quarter-step under reduced motion.</summary>
    public float GearAngle(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0.2f;
        }

        float t = frame.TimeMs / 1000f;
        return t * (MathF.PI * 2f / 12f);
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
        int x = X(pixelWidth, 0.675f);
        int y = Y(pixelHeight, 0.470f) + (int)MathF.Round(bobFraction * pixelHeight);
        int width = Math.Max(16, X(pixelWidth, 0.245f));
        int height = Math.Max(16, Y(pixelHeight, 0.320f));
        return new Rect(x, y, width, height);
    }

    /// <summary>Gear center in canvas pixels for the given canvas size.</summary>
    public static (int X, int Y) GetGearCenter(int pixelWidth, int pixelHeight) =>
        (X(pixelWidth, 0.946f), Y(pixelHeight, 0.600f));

    /// <summary>Fresnel lens center in canvas pixels for the given canvas size.</summary>
    public static (int X, int Y) GetLensCenter(int pixelWidth, int pixelHeight) =>
        (X(pixelWidth, 0.816f), Y(pixelHeight, 0.315f));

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

    private static readonly (float X, float Y, float W, float H)[] CloudBands =
    [
        (0.020f, 0.070f, 0.170f, 0.050f),
        (0.190f, 0.110f, 0.160f, 0.045f),
        (0.360f, 0.060f, 0.180f, 0.052f),
        (0.520f, 0.145f, 0.150f, 0.046f),
        (0.080f, 0.190f, 0.200f, 0.050f),
        (0.290f, 0.235f, 0.180f, 0.046f),
        (0.470f, 0.290f, 0.150f, 0.044f),
        (0.630f, 0.230f, 0.130f, 0.040f),
    ];

    private static readonly (float X, float Y, float W, uint Color)[] SwellGlints =
    [
        (0.060f, 0.665f, 0.090f, 0xFF2D7480u),
        (0.180f, 0.700f, 0.110f, 0xFF164754u),
        (0.090f, 0.745f, 0.070f, 0xFF3D8D98u),
        (0.260f, 0.665f, 0.120f, 0xFF1A4D59u),
        (0.340f, 0.720f, 0.080f, 0xFF0B2A36u),
        (0.150f, 0.810f, 0.130f, 0xFF12343Eu),
        (0.470f, 0.685f, 0.080f, 0xFF1B4A55u),
        (0.300f, 0.850f, 0.110f, 0xFF0A222Cu),
    ];

    private static readonly (float X, float Y, float R, float Len)[] BeamSpecks =
    [
        (0.120f, 0.145f, 0.0067f, 0.014f),
        (0.190f, 0.205f, 0.0054f, 0.020f),
        (0.260f, 0.130f, 0.0074f, 0.012f),
        (0.330f, 0.245f, 0.0054f, 0.017f),
        (0.420f, 0.175f, 0.0060f, 0.022f),
        (0.500f, 0.265f, 0.0047f, 0.015f),
        (0.565f, 0.160f, 0.0067f, 0.019f),
        (0.640f, 0.235f, 0.0047f, 0.012f),
        (0.230f, 0.310f, 0.0040f, 0.016f),
        (0.700f, 0.120f, 0.0060f, 0.014f),
    ];

    /// <inheritdoc />
    public void Draw(Canvas canvas, WelcomeSceneFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        DrownedKeeperPalette pal = DrownedKeeperPalette.Default;
        int w = canvas.Width;
        int h = canvas.Height;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float light = Clamp01(frame.Layers.Light);
        float water = Clamp01(frame.Layers.Water);
        float particles = Clamp01(frame.Layers.Particles);
        float mascotI = Clamp01(frame.Layers.Mascot);
        float lensGlow = LensGlow(frame);
        float bob = PortopusBob(frame) * mascotI;
        int bobPx = (int)MathF.Round(bob * h);
        int swayPx = (int)MathF.Round(TentacleSwayPixels(frame, w) * mascotI);
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);

        DrawSky(canvas, pal, w, h, light);
        DrawSea(canvas, pal, w, h, water, light, t, frame.ReducedMotion, stackPx);

        if (light > 0f)
        {
            DrawBeam(canvas, pal, w, h, light, BeamSweep(frame), particles);
        }

        DrawLensHousing(canvas, pal, w, h);
        if (light > 0f)
        {
            DrawLens(canvas, pal, w, h, light, lensGlow, frame.ReducedMotion, t);
        }

        DrawQuayAndRail(canvas, pal, w, h, water);
        DrawGear(canvas, pal, w, h, light, GearAngle(frame));

        if (mascotI > 0f)
        {
            DrawKeeperAccents(canvas, pal, w, h, swayPx, bobPx);
            DrawMascot(canvas, frame, w, h, bob, stackPx);
        }

        if (particles > 0f)
        {
            DrawRain(canvas, pal, w, h, particles, RainPhase(frame), frame.ReducedMotion, stackPx, logoPx);
        }

        DrawInputPocket(canvas, pal, w, h, stackPx, logoPx);
        FinishGrade(canvas, w, h, light, stackPx);
    }

    private static void DrawSky(Canvas canvas, DrownedKeeperPalette pal, int w, int h, float light)
    {
        int split1 = Y(h, 0.33f);
        int split2 = Y(h, 0.58f);
        Gradients.FillVertical(canvas, new Rect(0, 0, w, split1), pal.SkyTop, pal.SkyMid);
        Gradients.FillVertical(canvas, new Rect(0, split1, w, split2 - split1), pal.SkyMid, pal.SkyLow);
        Shapes.FillRect(canvas, new Rect(0, split2, w, h - split2), Blend.Lerp(pal.SkyLow, pal.SeaDeep, 0.35f));

        byte bandAlpha = (byte)Math.Clamp((int)(128f * Math.Max(0.45f, light)), 40, 150);
        uint cloud = Blend.WithAlpha(pal.StormCloud, bandAlpha);
        Span<ShapePoint> pts = stackalloc ShapePoint[8];
        foreach ((float cx, float cy, float cw, float ch) in CloudBands)
        {
            int x0 = X(w, cx);
            int y0 = Y(h, cy);
            int cwid = Math.Max(4, X(w, cw));
            int chgt = Math.Max(3, Y(h, ch));
            pts[0] = new ShapePoint(x0, y0 + chgt);
            pts[1] = new ShapePoint(x0 + (cwid * 0.12f), y0 + (chgt * 0.35f));
            pts[2] = new ShapePoint(x0 + (cwid * 0.30f), y0 + (chgt * 0.10f));
            pts[3] = new ShapePoint(x0 + (cwid * 0.48f), y0 + (chgt * 0.45f));
            pts[4] = new ShapePoint(x0 + (cwid * 0.68f), y0);
            pts[5] = new ShapePoint(x0 + (cwid * 0.86f), y0 + (chgt * 0.30f));
            pts[6] = new ShapePoint(x0 + cwid, y0 + (chgt * 0.70f));
            pts[7] = new ShapePoint(x0 + (cwid * 0.45f), y0 + chgt);
            Shapes.FillPolygon(canvas, pts, cloud);
            int shade = Math.Max(1, chgt / 4);
            Shapes.FillRect(canvas, new Rect(x0 + (cwid / 10), y0 + chgt - shade, (cwid * 8) / 10, shade),
                Blend.WithAlpha(pal.StormCloud, (byte)Math.Clamp(bandAlpha + 40, 0, 190)));
        }

        // Faint storm sheen on the upper sky, kept broad and smooth.
        int sheenStep = Math.Max(3, h / 140);
        for (int gy = Y(h, 0.10f); gy < Y(h, 0.55f); gy += sheenStep)
        {
            for (int gx = (sheenStep * 2); gx < X(w, 0.78f); gx += (sheenStep * 9))
            {
                float n = Grain.Noise01(gx, gy, 0x71D0u);
                if (n < 0.86f)
                {
                    continue;
                }

                int len = Math.Max(2, X(w, 0.010f + (n * 0.024f)));
                uint color = Blend.WithAlpha(0xFF4D8D96u, (byte)((0.10f + ((n - 0.86f) * 0.5f)) * 255f * light));
                Shapes.FillRect(canvas, new Rect(gx, gy, len, Math.Max(1, h / 300)), color);
            }
        }
    }

    private static void DrawSea(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float water,
        float light,
        float t,
        bool reducedMotion,
        Rect stackPx)
    {
        int seaTop = Y(h, 0.585f);
        Gradients.FillVertical(canvas, new Rect(0, seaTop, w, Y(h, 0.725f) - seaTop),
            Blend.Lerp(pal.SeaSurface, pal.SkyLow, 0.35f), pal.SeaSurface);
        Gradients.FillVertical(canvas, new Rect(0, Y(h, 0.725f), w, h - Y(h, 0.725f)),
            pal.SeaSurface, pal.SeaDeep);
        Shapes.FillRect(canvas, new Rect(0, seaTop, w, Math.Max(1, h / 220)), Blend.WithAlpha(0xFF2D7480u, 150));

        // Rolling storm swell across the left sea, sampled as smooth polylines.
        Span<ShapePoint> swell = stackalloc ShapePoint[36];
        for (int k = 0; k < 5; k++)
        {
            float baseY = 0.635f + (k * 0.042f);
            int amplitude = Math.Max(1, (int)(0.008f * h));
            for (int i = 0; i < swell.Length; i++)
            {
                float fx = (i / (float)(swell.Length - 1)) * 0.70f;
                float wave = MathF.Sin((fx * 22f) + (k * 1.7f));
                float jitter = (Grain.Noise01(i, k, 0x5EA1u) - 0.5f) * 0.004f;
                float drift = reducedMotion || water <= 0f ? 0f : MathF.Sin((t * 0.9f) + (k * 1.3f)) * 0.002f;
                float y = baseY + (wave * amplitude / h) + jitter + drift;
                swell[i] = new ShapePoint(X(w, fx), Y(h, y));
            }

            uint color = k % 2 == 0
                ? Blend.WithAlpha(0xFF1A4D59u, (byte)(160f * water))
                : Blend.WithAlpha(0xFF0A222Cu, (byte)(190f * water));
            Shapes.StrokePolyline(canvas, swell, color, Math.Max(1f, w / 520f));

            if (water > 0f)
            {
                for (int i = 2; i < swell.Length - 1; i += 5)
                {
                    float n = Grain.Noise01(i, k, 0xA77Eu);
                    if (n < 0.45f)
                    {
                        continue;
                    }

                    int seg = Math.Max(2, X(w, 0.010f + (n * 0.014f)));
                    uint glint = n > 0.78f ? pal.RainCream : pal.RainCyan;
                    Shapes.FillRect(canvas, new Rect((int)swell[i].X, (int)swell[i].Y - 1, seg, Math.Max(1, h / 340)),
                        Blend.WithAlpha(glint, (byte)(((0.12f + (n * 0.16f)) * water * 255f))));
                }
            }
        }

        foreach ((float sx, float sy, float sw, uint sc) in SwellGlints)
        {
            int gx = X(w, sx);
            int gy = Y(h, sy);
            if (stackPx.Contains(gx, gy))
            {
                continue;
            }

            float shimmer = reducedMotion || water <= 0f ? 0f : MathF.Sin((t * 1.4f) + (sx * 40f)) * 0.03f;
            byte alpha = (byte)(Math.Clamp(0.42f + shimmer, 0.2f, 0.6f) * 255f * water);
            Shapes.FillRect(canvas, new Rect(gx, gy, Math.Max(2, X(w, sw)), Math.Max(1, h / 320)), Blend.WithAlpha(sc, alpha));
        }

        // Warm glints from the lens scattered on the open water.
        int glintStepX = Math.Max(14, w / 60);
        int glintStepY = Math.Max(6, h / 70);
        for (int gy = Y(h, 0.61f); gy < h; gy += glintStepY)
        {
            for (int gx = glintStepX / 2; gx < X(w, 0.72f); gx += glintStepX)
            {
                if (stackPx.Contains(gx, gy))
                {
                    continue;
                }

                float n = Grain.Noise01(gx, gy, 0xC0DEu);
                if (n < 0.89f)
                {
                    continue;
                }

                float flick = reducedMotion ? 1f : 0.7f + (0.3f * MathF.Sin((t * 1.8f) + (n * 50f)));
                uint color = n > 0.965f ? pal.BrassLight : n > 0.93f ? pal.LensHalo : pal.RainCyan;
                float alpha = (0.16f + ((n - 0.89f) * 2.4f)) * water * light * Math.Clamp(flick, 0f, 1f);
                int len = Math.Max(2, X(w, 0.008f + (n * 0.020f)));
                Shapes.FillRect(canvas, new Rect(gx, gy, len, Math.Max(1, h / 340)), Blend.WithAlpha(color, (byte)(alpha * 255f)));
            }
        }
    }

    private static void DrawBeam(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float light,
        float sweep,
        float particles)
    {
        (int lensX, int lensY) = GetLensCenter(w, h);
        float sweepY = sweep * 0.035f * h;
        Span<ShapePoint> beam = stackalloc ShapePoint[4];

        // Outer warm fan.
        beam[0] = new ShapePoint(lensX - (0.012f * w), lensY - (0.040f * h) + sweepY);
        beam[1] = new ShapePoint(-0.010f * w, -0.050f * h + (sweepY * 1.6f));
        beam[2] = new ShapePoint(-0.010f * w, 0.455f * h + (sweepY * 1.4f));
        beam[3] = new ShapePoint(lensX - (0.004f * w), lensY + (0.060f * h) + sweepY);
        Shapes.FillPolygon(canvas, beam, Blend.Argb((byte)((26f * light) + 4f), 0xF2, 0xA1, 0x2A));

        // Mid fan, slightly brighter and narrower.
        beam[0] = new ShapePoint(lensX - (0.012f * w), lensY - (0.024f * h) + sweepY);
        beam[1] = new ShapePoint(-0.010f * w, 0.055f * h + (sweepY * 1.5f));
        beam[2] = new ShapePoint(-0.010f * w, 0.345f * h + (sweepY * 1.3f));
        beam[3] = new ShapePoint(lensX - (0.006f * w), lensY + (0.044f * h) + sweepY);
        Shapes.FillPolygon(canvas, beam, Blend.Argb((byte)((34f * light) + 5f), 0xE9, 0xA5, 0x40));

        // Hot core streak.
        beam[0] = new ShapePoint(lensX - (0.014f * w), lensY - (0.012f * h) + sweepY);
        beam[1] = new ShapePoint(-0.010f * w, 0.120f * h + (sweepY * 1.4f));
        beam[2] = new ShapePoint(-0.010f * w, 0.205f * h + (sweepY * 1.3f));
        beam[3] = new ShapePoint(lensX - (0.008f * w), lensY + (0.018f * h) + sweepY);
        Shapes.FillPolygon(canvas, beam, Blend.Argb((byte)((50f * light) + 6f), 0xFF, 0xF1, 0xC0));

        if (particles <= 0f)
        {
            return;
        }

        foreach ((float bx, float by, float br, float bl) in BeamSpecks)
        {
            int px = X(w, bx);
            int py = Y(h, by) + (int)(sweepY * 0.8f);
            int len = Math.Max(2, X(w, bl));
            int radius = Math.Max(1, (int)(br * w));
            byte alpha = (byte)(Math.Clamp(0.16f * particles * light * 255f, 0f, 90f));
            uint color = Blend.WithAlpha(pal.LensCore, alpha);
            Shapes.FillCircle(canvas, px, py, radius, color);
            Shapes.FillRect(canvas, new Rect(px - len, py, len, Math.Max(1, h / 360)), color);
        }
    }

    private static void DrawLensHousing(Canvas canvas, DrownedKeeperPalette pal, int w, int h)
    {
        Span<ShapePoint> housing = stackalloc ShapePoint[6];
        housing[0] = new ShapePoint(X(w, 0.937f), 0);
        housing[1] = new ShapePoint(w, 0);
        housing[2] = new ShapePoint(w, h);
        housing[3] = new ShapePoint(X(w, 0.924f), h);
        housing[4] = new ShapePoint(X(w, 0.905f), Y(h, 0.607f));
        housing[5] = new ShapePoint(X(w, 0.916f), Y(h, 0.194f));
        Shapes.FillPolygon(canvas, housing, pal.IronHousing);

        Span<ShapePoint> soffit = stackalloc ShapePoint[4];
        soffit[0] = new ShapePoint(X(w, 0.653f), 0);
        soffit[1] = new ShapePoint(w, 0);
        soffit[2] = new ShapePoint(w, Y(h, 0.068f));
        soffit[3] = new ShapePoint(X(w, 0.676f), Y(h, 0.109f));
        Shapes.FillPolygon(canvas, soffit, 0xFF03090Fu);

        float edge = Math.Max(1f, w / 480f);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.676f), Y(h, 0.107f)),
            new ShapePoint(w, Y(h, 0.053f)), Blend.WithAlpha(0xFF35B8C8u, 90), edge);

        // Structural rib behind the glass.
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.694f), 0),
            new ShapePoint(X(w, 0.712f), Y(h, 0.510f)), pal.IronEdge, Math.Max(2f, w / 130f));
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.698f), 0),
            new ShapePoint(X(w, 0.716f), Y(h, 0.498f)), Blend.WithAlpha(pal.RainCyan, 90), Math.Max(1f, w / 520f));

        // Glass frame arcs with brass and cyan edge light.
        Shapes.StrokeCubicBezier(canvas,
            new ShapePoint(X(w, 0.892f), Y(h, 0.080f)),
            new ShapePoint(X(w, 0.950f), Y(h, 0.097f)),
            new ShapePoint(X(w, 0.977f), Y(h, 0.267f)),
            new ShapePoint(X(w, 0.966f), Y(h, 0.498f)),
            0xFF06141Du, Math.Max(3f, w / 90f));
        Shapes.StrokeCubicBezier(canvas,
            new ShapePoint(X(w, 0.892f), Y(h, 0.080f)),
            new ShapePoint(X(w, 0.950f), Y(h, 0.097f)),
            new ShapePoint(X(w, 0.977f), Y(h, 0.267f)),
            new ShapePoint(X(w, 0.966f), Y(h, 0.498f)),
            Blend.WithAlpha(pal.Brass, 150), Math.Max(1f, w / 500f));
        Shapes.StrokeCubicBezier(canvas,
            new ShapePoint(X(w, 0.667f), Y(h, 0.146f)),
            new ShapePoint(X(w, 0.742f), Y(h, 0.068f)),
            new ShapePoint(X(w, 0.867f), Y(h, 0.058f)),
            new ShapePoint(X(w, 0.926f), Y(h, 0.117f)),
            0xFF06141Du, Math.Max(3f, w / 100f));
        Shapes.StrokeCubicBezier(canvas,
            new ShapePoint(X(w, 0.667f), Y(h, 0.146f)),
            new ShapePoint(X(w, 0.742f), Y(h, 0.068f)),
            new ShapePoint(X(w, 0.867f), Y(h, 0.058f)),
            new ShapePoint(X(w, 0.926f), Y(h, 0.117f)),
            Blend.WithAlpha(pal.RainCyan, 100), Math.Max(1f, w / 560f));

        int rivetR = Math.Max(1, X(w, 0.0032f));
        foreach ((float rx, float ry, uint rc) in HousingRivets)
        {
            Shapes.FillCircle(canvas, X(w, rx), Y(h, ry), rivetR, Blend.WithAlpha(rc, 150));
        }
    }

    private static void DrawLens(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        float light,
        float lensGlow,
        bool reducedMotion,
        float t)
    {
        (int cx, int cy) = GetLensCenter(w, h);
        int r = Math.Max(10, X(w, 0.130f));

        // Layered amber halo behind the glass.
        int haloR = Math.Max(2, (int)(r * 2.05f));
        Gradients.FillRadial(canvas, cx, cy, haloR,
            Blend.Argb((byte)Math.Clamp(42f * light * lensGlow, 0f, 110f), 0xF2, 0xA1, 0x2A), Blend.Argb(0, 0xF2, 0xA1, 0x2A));
        Gradients.FillRadial(canvas, cx, cy, Math.Max(2, (int)(r * 1.28f)),
            Blend.Argb((byte)Math.Clamp(52f * light * lensGlow, 0f, 130f), 0xFF, 0xD2, 0x7A), Blend.Argb(0, 0xFF, 0xD2, 0x7A));

        Shapes.FillCircle(canvas, cx, cy, (int)(r * 1.09f), 0xFF081B25u);

        float ringScale = r / 97f;
        foreach ((float radiusScale, int width, uint color, byte alpha) in LensRings)
        {
            int rr = Math.Max(2, (int)MathF.Round(radiusScale * r));
            int rw = Math.Max(1, (int)MathF.Round(width * ringScale * Math.Max(0.55f, r / 140f)));
            Shapes.StrokeCircle(canvas, cx, cy, rr, Blend.WithAlpha(color, alpha), rw);
        }

        // Brass structural spokes.
        int spokeW = Math.Max(2, (int)(r * 0.055f));
        float spokeSpin = reducedMotion ? 0f : (t * 0.04f);
        for (int k = 0; k < 12; k++)
        {
            float a = (k * MathF.PI / 6f) + 0.13f + spokeSpin;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            ShapePoint inner = new(cx + (cos * r * 0.37f), cy + (sin * r * 0.37f));
            ShapePoint outer = new(cx + (cos * r * 0.99f), cy + (sin * r * 0.99f));
            Shapes.StrokeLine(canvas, inner, outer, 0xFF06141Du, spokeW);
            Shapes.StrokeLine(canvas,
                new ShapePoint(inner.X + 1f, inner.Y - 1f),
                new ShapePoint(outer.X + 1f, outer.Y - 1f),
                Blend.WithAlpha(pal.BrassLight, 128), Math.Max(1f, r / 90f));
        }

        // Fresnel tick rings.
        int tickW = Math.Max(1, (int)(r * 0.02f));
        for (int ring = 0; ring < 2; ring++)
        {
            float rr = (ring == 0 ? 0.72f : 0.58f) * r;
            int ticks = ring == 0 ? 18 : 14;
            for (int k = 0; k < ticks; k++)
            {
                float a = k * MathF.PI / (ticks / 2f);
                float cos = MathF.Cos(a);
                float sin = MathF.Sin(a);
                Shapes.StrokeLine(canvas,
                    new ShapePoint(cx + (cos * (rr - (r * 0.05f))), cy + (sin * (rr - (r * 0.05f)))),
                    new ShapePoint(cx + (cos * (rr + (r * 0.05f))), cy + (sin * (rr + (r * 0.05f)))),
                    Blend.WithAlpha(0xFF1A4C58u, 150), tickW);
            }
        }

        // Glowing Fresnel core with hot center and reflected streak.
        int coreR = Math.Max(2, (int)MathF.Round(r * 0.29f * Math.Clamp(lensGlow, 0.94f, 1.06f)));
        Shapes.FillCircle(canvas, cx, cy, coreR, Blend.WithAlpha(pal.LensCore, (byte)Math.Clamp(238f * Math.Max(0.85f, lensGlow), 0f, 255f)));
        Shapes.FillCircle(canvas, cx - (int)(r * 0.04f), cy - (int)(r * 0.03f), Math.Max(1, (int)(r * 0.165f)), 0xFFFFFFFFu);
        Gradients.FillRadial(canvas, cx, cy, Math.Max(2, (int)(r * 0.56f)),
            Blend.Argb((byte)Math.Clamp(36f * light, 0f, 80f), 0xFF, 0xF1, 0xBD), Blend.Argb(0, 0xFF, 0xF1, 0xBD));
        Shapes.StrokeLine(canvas,
            new ShapePoint(cx - (r * 0.58f), cy - (r * 0.26f)),
            new ShapePoint(cx - (r * 0.78f), cy - (r * 0.42f)),
            Blend.WithAlpha(pal.LensCore, 180), Math.Max(1f, r / 60f));
    }

    private static void DrawQuayAndRail(Canvas canvas, DrownedKeeperPalette pal, int w, int h, float water)
    {
        Span<ShapePoint> quay = stackalloc ShapePoint[4];
        quay[0] = new ShapePoint(X(w, 0.576f), Y(h, 0.782f));
        quay[1] = new ShapePoint(w, Y(h, 0.738f));
        quay[2] = new ShapePoint(w, h);
        quay[3] = new ShapePoint(X(w, 0.538f), h);
        Shapes.FillPolygon(canvas, quay, pal.QuayStone);

        Span<ShapePoint> quayLip = stackalloc ShapePoint[4];
        quayLip[0] = new ShapePoint(X(w, 0.576f), Y(h, 0.782f));
        quayLip[1] = new ShapePoint(w, Y(h, 0.738f));
        quayLip[2] = new ShapePoint(w, Y(h, 0.772f));
        quayLip[3] = new ShapePoint(X(w, 0.586f), Y(h, 0.823f));
        Shapes.FillPolygon(canvas, quayLip, pal.QuayHighlight);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.576f), Y(h, 0.782f)),
            new ShapePoint(w, Y(h, 0.738f)), Blend.WithAlpha(pal.GlassTop, 140), Math.Max(1f, w / 520f));
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.582f), Y(h, 0.818f)),
            new ShapePoint(w, Y(h, 0.774f)), 0xFF020A0Fu, Math.Max(2f, w / 190f));

        // Stone courses and joints.
        float seam = Math.Max(1f, w / 560f);
        for (int k = 0; k < 3; k++)
        {
            float fy = 0.855f + (k * 0.043f);
            Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.562f + (k * 0.008f)), Y(h, fy)),
                new ShapePoint(w, Y(h, fy - 0.017f)), Blend.WithAlpha(0xFF0B2731u, 225), seam);
        }

        for (int i = 0; i < 8; i++)
        {
            float fx = 0.609f + (i * 0.0455f);
            int jx = X(w, fx);
            int jy = Y(h, 0.825f - ((fx - 0.609f) * 0.096f));
            Shapes.StrokeLine(canvas, new ShapePoint(jx, jy),
                new ShapePoint(jx - (0.008f * w), jy + (0.078f * h)), Blend.WithAlpha(0xFF020B10u, 180), Math.Max(1f, w / 420f));
        }

        // Wet reflection streaks from the lens across the quay.
        if (water > 0f)
        {
            for (int i = 0; i < 26; i++)
            {
                float n = Grain.Noise01(i, 3, 0x5EEDu);
                int sx = X(w, 0.616f + (n * 0.360f));
                int sy = Y(h, 0.788f + (Grain.Noise01(i, 9, 0x5EEDu) * 0.190f));
                int len = Math.Max(2, X(w, 0.006f + (n * 0.036f)));
                uint color = n > 0.66f ? pal.Brass : n > 0.36f ? pal.BrassLight : pal.RainCyan;
                byte alpha = (byte)((0.08f + (n * 0.22f)) * water * 255f);
                Shapes.FillRect(canvas, new Rect(sx, sy, len, Math.Max(1, h / 300)), Blend.WithAlpha(color, alpha));
            }
        }

        // Iron rail catches the amber lens light along its top edge.
        Span<ShapePoint> rail = stackalloc ShapePoint[13];
        for (int i = 0; i < rail.Length; i++)
        {
            float u = i / (float)(rail.Length - 1);
            float fx = 0.560f + (u * 0.440f);
            float fy = 0.820f - (0.061f * u) - (0.012f * MathF.Sin(u * MathF.PI));
            rail[i] = new ShapePoint(X(w, fx), Y(h, fy));
        }

        Shapes.StrokePolyline(canvas, rail, pal.RailIron, Math.Max(3f, w / 190f));
        Span<ShapePoint> railHi = stackalloc ShapePoint[13];
        for (int i = 0; i < rail.Length; i++)
        {
            railHi[i] = new ShapePoint(rail[i].X, rail[i].Y - Math.Max(1f, h / 240f));
        }

        Shapes.StrokePolyline(canvas, railHi, Blend.WithAlpha(pal.RailAmber, 205), Math.Max(1f, w / 460f));

        foreach ((float px, float py) in RailPosts)
        {
            int x = X(w, px);
            int y = Y(h, py);
            Shapes.StrokeLine(canvas, new ShapePoint(x, y), new ShapePoint(x - (0.005f * w), y + (0.136f * h)),
                0xFF031018u, Math.Max(2f, w / 190f));
            Shapes.StrokeLine(canvas, new ShapePoint(x + 1f, y + 2f), new ShapePoint(x - (0.004f * w), y + (0.130f * h)),
                Blend.WithAlpha(0xFF35B8C8u, 90), Math.Max(1f, w / 520f));
        }
    }

    private static void DrawGear(Canvas canvas, DrownedKeeperPalette pal, int w, int h, float light, float angle)
    {
        (int gx, int gy) = GetGearCenter(w, h);
        int gr = Math.Max(6, X(w, 0.032f));
        int toothOut = Math.Max(2, (int)(gr * 0.38f));
        int toothHalf = Math.Max(1, (int)(gr * 0.15f));
        Span<ShapePoint> tooth = stackalloc ShapePoint[4];
        for (int k = 0; k < 12; k++)
        {
            float a = (k * MathF.PI / 6f) + angle;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            float px = -sin;
            float py = cos;
            float inner = gr - 1f;
            float outer = gr + toothOut;
            tooth[0] = new ShapePoint(gx + (cos * inner) + (px * toothHalf), gy + (sin * inner) + (py * toothHalf));
            tooth[1] = new ShapePoint(gx + (cos * outer) + (px * (toothHalf * 0.72f)), gy + (sin * outer) + (py * (toothHalf * 0.72f)));
            tooth[2] = new ShapePoint(gx + (cos * outer) - (px * (toothHalf * 0.72f)), gy + (sin * outer) - (py * (toothHalf * 0.72f)));
            tooth[3] = new ShapePoint(gx + (cos * inner) - (px * toothHalf), gy + (sin * inner) - (py * toothHalf));
            Shapes.FillPolygon(canvas, tooth, Blend.Lerp(pal.Brass, pal.BrassLight, 0.25f + (0.25f * light)));
        }

        Shapes.FillCircle(canvas, gx, gy, gr, 0xFF08161Du);
        Shapes.FillCircle(canvas, gx, gy, Math.Max(3, gr - 3), pal.Brass);
        Shapes.FillCircle(canvas, gx, gy, Math.Max(2, gr - 7), 0xFF07151Du);

        for (int k = 0; k < 4; k++)
        {
            float a = (k * MathF.PI / 4f) + 0.2f + angle;
            float cos = MathF.Cos(a);
            float sin = MathF.Sin(a);
            Shapes.StrokeLine(canvas,
                new ShapePoint(gx + (cos * gr * 0.42f), gy + (sin * gr * 0.42f)),
                new ShapePoint(gx + (cos * (gr - 6f)), gy + (sin * (gr - 6f))),
                Blend.WithAlpha(pal.BrassLight, 235), Math.Max(1f, w / 330f));
        }

        Shapes.FillCircle(canvas, gx, gy, Math.Max(2, gr / 3), Blend.WithAlpha(pal.BrassLight, 230));
        Shapes.FillCircle(canvas, gx, gy, Math.Max(1, gr / 7), 0xFF2A1A0Du);
    }

    private static void DrawKeeperAccents(
        Canvas canvas,
        DrownedKeeperPalette pal,
        int w,
        int h,
        int swayPx,
        int bobPx)
    {
        float unit = Math.Max(1f, w / 747f);
        (int gearX, int gearY) = GetGearCenter(w, h);

        // Teal tentacle curling up to grip the brass gear hub.
        ShapePoint t0 = new(X(w, 0.886f), Y(h, 0.700f) + bobPx);
        ShapePoint t1 = new(X(w, 0.916f), Y(h, 0.730f) + bobPx);
        ShapePoint t2 = new(X(w, 0.958f), Y(h, 0.672f) + bobPx);
        ShapePoint t3 = new(gearX - 2f, gearY + (0.040f * h));
        Shapes.StrokeCubicBezier(canvas, t0, t1, t2, t3, 0xFF031018u, 22f * unit, 18);
        Shapes.StrokeCubicBezier(canvas, t0, t1, t2, t3, pal.KeeperTeal, 16f * unit, 18);
        Shapes.StrokeCubicBezier(canvas, t0, t1, t2, t3, Blend.WithAlpha(pal.GlassTop, 185), 4f * unit, 18);

        // Coral tentacle braced on the rail below the keeper.
        ShapePoint c0 = new(X(w, 0.708f), Y(h, 0.755f) + bobPx);
        ShapePoint c1 = new(X(w, 0.674f), Y(h, 0.806f) + bobPx + swayPx);
        ShapePoint c2 = new(X(w, 0.660f), Y(h, 0.842f) + bobPx + swayPx);
        ShapePoint c3 = new(X(w, 0.672f), Y(h, 0.878f) + bobPx + (swayPx / 2));
        Shapes.StrokeCubicBezier(canvas, c0, c1, c2, c3, 0xFF031018u, 22f * unit, 18);
        Shapes.StrokeCubicBezier(canvas, c0, c1, c2, c3, pal.KeeperCoral, 16f * unit, 18);
        Shapes.StrokeCubicBezier(canvas, c0, c1, c2, c3, Blend.WithAlpha(pal.BrassLight, 130), 4f * unit, 18);

        int suckerR = Math.Max(1, (int)(2.2f * unit));
        for (int i = 1; i <= 4; i++)
        {
            float u = i / 5f;
            float sx = Lerp(c0.X, c3.X, u) + (6f * unit);
            float sy = Lerp(c0.Y, c3.Y, u) + (5f * unit);
            Shapes.FillCircle(canvas, (int)sx, (int)sy, suckerR, Blend.WithAlpha(pal.RainCream, 160));
        }

        Shapes.FillCircle(canvas, gearX - 2, gearY + (int)(0.040f * h), Math.Max(3, (int)(9f * unit)), 0xFF031018u);
        Shapes.FillCircle(canvas, gearX - 2, gearY + (int)(0.040f * h), Math.Max(2, (int)(6f * unit)), pal.KeeperTeal);
        Shapes.FillCircle(canvas, gearX - 2, gearY + (int)(0.040f * h), Math.Max(1, (int)(2.5f * unit)), Blend.WithAlpha(pal.RainCream, 200));
    }

    private void DrawMascot(Canvas canvas, WelcomeSceneFrame frame, int w, int h, float bob, Rect stackPx)
    {
        Rect dest = GetMascotPixelRect(w, h, bob);
        float timeSec = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        MascotHiResScene mascotScene = new(
            frame.MascotCandidate,
            frame.MascotState,
            timeSec,
            LookX: 0.18f,
            LookY: -0.26f,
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
        DrawRainPass(canvas, pal, w, h, particles, phase, reducedMotion, stackPx, logoPx, 170, false);
        DrawRainPass(canvas, pal, w, h, particles, phase, reducedMotion, stackPx, logoPx, 35, true);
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
                Shapes.FillCircle(canvas, (int)ex, (int)ey + 1, Math.Max(1, (int)(w / 900f)),
                    Blend.WithAlpha(color, (byte)(alpha * 330f)));
            }
        }
    }

    private static void DrawInputPocket(Canvas canvas, DrownedKeeperPalette pal, int w, int h, Rect stackPx, Rect logoPx)
    {
        int top = Y(h, 0.555f);
        if (top < h)
        {
            Gradients.FillVertical(canvas, new Rect(0, top, X(w, 0.70f), h - top),
                Blend.WithAlpha(pal.StackCalm, 0), Blend.WithAlpha(pal.StackCalm, 236));
            Gradients.FillHorizontal(canvas, new Rect(X(w, 0.62f), top, X(w, 0.14f), h - top),
                Blend.WithAlpha(pal.StackCalm, 190), Blend.WithAlpha(pal.StackCalm, 0));
        }

        Shapes.FillRect(canvas, stackPx, Blend.WithAlpha(pal.StackCalm, 224));
        Shapes.FillRect(canvas, logoPx, Blend.WithAlpha(pal.StackCalm, 70));
    }

    private void FinishGrade(
        Canvas canvas,
        int w,
        int h,
        float light,
        Rect stackPx)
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
        Glow.Bloom(canvas, _bloomScratch, bloomRadius, 180, (0.28f * light) + 0.04f, _bloomRows!);

        int stackTop = stackPx.Y;
        int stackBottom = stackPx.Bottom;
        int stackLeft = stackPx.X;
        int stackRight = stackPx.Right;
        if (stackTop > 0)
        {
            Dither.OrderedArea(canvas, new Rect(0, 0, w, stackTop), 48);
        }

        if (stackBottom < h)
        {
            Dither.OrderedArea(canvas, new Rect(0, stackBottom, w, h - stackBottom), 48);
        }

        if (stackBottom > stackTop)
        {
            if (stackLeft > 0)
            {
                Dither.OrderedArea(canvas, new Rect(0, stackTop, stackLeft, stackBottom - stackTop), 48);
            }

            if (stackRight < w)
            {
                Dither.OrderedArea(canvas, new Rect(stackRight, stackTop, w - stackRight, stackBottom - stackTop), 48);
            }
        }

        // Whisper-light grain outside the stack so the card and caret stay flat.
        if (stackTop > 0)
        {
            Grain.ApplyArea(canvas, new Rect(0, 0, w, stackTop), 0xD40Fu, 0.006f);
        }

        if (stackBottom < h)
        {
            Grain.ApplyArea(canvas, new Rect(0, stackBottom, w, h - stackBottom), 0xD40Fu, 0.006f);
        }

        if (stackBottom > stackTop)
        {
            if (stackLeft > 0)
            {
                Grain.ApplyArea(canvas, new Rect(0, stackTop, stackLeft, stackBottom - stackTop), 0xD40Fu, 0.006f);
            }

            if (stackRight < w)
            {
                Grain.ApplyArea(canvas, new Rect(stackRight, stackTop, w - stackRight, stackBottom - stackTop), 0xD40Fu, 0.006f);
            }
        }

    }

    private static int X(int width, float fraction) => (int)MathF.Round(fraction * width);

    private static int Y(int height, float fraction) => (int)MathF.Round(fraction * height);

    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    private static float Lerp(float from, float to, float t) => from + ((to - from) * Math.Clamp(t, 0f, 1f));

    private static Rect CellToPixel(Rect cell, int pixelWidth, int pixelHeight)
    {
        int x = X(pixelWidth, cell.X / (float)ReferenceCols);
        int y = Y(pixelHeight, cell.Y / (float)ReferenceRows);
        int width = Math.Max(1, X(pixelWidth, cell.Width / (float)ReferenceCols));
        int height = Math.Max(1, Y(pixelHeight, cell.Height / (float)ReferenceRows));
        return new Rect(x, y, width, height);
    }
}
