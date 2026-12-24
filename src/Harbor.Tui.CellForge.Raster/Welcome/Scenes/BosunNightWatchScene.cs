using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Packed ARGB palette roles for the Bosun Night Watch root.</summary>
public readonly record struct BosunNightWatchPalette(
    uint SkyTop,
    uint SkyHorizon,
    uint CloudBand,
    uint SeaTop,
    uint SeaDeep,
    uint Moon,
    uint MoonShade,
    uint WaterMark,
    uint WaterSpark,
    uint StackCalm,
    uint LighthouseDark,
    uint LighthouseCream,
    uint LighthouseLamp,
    uint DeckDark,
    uint DeckWood,
    uint DeckPlank,
    uint DeckLit,
    uint GunwaleLight,
    uint MastInk,
    uint RopeParchment,
    uint LanternFrame,
    uint LanternGlass,
    uint LanternCore,
    uint LanternHalo,
    uint PostInk,
    uint PostHighlight)
{
    /// <summary>Night deck palette from the approved clean root.</summary>
    public static BosunNightWatchPalette Default => new(
        0xFF04090Fu, 0xFF1A4E5Au, 0xFF071520u, 0xFF143E4Bu, 0xFF030B10u,
        0xFFD9D6B8u, 0xFF6E9A9Au, 0xFF2A6F79u, 0xFF9ED0CDu, 0xFF020B11u,
        0xFF06121Au, 0xFFD7C093u, 0xFFFFC965u, 0xFF0B1820u, 0xFF1F2A28u,
        0xFF030C11u, 0xFFC78A45u, 0xFFD7C093u, 0xFF030C12u, 0xFFD7C093u,
        0xFF0A1C24u, 0xFFFFD67Bu, 0xFFFFF5CFu, 0xFFF0A13Au, 0xFF041017u, 0xFF173B45u);
}

/// <summary>Animated root layers a host may drive independently of the static paint.</summary>
public enum BosunNightWatchAnimatedLayer : byte
{
    /// <summary>Far lighthouse lamp bloom and beam sweep.</summary>
    Lighthouse = 0,

    /// <summary>Water marks, moon path and shimmer.</summary>
    Water = 1,

    /// <summary>Deck lantern flicker, halo and sway.</summary>
    Lantern = 2,

    /// <summary>Bosun-Cat bob on the deck.</summary>
    Bosun = 3,
}

/// <summary>Timing metadata for one animated layer.</summary>
public readonly record struct BosunNightWatchLayerMotion(
    string Name,
    BosunNightWatchAnimatedLayer Layer,
    int PeriodMs,
    bool ReducedMotionStatic);

/// <summary>
/// Clean pixel noir and woodcut night deck: Bosun-Cat keeps watch on the
/// lower right under a hanging deck lantern, a far lighthouse sits on the
/// left horizon, and dark water stays quiet under the centered stack zone
/// (columns 54-95, rows 26-34) so the input card stays readable. The root
/// bakes in no text, logo, input, glitch, CRT or tear effects. Keep-out
/// rectangles use reference terminal cells (150 by 40).
/// </summary>
public sealed class BosunNightWatchScene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Reference terminal width the cell keep-outs are authored against.</summary>
    public const int ReferenceCols = 150;

    /// <summary>Reference terminal height the cell keep-outs are authored against.</summary>
    public const int ReferenceRows = 40;

    /// <summary>Catalog palette role for this scene.</summary>
    public const string PaletteRole = "bosun-amber";

    /// <summary>This scene supports the particle layer (stars and rain flecks).</summary>
    public const bool SupportsParticles = true;

    /// <summary>This scene supports the water layer (marks, moon path, reflections).</summary>
    public const bool SupportsWater = true;

    /// <summary>Centered input stack zone: columns 54-95, rows 26-34.</summary>
    public static readonly Rect StackCellRect = new(54, 26, 42, 9);

    /// <summary>Centered logo zone above the stack.</summary>
    public static readonly Rect LogoCellRect = new(60, 21, 30, 4);

    /// <summary>Model, mode and hints line below the stack.</summary>
    public static readonly Rect HintsCellRect = new(54, 35, 42, 2);

    /// <summary>Mascot placement zone on the lower right deck, clear of the stack.</summary>
    public static readonly Rect MascotCellRect = new(100, 21, 40, 17);

    /// <summary>Far lighthouse zone on the left horizon.</summary>
    public static readonly Rect LighthouseCellRect = new(29, 15, 8, 6);

    private static readonly Rect[] KeepOutArray = [StackCellRect, LogoCellRect, HintsCellRect];
    private static readonly IReadOnlyList<Rect> KeepOuts = Array.AsReadOnly(KeepOutArray);

    private static readonly string[] RoleArray =
    [
        "bosun-amber", "night-ink", "sky-horizon", "sea-deep", "sea-surface",
        "moon-cream", "cloud-band", "water-mark", "water-spark",
        "lighthouse-dark", "lighthouse-cream", "lighthouse-lamp",
        "deck-wood", "deck-plank", "deck-lit", "gunwale-light", "mast-ink",
        "rope-parchment", "lantern-amber", "lantern-core", "lantern-halo",
        "post-ink", "stack-calm",
    ];
    private static readonly IReadOnlyList<string> Roles = Array.AsReadOnly(RoleArray);

    private static readonly BosunNightWatchLayerMotion[] MotionArray =
    [
        new("lighthouse", BosunNightWatchAnimatedLayer.Lighthouse, 4800, true),
        new("water", BosunNightWatchAnimatedLayer.Water, 2600, true),
        new("lantern", BosunNightWatchAnimatedLayer.Lantern, 1100, true),
        new("bosun", BosunNightWatchAnimatedLayer.Bosun, 3200, true),
    ];
    private static readonly IReadOnlyList<BosunNightWatchLayerMotion> Motions = Array.AsReadOnly(MotionArray);

    private static readonly int[] SparkDx = [-18, 15, 24, -25, -8, 10];
    private static readonly int[] SparkDy = [-37, -28, 4, 8, -45, 26];

    private readonly MascotLayer _mascot = new();
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(new Rect(96, 18, 44, 22), cols, rows);

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.BosunNightWatch;

    /// <inheritdoc />
    public string Label => "Bosun Night Watch";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => KeepOuts;

    /// <summary>Palette role names this scene paints with.</summary>
    public IReadOnlyList<string> PaletteRoles => Roles;

    /// <summary>Animated layer timing metadata; every layer is static under reduced motion.</summary>
    public IReadOnlyList<BosunNightWatchLayerMotion> AnimatedLayers => Motions;

    /// <summary>Root palette for this scene.</summary>
    public static BosunNightWatchPalette Palette => BosunNightWatchPalette.Default;

    /// <summary>Far lighthouse lamp output (0.55 to 1); steady 1 under reduced motion.</summary>
    public float LighthouseGlow(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 1f;
        }

        float t = frame.TimeMs / 1000f;
        float v = 0.82f + (0.18f * MathF.Sin(t * (MathF.PI * 2f / 4.8f)));
        return Math.Clamp(v, 0.6f, 1f);
    }

    /// <summary>Lighthouse beam length scale (0.55 to 1); steady 0.8 under reduced motion.</summary>
    public float LighthouseBeamScale(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0.8f;
        }

        float t = frame.TimeMs / 1000f;
        float v = 0.78f + (0.22f * MathF.Sin(t * (MathF.PI * 2f / 4.8f) - 0.9f));
        return Math.Clamp(v, 0.55f, 1f);
    }

    /// <summary>Water cycle position in 0..1; zero under reduced motion.</summary>
    public float WaterPhase(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        long ms = ((frame.TimeMs % 2600) + 2600) % 2600;
        return ms / 2600f;
    }

    /// <summary>Water shimmer multiplier (0.82 to 1); steady 1 under reduced motion.</summary>
    public float WaterShimmer(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 1f;
        }

        float t = frame.TimeMs / 1000f;
        float v = 0.91f + (0.09f * MathF.Sin(t * (MathF.PI * 2f / 2.6f)));
        return Math.Clamp(v, 0.82f, 1f);
    }

    /// <summary>Deck lantern output multiplier (0.86 to 1); steady 1 under reduced motion.</summary>
    public float LanternGlow(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 1f;
        }

        float t = frame.TimeMs / 1000f;
        float v = 0.93f + (0.04f * MathF.Sin(t * 6.0f)) + (0.03f * MathF.Sin((t * 11.0f) + 1.7f));
        return Math.Clamp(v, 0.86f, 1f);
    }

    /// <summary>Lantern sway as a fraction of canvas width; zero under reduced motion.</summary>
    public float LanternSway(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        float t = frame.TimeMs / 1000f;
        return 0.004f * MathF.Sin(t * (MathF.PI * 2f / 3.4f));
    }

    /// <summary>Bosun bob as a fraction of canvas height; zero under reduced motion.</summary>
    public float BosunBob(WelcomeSceneFrame frame)
    {
        if (frame.ReducedMotion)
        {
            return 0f;
        }

        float t = frame.TimeMs / 1000f;
        return 0.006f * MathF.Sin(t * (MathF.PI * 2f / 3.2f));
    }

    /// <summary>Mascot destination in canvas pixels for the given canvas size.</summary>
    public static Rect GetMascotPixelRect(int pixelWidth, int pixelHeight, float bobFraction = 0f)
    {
        int x = X(pixelWidth, 0.655f);
        int y = Y(pixelHeight, 0.535f) + (int)MathF.Round(bobFraction * pixelHeight);
        int width = Math.Max(16, X(pixelWidth, 0.305f));
        int height = Math.Max(16, Y(pixelHeight, 0.405f));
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
        BosunNightWatchPalette pal = BosunNightWatchPalette.Default;
        int w = canvas.Width;
        int h = canvas.Height;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float light = Clamp01(frame.Layers.Light);
        float waterI = Clamp01(frame.Layers.Water);
        float particles = Clamp01(frame.Layers.Particles);
        float mascotI = Clamp01(frame.Layers.Mascot);
        float lanternGlow = LanternGlow(frame);
        float lighthouseGlow = LighthouseGlow(frame);
        float beamScale = LighthouseBeamScale(frame);
        float shimmer = WaterShimmer(frame);
        int swayPx = (int)MathF.Round(LanternSway(frame) * w);
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);
        Rect hintsPx = CellToPixel(HintsCellRect, w, h);
        int horizonY = Y(h, 0.495f);
        float unit = Math.Max(1f, w / 747f);

        // Night sky grading down to the horizon.
        Gradients.FillVertical(canvas, new Rect(0, 0, w, horizonY), pal.SkyTop, pal.SkyHorizon);

        // Woodcut cloud bands, deterministic and kept above the logo zone.
        for (int i = 0; i < 14; i++)
        {
            float nj = Grain.Noise01(i, 3, 0xB055u);
            float yf = 0.044f + (i * 0.026f) + ((nj - 0.5f) * 0.014f);
            float xf = Grain.Noise01(i, 1, 0xB055u) * 0.55f;
            float len = 0.12f + (Grain.Noise01(i, 2, 0xB055u) * 0.20f);
            float y = Y(h, yf);
            float lw = Math.Max(1f, h / 300f);
            uint cloud = Blend.WithAlpha(pal.CloudBand, 178);
            Shapes.StrokeLine(canvas, new ShapePoint(X(w, xf), y), new ShapePoint(X(w, xf + (len * 0.4f)), y - (0.007f * h)), cloud, lw);
            Shapes.StrokeLine(canvas, new ShapePoint(X(w, xf + (len * 0.4f)), y - (0.007f * h)), new ShapePoint(X(w, xf + (len * 0.75f)), y + (0.002f * h)), cloud, lw);
            Shapes.StrokeLine(canvas, new ShapePoint(X(w, xf + (len * 0.75f)), y + (0.002f * h)), new ShapePoint(X(w, xf + len), y - (0.005f * h)), cloud, lw);
            if (i % 3 == 0)
            {
                Shapes.StrokeLine(canvas,
                    new ShapePoint(X(w, xf + 0.02f), y + (0.005f * h)),
                    new ShapePoint(X(w, xf + (len * 0.7f)), y + (0.003f * h)),
                    Blend.WithAlpha(0xFF245965u, 140), Math.Max(1f, h / 400f));
            }
        }

        int moonCx = X(w, 0.276f);
        int moonCy = Y(h, 0.335f);
        int moonR = Math.Max(3, (int)(0.036f * w));

        // Sparse stars in the upper sky, clear of the moon disc.
        if (particles > 0f)
        {
            int stepX = Math.Max(6, w / 110);
            int stepY = Math.Max(6, h / 60);
            int clearR = (int)(moonR * 1.5f);
            for (int gy = stepY / 2; gy < Y(h, 0.470f); gy += stepY)
            {
                for (int gx = stepX / 2; gx < w; gx += stepX)
                {
                    float n = Grain.Noise01(gx, gy, 0x51A7u);
                    if (n < 0.92f)
                    {
                        continue;
                    }

                    int dx = gx - moonCx;
                    int dy = gy - moonCy;
                    if ((dx * dx) + (dy * dy) < clearR * clearR)
                    {
                        continue;
                    }

                    float twinkle = frame.ReducedMotion ? 1f : 0.75f + (0.25f * MathF.Sin((t * 2f) + (n * 40f)));
                    float alpha = (0.30f + (0.45f * ((n - 0.92f) / 0.08f))) * particles * Math.Clamp(twinkle, 0f, 1f);
                    uint color = n > 0.97f ? 0xFFDFE7D8u : 0xFF8DBFC4u;
                    int size = n > 0.97f ? 2 : 1;
                    Shapes.FillRect(canvas, new Rect(gx, gy, size, size), Blend.WithAlpha(color, (byte)(alpha * 255f)));
                }
            }
        }

        // Moon with flat halo rings and etched shading.
        if (light > 0f)
        {
            Gradients.FillRadial(canvas, moonCx, moonCy, Math.Max(1, (int)(0.127f * w)),
                Blend.Argb((byte)(22f * light), 0x9A, 0xD4, 0xD2), Blend.Argb(0, 0x9A, 0xD4, 0xD2));
            Gradients.FillRadial(canvas, moonCx, moonCy, Math.Max(1, (int)(0.095f * w)),
                Blend.Argb((byte)(30f * light), 0x9A, 0xD4, 0xD2), Blend.Argb(0, 0x9A, 0xD4, 0xD2));
        }

        Shapes.FillCircle(canvas, moonCx, moonCy, moonR, pal.Moon);
        uint shade = Blend.WithAlpha(pal.MoonShade, 115);
        for (int k = 0; k < 5; k++)
        {
            float dyf = -0.72f + (k * 0.34f);
            int yy = moonCy + (int)(dyf * moonR);
            int halfChord = (int)(MathF.Sqrt(Math.Max(0f, 1f - (dyf * dyf))) * moonR * 0.82f);
            Shapes.StrokeLine(canvas,
                new ShapePoint(moonCx - halfChord, yy),
                new ShapePoint(moonCx + halfChord, yy - (int)(0.06f * moonR)),
                shade, Math.Max(1f, h / 400f));
        }

        Shapes.FillCircle(canvas, moonCx - (int)(0.013f * w), moonCy - (int)(0.007f * h), Math.Max(1, (int)(0.009f * w)), Blend.WithAlpha(pal.MoonShade, 128));
        Shapes.FillCircle(canvas, moonCx + (int)(0.012f * w), moonCy + (int)(0.020f * h), Math.Max(1, (int)(0.007f * w)), Blend.WithAlpha(pal.MoonShade, 115));
        Shapes.StrokeCircle(canvas, moonCx, moonCy, moonR + Math.Max(1, (int)(0.003f * w)), Blend.WithAlpha(0xFF06131Du, 242), Math.Max(1, (int)(0.003f * w)));

        // Dark sea under a thin horizon strip.
        Gradients.FillVertical(canvas, new Rect(0, horizonY, w, h - horizonY), pal.SeaTop, pal.SeaDeep);
        Shapes.FillRect(canvas, new Rect(0, horizonY, w, Math.Max(1, Y(h, 0.505f) - horizonY)), Blend.WithAlpha(pal.SkyHorizon, 200));

        // Sparse water marks, never inside the stack pixel rect.
        if (waterI > 0f)
        {
            int stepX = Math.Max(8, w / 70);
            int stepY = Math.Max(3, h / 90);
            for (int gy = Y(h, 0.515f); gy < h; gy += stepY)
            {
                for (int gx = stepX / 2; gx < w; gx += stepX)
                {
                    float n = Grain.Noise01(gx, gy, 0x5EAu);
                    if (n < 0.86f || stackPx.Contains(gx, gy) || hintsPx.Contains(gx, gy))
                    {
                        continue;
                    }

                    float shim = frame.ReducedMotion ? 1f : 0.7f + (0.3f * MathF.Sin((t * 1.7f) + (n * 31f)));
                    float alpha = Math.Clamp((0.20f + (0.38f * ((n - 0.86f) / 0.14f))) * waterI * shimmer * shim, 0f, 1f);
                    int len = Math.Max(2, (int)(((14f + (n * 64f)) / 747f) * w));
                    uint color = n > 0.96f ? 0xFF7FB6B7u : n > 0.92f ? 0xFF2A6F79u : 0xFF174A57u;
                    Shapes.FillRect(canvas, new Rect(gx, gy, len, Math.Max(1, h / 300)), Blend.WithAlpha(color, (byte)(alpha * 255f)));
                }
            }

            // Slow moving swell lines keep the night water alive.
            Span<ShapePoint> swell = stackalloc ShapePoint[40];
            float swellPhase = (float)((frame.TimeMs % 5200) / 5200.0 * MathF.Tau);
            for (int k = 0; k < 3; k++)
            {
                int count = 0;
                float baseY = Y(h, 0.535f + (0.075f * k));
                for (float x = 0f; x <= w; x += Math.Max(5f, w / 34f))
                {
                    float y = baseY
                        + (MathF.Sin((x * 0.026f) + swellPhase + (k * 1.4f)) * Math.Max(1f, h * 0.014f))
                        + (k * h * 0.012f);
                    swell[count++] = new ShapePoint(x, y);
                }

                uint swellColor = k == 0
                    ? Blend.WithAlpha(pal.WaterSpark, (byte)(120f * waterI * shimmer))
                    : k == 1
                        ? Blend.WithAlpha(pal.WaterMark, (byte)(150f * waterI * shimmer))
                        : Blend.WithAlpha(pal.SeaTop, (byte)(180f * waterI));
                Shapes.StrokePolyline(canvas, swell[..count], swellColor, Math.Max(1f, h / 280f));
            }

            // Cold moon path on the left water, left of the stack zone.
            int pathStep = Math.Max(1, (int)MathF.Round(0.012f * h));
            for (int i = 0; i < 26; i++)
            {
                int yy = Y(h, 0.525f) + (i * pathStep);
                if (yy >= h)
                {
                    break;
                }

                float nj = Grain.Noise01(i, 7, 0xA11CEu);
                int segW = Math.Max(1, (int)(((10f + (i * 1.9f)) / 747f) * w));
                int cxp = moonCx + (int)((nj - 0.5f) * 0.045f * w);
                float fade = Math.Max(0.10f, 0.40f - (i * 0.011f)) * waterI * shimmer;
                uint pc = nj > 0.66f ? 0xFFC6DED0u : nj > 0.33f ? 0xFF9ED0CDu : 0xFF5C9AA1u;
                Shapes.FillRect(canvas, new Rect(cxp - (segW / 2), yy, segW, Math.Max(1, h / 300)), Blend.WithAlpha(pc, (byte)(fade * 255f)));
            }
        }

        // Far lighthouse on the left horizon, with a capped beam.
        int lhX = X(w, 0.221f);
        int lhBase = horizonY;
        int lhTop = Y(h, 0.410f);
        int lhRoof = Y(h, 0.383f);
        int lhLampY = Y(h, 0.410f);
        int lhHalfBase = Math.Max(1, (int)(0.0094f * w));
        int lhHalfTop = Math.Max(1, (int)(0.0054f * w));
        if (light > 0f)
        {
            int beamLen = Math.Max(4, (int)(0.17f * w * beamScale));
            Span<ShapePoint> beamPts = stackalloc ShapePoint[3];
            beamPts[0] = new ShapePoint(lhX, lhLampY);
            beamPts[1] = new ShapePoint(lhX + beamLen, lhLampY - (int)(0.030f * h));
            beamPts[2] = new ShapePoint(lhX + beamLen, lhLampY + (int)(0.042f * h));
            Shapes.FillPolygon(canvas, beamPts, Blend.WithAlpha(pal.LighthouseLamp, (byte)(34f * light * lighthouseGlow)));
            Gradients.FillRadial(canvas, lhX, lhLampY, Math.Max(2, (int)(0.031f * w)),
                Blend.WithAlpha(pal.LighthouseLamp, (byte)(130f * light * lighthouseGlow)),
                Blend.Argb(0, 0xFF, 0xC9, 0x65));
        }

        Span<ShapePoint> lhTower = stackalloc ShapePoint[4];
        lhTower[0] = new ShapePoint(lhX - lhHalfBase, lhBase);
        lhTower[1] = new ShapePoint(lhX - lhHalfTop, lhTop);
        lhTower[2] = new ShapePoint(lhX + lhHalfTop, lhTop);
        lhTower[3] = new ShapePoint(lhX + lhHalfBase, lhBase);
        Shapes.FillPolygon(canvas, lhTower, pal.LighthouseDark);
        int band1Y = Y(h, 0.420f);
        int band2Y = Y(h, 0.451f);
        int bandH = Math.Max(1, Y(h, 0.455f) - Y(h, 0.420f));
        Shapes.FillRect(canvas, new Rect(lhX - lhHalfTop - 1, band1Y, (lhHalfTop * 2) + 2, bandH), pal.LighthouseCream);
        Shapes.FillRect(canvas, new Rect(lhX - lhHalfBase + 1, band2Y, ((lhHalfBase - 1) * 2) + 2, bandH), pal.LighthouseCream);
        Span<ShapePoint> lhRoofPts = stackalloc ShapePoint[3];
        lhRoofPts[0] = new ShapePoint(lhX - lhHalfTop - 1, lhTop);
        lhRoofPts[1] = new ShapePoint(lhX, lhRoof);
        lhRoofPts[2] = new ShapePoint(lhX + lhHalfTop + 1, lhTop);
        Shapes.FillPolygon(canvas, lhRoofPts, pal.LighthouseDark);
        Shapes.FillCircle(canvas, lhX, lhLampY, Math.Max(1, (int)(0.003f * w)),
            Blend.WithAlpha(pal.LighthouseLamp, (byte)(255f * Math.Clamp(lighthouseGlow, 0f, 1f))));

        // Faint lighthouse reflection under the tower, clear of the stack.
        if (waterI > 0f && light > 0f)
        {
            for (int i = 0; i < 7; i++)
            {
                int yy = Y(h, 0.515f) + (i * Math.Max(1, (int)MathF.Round(0.014f * h)));
                float nj = Grain.Noise01(i, 21, 0x117u);
                int segW = Math.Max(1, (int)(((6f + i) / 747f) * w));
                int cxr = lhX + (int)((nj - 0.5f) * 0.020f * w);
                float fade = Math.Max(0.05f, 0.30f - (i * 0.035f)) * waterI * light * lighthouseGlow;
                Shapes.FillRect(canvas, new Rect(cxr - (segW / 2), yy, segW, Math.Max(1, h / 300)),
                    Blend.WithAlpha(pal.LighthouseLamp, (byte)(fade * 255f)));
            }
        }

        // Boardwalk deck on the right: calm plank rows instead of a sharp
        // converging wedge, so the lantern light reads without a triangle.
        Span<ShapePoint> deckPts = stackalloc ShapePoint[4];
        deckPts[0] = new ShapePoint(X(w, 0.470f), h);
        deckPts[1] = new ShapePoint(X(w, 0.605f), Y(h, 0.585f));
        deckPts[2] = new ShapePoint(w, Y(h, 0.555f));
        deckPts[3] = new ShapePoint(w, h);
        Shapes.FillPolygon(canvas, deckPts, pal.DeckDark);

        for (int i = 0; i < 14; i++)
        {
            float yf = 0.600f + (i * 0.030f);
            if (yf >= 0.990f)
            {
                break;
            }

            float leftF = 0.605f - (0.135f * ((yf - 0.585f) / 0.415f));
            int yy = Y(h, yf);
            uint pc = i % 2 == 0 ? Blend.WithAlpha(pal.DeckPlank, 220) : Blend.WithAlpha(0xFF271F1Au, 205);
            Shapes.StrokeLine(canvas,
                new ShapePoint(X(w, leftF + 0.006f), yy),
                new ShapePoint(w, yy - Math.Max(1, (int)(0.006f * h))),
                pc, Math.Max(1f, w / 260f));
        }

        // Lit grain strokes along the plank rows.
        for (int i = 0; i < 46; i++)
        {
            float yf = 0.610f + (Grain.Noise01(i, 31, 0x6A17u) * 0.370f);
            float leftF = 0.605f - (0.135f * ((yf - 0.585f) / 0.415f));
            float xf = leftF + (Grain.Noise01(i, 32, 0x6A17u) * (0.96f - leftF));
            float len = 0.025f + (Grain.Noise01(i, 34, 0x6A17u) * 0.045f);
            float na = Grain.Noise01(i, 33, 0x6A17u);
            uint gc = na > 0.66f ? Blend.WithAlpha(0xFFF0B35Au, 190) : na > 0.33f ? Blend.WithAlpha(0xFFC78A45u, 170) : Blend.WithAlpha(0xFF23464Bu, 140);
            Shapes.StrokeLine(canvas,
                new ShapePoint(X(w, xf), Y(h, yf)),
                new ShapePoint(X(w, Math.Min(0.985f, xf + len)), Y(h, yf - 0.004f)),
                gc, Math.Max(1f, w / 600f));
        }

        // Short staggered board joints break the rows without a wedge.
        for (int i = 0; i < 12; i++)
        {
            float xf = 0.52f + (Grain.Noise01(i, 44, 0x6A17u) * 0.44f);
            float yf0 = 0.600f + (Grain.Noise01(i, 45, 0x6A17u) * 0.26f);
            float leftF = 0.605f - (0.135f * ((yf0 - 0.585f) / 0.415f));
            if (xf < leftF + 0.03f)
            {
                continue;
            }

            Shapes.StrokeLine(canvas,
                new ShapePoint(X(w, xf), Y(h, yf0)),
                new ShapePoint(X(w, xf - 0.012f), Y(h, Math.Min(0.985f, yf0 + 0.060f))),
                Blend.WithAlpha(0xFF041017u, 145), Math.Max(1f, w / 380f));
        }

        // Gunwale timber along the deck's left edge.
        Shapes.StrokeLine(canvas,
            new ShapePoint(X(w, 0.470f), h), new ShapePoint(X(w, 0.605f), Y(h, 0.585f)),
            pal.DeckPlank, Math.Max(2f, w / 100f));
        Shapes.StrokeLine(canvas,
            new ShapePoint(X(w, 0.476f), h), new ShapePoint(X(w, 0.610f), Y(h, 0.585f)),
            Blend.WithAlpha(pal.GunwaleLight, 140), Math.Max(1f, w / 380f));

        // Iron bollard and coiled rope on the deck.
        int bolX = X(w, 0.677f);
        int bolY = Y(h, 0.801f);
        int bolW = Math.Max(2, (int)(0.016f * w));
        int bolH = Math.Max(3, (int)(0.092f * h));
        Shapes.FillRect(canvas, new Rect(bolX, bolY, bolW, bolH), 0xFF0D242Cu);
        Shapes.FillRect(canvas, new Rect(bolX - Math.Max(1, (int)(0.004f * w)), bolY - Math.Max(1, (int)(0.010f * h)), bolW + (2 * Math.Max(1, (int)(0.004f * w))), Math.Max(1, (int)(0.019f * h))), 0xFF1E4D56u);
        Shapes.StrokeLine(canvas,
            new ShapePoint(bolX, bolY), new ShapePoint(bolX, bolY + bolH),
            Blend.WithAlpha(0xFF6CB9BDu, 128), Math.Max(1f, w / 600f));
        int ropeCx = X(w, 0.715f);
        int ropeCy = Y(h, 0.878f);
        int ropeR = Math.Max(2, (int)(0.029f * w));
        for (int k = 0; k < 3; k++)
        {
            int rr = Math.Max(1, ropeR - (k * Math.Max(1, (int)(0.004f * w))));
            Shapes.StrokeCircle(canvas, ropeCx, ropeCy + (k * Math.Max(1, (int)(0.005f * h))), rr,
                k == 0 ? Blend.WithAlpha(pal.RopeParchment, 242) : Blend.WithAlpha(0xFFB69361u, 242),
                Math.Max(1, w / 180));
        }

        // Tall mast and rigging at the far right edge.
        float mastW = Math.Max(2f, w / 95f);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.942f), Y(h, 0.058f)), new ShapePoint(X(w, 0.926f), Y(h, 0.607f)), pal.MastInk, mastW);
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.944f), Y(h, 0.058f)), new ShapePoint(X(w, 0.928f), Y(h, 0.607f)), Blend.WithAlpha(pal.GunwaleLight, 115), Math.Max(1f, w / 400f));
        Shapes.StrokeLine(canvas, new ShapePoint(X(w, 0.888f), Y(h, 0.160f)), new ShapePoint(w, Y(h, 0.141f)), pal.MastInk, Math.Max(2f, w / 110f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(X(w, 0.945f), Y(h, 0.068f)),
            new ShapePoint(X(w, 0.760f), Y(h, 0.141f)),
            new ShapePoint(X(w, 0.680f), Y(h, 0.209f)),
            Blend.WithAlpha(0xFF02090Fu, 217), Math.Max(1f, w / 340f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(X(w, 0.943f), Y(h, 0.112f)),
            new ShapePoint(X(w, 0.760f), Y(h, 0.189f)),
            new ShapePoint(X(w, 0.680f), Y(h, 0.209f)),
            Blend.WithAlpha(pal.GunwaleLight, 97), Math.Max(1f, w / 600f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(X(w, 0.926f), Y(h, 0.583f)),
            new ShapePoint(X(w, 0.762f), Y(h, 0.680f)),
            new ShapePoint(X(w, 0.724f), Y(h, 0.738f)),
            Blend.WithAlpha(0xFF02090Fu, 179), Math.Max(1f, w / 500f));

        // Crooked lantern post bolted to the deck, hook over the lantern.
        int postBaseX = X(w, 0.640f);
        int postBaseY = Y(h, 0.874f);
        int postTopX = X(w, 0.621f);
        int postTopY = Y(h, 0.189f);
        float postW = Math.Max(2f, w / 62f);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postBaseX, postBaseY),
            new ShapePoint(X(w, 0.632f), Y(h, 0.437f)),
            new ShapePoint(postTopX, postTopY), pal.PostInk, postW);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postBaseX - (int)(0.004f * w), postBaseY),
            new ShapePoint(X(w, 0.628f), Y(h, 0.437f)),
            new ShapePoint(postTopX - (int)(0.004f * w), postTopY), pal.PostHighlight, Math.Max(1f, postW / 3f));
        Shapes.StrokeLine(canvas,
            new ShapePoint(postBaseX - (int)(0.005f * w), postBaseY - (int)(0.020f * h)),
            new ShapePoint(postTopX - (int)(0.006f * w), Y(h, 0.199f)),
            Blend.WithAlpha(0xFF6CB9BDu, 140), Math.Max(1f, w / 500f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY),
            new ShapePoint(X(w, 0.634f), Y(h, 0.150f)),
            new ShapePoint(X(w, 0.696f), Y(h, 0.241f)), pal.PostInk, Math.Max(2f, w / 75f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY + (int)(0.005f * h)),
            new ShapePoint(X(w, 0.636f), Y(h, 0.160f)),
            new ShapePoint(X(w, 0.696f), Y(h, 0.241f)),
            Blend.WithAlpha(pal.GunwaleLight, 140), Math.Max(1f, w / 600f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postBaseX + (int)(0.006f * w), Y(h, 0.497f)),
            new ShapePoint(X(w, 0.678f), Y(h, 0.364f)),
            new ShapePoint(X(w, 0.696f), Y(h, 0.262f)), pal.PostInk, Math.Max(1f, w / 250f));
        Shapes.FillRect(canvas, new Rect(X(w, 0.625f), Y(h, 0.854f), Math.Max(2, (int)(0.036f * w)), Math.Max(1, (int)(0.027f * h))), 0xFF153943u);
        Shapes.FillRect(canvas, new Rect(X(w, 0.625f), Y(h, 0.854f), Math.Max(2, (int)(0.036f * w)), Math.Max(1, (int)(0.005f * h))), Blend.WithAlpha(0xFF6CB9BDu, 200));

        int lanternCx = X(w, 0.695f) + swayPx;
        int lanternCy = Y(h, 0.320f);
        Shapes.StrokeLine(canvas,
            new ShapePoint(X(w, 0.696f), Y(h, 0.241f)),
            new ShapePoint(lanternCx, lanternCy - (int)(0.079f * h)), pal.PostInk, Math.Max(1f, w / 250f));

        // Warm cone from the lantern across the deck toward the Bosun.
        if (light > 0f)
        {
            Gradients.FillRadial(canvas, lanternCx, Y(h, 0.540f), Math.Max(4, (int)(0.270f * w)),
                Blend.WithAlpha(pal.LanternHalo, (byte)(30f * light * lanternGlow)), Blend.Argb(0, 0xF0, 0xA1, 0x3A));
            Gradients.FillRadial(canvas, X(w, 0.667f), Y(h, 0.780f), Math.Max(2, (int)(0.174f * w)),
                Blend.WithAlpha(pal.LanternHalo, (byte)(30f * light * lanternGlow)), Blend.Argb(0, 0xF0, 0xA1, 0x3A));
        }

        DrawLantern(canvas, lanternCx, lanternCy, unit, pal, light * lanternGlow);

        // Reflected lantern streaks over the wet planks, right of the stack.
        if (waterI > 0f)
        {
            for (int i = 0; i < 18; i++)
            {
                float nx = Grain.Noise01(i, 41, 0xBAD0u);
                float ny = Grain.Noise01(i, 42, 0xBAD0u);
                int rx = X(w, 0.72f + (nx * 0.16f));
                int ry = Y(h, 0.889f + (ny * 0.081f));
                int len = Math.Max(2, (int)(((6f + (nx * 18f)) / 747f) * w));
                float fade = (0.15f + (ny * 0.30f)) * waterI * light * lanternGlow;
                uint rc = nx > 0.5f ? 0xFFFFC965u : 0xFFF0A13Au;
                Shapes.FillRect(canvas, new Rect(rx, ry, len, Math.Max(1, h / 300)), Blend.WithAlpha(rc, (byte)(fade * 255f)));
            }
        }

        // Front deck shadow grading to the lower edge.
        Gradients.FillVertical(canvas, new Rect(0, Y(h, 0.800f), w, h - Y(h, 0.800f)),
            Blend.Argb(0, 0x02, 0x08, 0x0D), Blend.Argb(115, 0x02, 0x08, 0x0D));

        // Soft bloom over the lamps, reusing scratch after first size.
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

            int bloomRadius = Math.Clamp(w / 220, 2, 8);
            Glow.Bloom(canvas, _bloomScratch, bloomRadius, 175, 0.40f * light, _bloomRows!);
        }

        Grain.Apply(canvas, 0x6A17u, 0.010f);

        // Soft radial pockets under the centered stack and logo zones.
        SoftPocket(canvas, stackPx, pal.StackCalm, 190);
        SoftPocket(canvas, logoPx, pal.StackCalm, 120);

        // Deck shadow under the Bosun, then the watchkeeper sprite.
        if (mascotI > 0f)
        {
            Rect dest = GetMascotPixelRect(w, h, BosunBob(frame) * mascotI);
            int shadowCx = dest.X + (dest.Width / 2);
            int shadowCy = dest.Bottom - Math.Max(1, (int)(0.018f * h));
            int shadowRx = Math.Max(2, (int)(0.105f * w));
            int shadowRy = Math.Max(1, (int)(0.030f * h));
            Span<ShapePoint> shadowPts = stackalloc ShapePoint[24];
            for (int i = 0; i < 24; i++)
            {
                float a = (i / 24f) * MathF.PI * 2f;
                shadowPts[i] = new ShapePoint(shadowCx + (MathF.Cos(a) * shadowRx), shadowCy + (MathF.Sin(a) * shadowRy));
            }

            Shapes.FillPolygon(canvas, shadowPts, Blend.WithAlpha(0xFF020A0Fu, 140));
            float timeSec = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
            MascotHiResScene mascotScene = new(
                MascotCandidateId.BosunCat,
                frame.MascotState,
                timeSec,
                ReducedMotion: frame.ReducedMotion,
                ArtStyle: MascotArtStyle.HarborCel);
            _mascot.Render(canvas, mascotScene, dest, stackPx);
            GradeMascot(canvas, dest);
        }

        // Rain flecks drifting down the left and center, outside the pockets.
        if (particles > 0f)
        {
            int rainTop = 0;
            int rainBottom = Y(h, 0.830f);
            int rainRange = Math.Max(1, rainBottom - rainTop);
            float fall = frame.ReducedMotion ? 0f : (((frame.TimeMs % 4000) + 4000) % 4000) / 4000f * (0.25f * h);
            for (int i = 0; i < 95; i++)
            {
                float nx = Grain.Noise01(i, 51, 0xACEu);
                float ny = Grain.Noise01(i, 52, 0xACEu);
                int rx = X(w, nx);
                int ry = rainTop + (int)(((ny * rainRange) + fall) % rainRange);
                if (stackPx.Contains(rx, ry) || logoPx.Contains(rx, ry))
                {
                    continue;
                }

                int len = Math.Max(2, (int)(((5f + (nx * 10f)) / 412f) * h));
                int ex = rx - (int)(len * 0.3f);
                int ey = ry + len;
                if (stackPx.Contains(ex, ey) || logoPx.Contains(ex, ey))
                {
                    continue;
                }

                uint rc = nx > 0.66f ? 0xFFB8DEDBU : nx > 0.33f ? 0xFFD7C093u : 0xFFFFC965u;
                float alpha = (0.06f + (ny * 0.14f)) * particles;
                Shapes.StrokeLine(canvas, new ShapePoint(rx, ry), new ShapePoint(ex, ey),
                    Blend.WithAlpha(rc, (byte)(alpha * 255f)), Math.Max(1f, w / 600f));
            }
        }
    }

    private static void GradeMascot(Canvas canvas, Rect dest)
    {
        int x0 = Math.Max(0, dest.X);
        int y0 = Math.Max(0, dest.Y);
        int x1 = Math.Min(canvas.Width, dest.Right);
        int y1 = Math.Min(canvas.Height, dest.Bottom);
        Span<uint> pixels = canvas.Pixels;
        int width = canvas.Width;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int index = (y * width) + x;
                uint pixel = pixels[index];
                uint alpha = pixel >> 24;
                if (alpha == 0)
                {
                    continue;
                }

                byte r = (byte)((pixel >> 16) & 0xFFu);
                byte g = (byte)((pixel >> 8) & 0xFFu);
                byte b = (byte)(pixel & 0xFFu);
                if (r > 205 && g > 200 && b > 190)
                {
                    // Knock the bright white rim down to the amber deck palette.
                    r = (byte)(r * 0.66f);
                    g = (byte)(g * 0.60f);
                    b = (byte)(b * 0.48f);
                }
                else
                {
                    r = (byte)Math.Min(255f, (r * 0.84f) + 4f);
                    g = (byte)Math.Min(255f, (g * 0.80f) + 2f);
                    b = (byte)(b * 0.76f);
                }

                pixels[index] = (alpha << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
            }
        }
    }

    private static void DrawLantern(Canvas canvas, int cx, int cy, float unit, BosunNightWatchPalette pal, float glow)
    {
        float g = Math.Clamp(glow, 0f, 1f);
        if (g > 0f)
        {
            Gradients.FillRadial(canvas, cx, cy, Math.Max(2, (int)(150f * unit)),
                Blend.WithAlpha(pal.LanternHalo, (byte)(97f * g)), Blend.Argb(0, 0xF0, 0xA1, 0x3A));
            Gradients.FillRadial(canvas, cx, cy, Math.Max(2, (int)(74f * unit)),
                Blend.WithAlpha(0xFFFFC965u, (byte)(107f * g)), Blend.Argb(0, 0xFF, 0xC9, 0x65));
        }

        int hw = Math.Max(1, (int)(22f * unit));
        int capY = cy - (int)(30f * unit);
        int glassY = cy - (int)(20f * unit);
        int glassH = Math.Max(2, (int)(34f * unit));
        Shapes.StrokeLine(canvas, new ShapePoint(cx, cy - (int)(54f * unit)), new ShapePoint(cx, capY), pal.PostInk, Math.Max(1f, 4f * unit));
        Span<ShapePoint> capPts = stackalloc ShapePoint[4];
        capPts[0] = new ShapePoint(cx - hw, capY);
        capPts[1] = new ShapePoint(cx + hw, capY);
        capPts[2] = new ShapePoint(cx + Math.Max(1, (int)(17f * unit)), glassY);
        capPts[3] = new ShapePoint(cx - Math.Max(1, (int)(17f * unit)), glassY);
        Shapes.FillPolygon(canvas, capPts, 0xFF07161Du);
        Span<ShapePoint> bodyPts = stackalloc ShapePoint[4];
        bodyPts[0] = new ShapePoint(cx - Math.Max(1, (int)(15f * unit)), glassY);
        bodyPts[1] = new ShapePoint(cx + Math.Max(1, (int)(15f * unit)), glassY);
        bodyPts[2] = new ShapePoint(cx + Math.Max(1, (int)(19f * unit)), glassY + glassH);
        bodyPts[3] = new ShapePoint(cx - Math.Max(1, (int)(19f * unit)), glassY + glassH);
        Shapes.FillPolygon(canvas, bodyPts, pal.LanternFrame);
        Span<ShapePoint> edgePts = stackalloc ShapePoint[5];
        bodyPts.CopyTo(edgePts);
        edgePts[4] = edgePts[0];
        Shapes.StrokePolyline(canvas, edgePts, Blend.WithAlpha(0xFFD08B31u, (byte)(242f * Math.Max(g, 0.35f))), Math.Max(1f, 1.8f * unit));

        int glassW = Math.Max(2, (int)(22f * unit));
        int glassX = cx - (glassW / 2);
        int glassTop = cy - (int)(15f * unit);
        int glassHH = Math.Max(2, (int)(25f * unit));
        Gradients.FillVertical(canvas, new Rect(glassX, glassTop, glassW, glassHH),
            Blend.WithAlpha(pal.LanternGlass, (byte)(250f * Math.Max(g, 0.25f))),
            Blend.WithAlpha(0xFFF0A13Au, (byte)(235f * Math.Max(g, 0.25f))));
        Shapes.FillCircle(canvas, cx, cy - (int)(2f * unit), Math.Max(1, (int)(12f * unit)),
            Blend.WithAlpha(pal.LanternCore, (byte)(217f * Math.Max(g, 0.25f))));
        uint bar = Blend.WithAlpha(0xFF9B541Fu, 217);
        float barW = Math.Max(1f, 1.5f * unit);
        Shapes.StrokeLine(canvas, new ShapePoint(cx, glassTop), new ShapePoint(cx, glassTop + glassHH), bar, barW);
        Shapes.StrokeLine(canvas, new ShapePoint(glassX, cy - (int)(2f * unit)), new ShapePoint(glassX + glassW, cy - (int)(2f * unit)), bar, barW);

        Span<ShapePoint> basePts = stackalloc ShapePoint[4];
        int baseY = glassY + glassH;
        basePts[0] = new ShapePoint(cx - Math.Max(1, (int)(21f * unit)), baseY);
        basePts[1] = new ShapePoint(cx + Math.Max(1, (int)(21f * unit)), baseY);
        basePts[2] = new ShapePoint(cx + Math.Max(1, (int)(15f * unit)), baseY + Math.Max(1, (int)(7f * unit)));
        basePts[3] = new ShapePoint(cx - Math.Max(1, (int)(15f * unit)), baseY + Math.Max(1, (int)(7f * unit)));
        Shapes.FillPolygon(canvas, basePts, 0xFF08171Eu);
        Shapes.StrokeLine(canvas,
            new ShapePoint(cx - Math.Max(1, (int)(18f * unit)), baseY + Math.Max(1, (int)(7f * unit))),
            new ShapePoint(cx + Math.Max(1, (int)(18f * unit)), baseY + Math.Max(1, (int)(7f * unit))),
            Blend.WithAlpha(pal.LanternHalo, (byte)(204f * Math.Max(g, 0.35f))), Math.Max(1f, 1.8f * unit));

        for (int i = 0; i < SparkDx.Length; i++)
        {
            Shapes.FillCircle(canvas, cx + (int)(SparkDx[i] * unit), cy + (int)(SparkDy[i] * unit),
                Math.Max(1, (int)(1.1f * unit)), Blend.WithAlpha(0xFFFFC965u, (byte)(204f * Math.Max(g, 0.3f))));
        }
    }

    private static void SoftPocket(Canvas canvas, Rect core, uint color, byte coreAlpha)
    {
        if (core.Width <= 0 || core.Height <= 0)
        {
            return;
        }

        int cx = core.X + (core.Width / 2);
        int cy = core.Y + (core.Height / 2);
        int radius = Math.Max(core.Width, core.Height) + (canvas.Width / 9);
        Gradients.FillRadial(canvas, cx, cy, radius,
            Blend.WithAlpha(color, coreAlpha), Blend.WithAlpha(color, 0));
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
