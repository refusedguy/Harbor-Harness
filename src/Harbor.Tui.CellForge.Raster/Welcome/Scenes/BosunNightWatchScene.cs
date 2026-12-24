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
    /// <summary>Night harbor palette graded for the cel-shaded pier scene.</summary>
    public static BosunNightWatchPalette Default => new(
        0xFF030614u, 0xFF1E5B68u, 0xFF16394Eu, 0xFF1A5564u, 0xFF04101Cu,
        0xFFF2E0B4u, 0xFFB9AD8Au, 0xFF2C6F7Bu, 0xFF8ECBC6u, 0xFF020A10u,
        0xFF06141Eu, 0xFFE6D2A2u, 0xFFFFC45Cu, 0xFF171210u, 0xFF3B2416u,
        0xFF6B4223u, 0xFFE0A455u, 0xFFC98B4Cu, 0xFF08121Au, 0xFFC9A675u,
        0xFF0E1A20u, 0xFFFFD275u, 0xFFFFF1BDu, 0xFFF2A43Cu, 0xFF081017u, 0xFFD69752u);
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
/// Cel-shaded night harbor: Bosun-Cat keeps watch as a large clean hero on a
/// simple wooden pier in the right foreground under a hanging amber lantern,
/// while the left opens onto moonlit sea, cloud banks and a far lighthouse.
/// The centered stack zone (columns 54-95, rows 26-34) stays a calm dark pocket.
/// The root bakes in no text, logo, input, glitch, CRT or tear effects.
/// Keep-out rectangles use reference terminal cells (150 by 40).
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

    /// <summary>Mascot placement zone on the lower right pier, clear of the stack.</summary>
    public static readonly Rect MascotCellRect = new(100, 19, 43, 20);

    /// <summary>Far lighthouse zone on the left horizon.</summary>
    public static readonly Rect LighthouseCellRect = new(40, 14, 9, 9);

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

    private static readonly float[] PlankSeams =
    [
        0.632f, 0.662f, 0.696f, 0.735f, 0.780f, 0.832f, 0.892f, 0.960f, 1.000f,
    ];

    private static readonly int[] SparkDx = [-18, 15, 24, -25, -8, 10];
    private static readonly int[] SparkDy = [-37, -28, 4, 8, -45, 26];

    private readonly MascotLayer _mascot = new();
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(new Rect(100, 18, 45, 22), cols, rows);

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
        int x = X(pixelWidth, 0.530f);
        int y = Y(pixelHeight, 0.285f) + (int)MathF.Round(bobFraction * pixelHeight);
        int width = Math.Max(16, X(pixelWidth, 0.540f));
        int height = Math.Max(16, Y(pixelHeight, 0.655f));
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
        float waterPhase = WaterPhase(frame);
        int swayPx = (int)MathF.Round(LanternSway(frame) * w);
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);
        Rect hintsPx = CellToPixel(HintsCellRect, w, h);
        Rect mascotDest = GetMascotPixelRect(w, h, BosunBob(frame) * mascotI);
        int horizonY = Y(h, 0.555f);
        int moonCx = X(w, 0.195f);
        int moonCy = Y(h, 0.255f);
        int moonR = Math.Max(4, (int)(0.052f * w));

        // Cel sky: four flat indigo-to-teal tonal bands with ordered-dither seams.
        int skyBandA = Y(h, 0.130f);
        int skyBandB = Y(h, 0.270f);
        int skyBandC = Y(h, 0.400f);
        uint skyUpper = Blend.Lerp(pal.SkyTop, pal.SkyHorizon, 0.22f);
        uint skyMid = Blend.Lerp(pal.SkyTop, pal.SkyHorizon, 0.46f);
        uint skyNear = Blend.Lerp(pal.SkyTop, pal.SkyHorizon, 0.70f);
        int bandRows = Math.Max(2, h / 96);
        Shapes.FillRect(canvas, new Rect(0, 0, w, Math.Max(1, skyBandA)), pal.SkyTop);
        Shapes.FillRect(canvas, new Rect(0, skyBandA, w, Math.Max(1, skyBandB - skyBandA)), skyUpper);
        Shapes.FillRect(canvas, new Rect(0, skyBandB, w, Math.Max(1, skyBandC - skyBandB)), skyMid);
        Shapes.FillRect(canvas, new Rect(0, skyBandC, w, Math.Max(1, horizonY - skyBandC)), skyNear);
        DrawDitherBand(canvas, 0, w, Math.Max(0, skyBandA - (bandRows / 2)), bandRows, pal.SkyTop, skyUpper);
        DrawDitherBand(canvas, 0, w, Math.Max(0, skyBandB - (bandRows / 2)), bandRows, skyUpper, skyMid);
        DrawDitherBand(canvas, 0, w, Math.Max(0, skyBandC - (bandRows / 2)), bandRows, skyMid, skyNear);

        // Horizon haze as a clipped cel band with a stippled upper edge.
        int hazeH = Math.Max(2, (int)(0.110f * h));
        uint hazeColor = Blend.Lerp(pal.SkyHorizon, 0xFF3E7E80u, 0.46f);
        int hazeTop = Math.Max(0, horizonY - hazeH);
        Shapes.FillRect(canvas, new Rect(0, hazeTop, w, Math.Max(1, hazeH)), hazeColor);
        DrawDitherBand(canvas, 0, w, hazeTop, bandRows, skyNear, hazeColor);

        // Slow atmospheric mist ribbon drifting across the lower sky.
        int mistY = Math.Clamp(Y(h, 0.455f) + (int)(MathF.Sin(t * 0.30f) * h * 0.006f), 0, Math.Max(0, horizonY - 1));
        int mistShift = (int)(MathF.Sin(t * 0.17f) * w * 0.020f);
        uint mistColor = Blend.WithAlpha(0xFF7FBDB8u, 72);
        for (int mx = 0; mx < w; mx++)
        {
            int shifted = ((mx + mistShift) % Math.Max(1, w) + w) % w;
            if (Dither.Bayer4(shifted, mistY) < 4 + (shifted % 3))
            {
                canvas.Plot(mx, mistY, mistColor);
                if ((mx & 1) == 0 && mistY + 1 < horizonY)
                {
                    canvas.Plot(mx, mistY + 1, Blend.WithAlpha(mistColor, 44));
                }
            }
        }

        // Sparse stars in the upper sky, clear of the moon disc.
        if (particles > 0f)
        {
            int stepX = Math.Max(8, w / 120);
            int stepY = Math.Max(6, h / 56);
            int clearR = (int)(moonR * 1.7f);
            int skyLimit = Y(h, 0.470f);
            for (int gy = stepY / 2; gy < skyLimit; gy += stepY)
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

                    float twinkle = frame.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin((t * 1.8f) + (n * 42f)));
                    float alpha = (0.28f + (0.48f * ((n - 0.90f) / 0.10f))) * particles * Math.Clamp(twinkle, 0f, 1f);
                    uint color = n > 0.965f ? 0xFFE8E2C8u : 0xFF9CC5CCu;
                    int size = n > 0.965f ? Math.Max(2, w / 747) : 1;
                    Shapes.FillRect(canvas, new Rect(gx, gy, size, size), Blend.WithAlpha(color, ByteAlpha(alpha)));
                }
            }
        }

        // Layered cel cloud banks with ink silhouettes and slow drift.
        int inkW = Math.Max(2, Math.Min(4, h / 200));
        int cloudH = Math.Max(4, (int)(0.040f * h));
        int driftA = (int)(MathF.Sin(t * 0.14f) * w * 0.012f);
        int driftB = (int)(MathF.Sin((t * 0.11f) + 1.7f) * w * 0.009f);
        int driftC = (int)(MathF.Sin((t * 0.09f) + 3.1f) * w * 0.007f);
        DrawCloudBank(canvas, pal, X(w, 0.720f) + driftA, Y(h, 0.140f), X(w, 0.410f), cloudH, inkW, false);
        DrawCloudBank(canvas, pal, X(w, 0.515f) + driftB, Y(h, 0.100f), X(w, 0.220f), Math.Max(3, (int)(0.026f * h)), inkW, true);
        DrawCloudBank(canvas, pal, X(w, 0.135f) + driftC, Y(h, 0.438f), X(w, 0.250f), Math.Max(3, (int)(0.028f * h)), inkW, true);

        // Moon: stippled cel halo, ink contour, toned disc and quiet mare spots.
        DrawCelHalo(canvas, moonCx, moonCy, Math.Max(2, (int)(moonR * 3.2f)), 0xFFC8D8C8u,
            ByteAlpha(0.16f + (0.16f * light)), 3);
        uint moonInk = 0xFF030B14u;
        Shapes.FillCircle(canvas, moonCx, moonCy, moonR + inkW, moonInk);
        Shapes.FillCircle(canvas, moonCx, moonCy, moonR, pal.MoonShade);
        int moonInnerR = Math.Max(2, (int)(moonR * 0.90f));
        Shapes.FillCircle(canvas,
            moonCx - Math.Max(1, (int)(moonR * 0.08f)),
            moonCy - Math.Max(1, (int)(moonR * 0.08f)),
            moonInnerR, pal.Moon);
        uint moonRim = Blend.Lerp(pal.Moon, 0xFFFBF2D8u, 0.55f);
        Shapes.StrokeCircle(canvas, moonCx - Math.Max(1, (int)(moonR * 0.08f)),
            moonCy - Math.Max(1, (int)(moonR * 0.08f)), Math.Max(1, moonInnerR - 1), moonRim, Math.Max(1, inkW / 2));
        uint mare = Blend.Lerp(pal.Moon, pal.MoonShade, 0.62f);
        Shapes.FillCircle(canvas, moonCx + (int)(moonR * 0.24f), moonCy - (int)(moonR * 0.12f), Math.Max(1, (int)(moonR * 0.12f)), mare);
        Shapes.FillCircle(canvas, moonCx - (int)(moonR * 0.20f), moonCy + (int)(moonR * 0.22f), Math.Max(1, (int)(moonR * 0.10f)), mare);
        Shapes.FillCircle(canvas, moonCx + (int)(moonR * 0.06f), moonCy + (int)(moonR * 0.34f), Math.Max(1, (int)(moonR * 0.08f)), mare);

        // Cel sea: flat teal-to-navy tonal bands with ordered-dither steps.
        int seaBandA = Y(h, 0.650f);
        int seaBandB = Y(h, 0.755f);
        int seaBandC = Y(h, 0.870f);
        uint seaUpper = Blend.Lerp(pal.SeaTop, pal.SeaDeep, 0.34f);
        uint seaMid = Blend.Lerp(pal.SeaTop, pal.SeaDeep, 0.62f);
        uint seaLow = Blend.Lerp(pal.SeaTop, pal.SeaDeep, 0.82f);
        Shapes.FillRect(canvas, new Rect(0, horizonY, w, Math.Max(1, seaBandA - horizonY)), pal.SeaTop);
        Shapes.FillRect(canvas, new Rect(0, seaBandA, w, Math.Max(1, seaBandB - seaBandA)), seaUpper);
        Shapes.FillRect(canvas, new Rect(0, seaBandB, w, Math.Max(1, seaBandC - seaBandB)), seaMid);
        Shapes.FillRect(canvas, new Rect(0, seaBandC, w, Math.Max(1, h - seaBandC)), seaLow);
        DrawDitherBand(canvas, 0, w, Math.Max(horizonY, seaBandA - (bandRows / 2)), bandRows, pal.SeaTop, seaUpper);
        DrawDitherBand(canvas, 0, w, Math.Max(horizonY, seaBandB - (bandRows / 2)), bandRows, seaUpper, seaMid);
        DrawDitherBand(canvas, 0, w, Math.Max(horizonY, seaBandC - (bandRows / 2)), bandRows, seaMid, seaLow);
        Shapes.FillRect(canvas, new Rect(0, Math.Max(horizonY - 1, 0), w, Math.Max(1, inkW / 2)), Blend.WithAlpha(moonInk, 200));
        Shapes.FillRect(canvas, new Rect(0, horizonY, w, Math.Max(1, h / 300)), Blend.WithAlpha(0xFF9CC7C4u, 150));
        DrawCelHalo(canvas, moonCx, horizonY + Math.Max(2, h / 80), Math.Max(4, (int)(0.110f * w)), pal.Moon,
            ByteAlpha(0.14f + (0.12f * light)), 2);

        DrawWaterMarks(canvas, pal, w, h, waterI, shimmer, waterPhase, t, frame.ReducedMotion,
            light, lighthouseGlow, horizonY, moonCx, X(w, 0.295f), stackPx, hintsPx);
        DrawLighthouse(canvas, pal, w, h, light, lighthouseGlow, beamScale);
        DrawPier(canvas, pal, w, h, light, lanternGlow, waterI, t, frame.ReducedMotion, swayPx, stackPx);
        DrawPostAndLantern(canvas, pal, w, h, Clamp01(lanternGlow * (0.35f + (0.65f * light))), swayPx, t, frame.ReducedMotion);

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
            Glow.Bloom(canvas, _bloomScratch, bloomRadius, 172, 0.32f * light, _bloomRows!);
        }

        Grain.Apply(canvas, 0x6A17u, 0.008f);

        // Soft radial pockets under the centered stack and logo zones.
        SoftPocket(canvas, stackPx, pal.StackCalm, 195);
        SoftPocket(canvas, logoPx, pal.StackCalm, 135);

        // Deck shadow under the Bosun, then the watchkeeper sprite.
        if (mascotI > 0f)
        {
            int shadowCx = mascotDest.X + (int)(mascotDest.Width * 0.52f);
            int shadowCy = mascotDest.Bottom - Math.Max(1, (int)(0.012f * h));
            int shadowRx = Math.Max(2, (int)(0.085f * w));
            int shadowRy = Math.Max(1, (int)(0.022f * h));
            Span<ShapePoint> shadowPts = stackalloc ShapePoint[20];
            for (int i = 0; i < 20; i++)
            {
                float a = (i / 20f) * MathF.Tau;
                shadowPts[i] = new ShapePoint(shadowCx + (MathF.Cos(a) * shadowRx), shadowCy + (MathF.Sin(a) * shadowRy));
            }

            Shapes.FillPolygon(canvas, shadowPts, Blend.WithAlpha(0xFF020A0Fu, 130));
            float timeSec = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
            MascotHiResScene mascotScene = new(
                MascotCandidateId.BosunCat,
                frame.MascotState,
                timeSec,
                LookX: -0.22f,
                LookY: -0.05f,
                ReducedMotion: frame.ReducedMotion,
                ArtStyle: MascotArtStyle.HarborCel);
            _mascot.Render(canvas, mascotScene, mascotDest, stackPx);
            GradeMascot(canvas, mascotDest, stackPx, _mascot);
        }

        // Rain flecks drifting down, kept out of the stack, logo, hints and mascot.
        if (particles > 0f)
        {
            DrawRain(canvas, pal, w, h, particles, frame.ReducedMotion, frame.TimeMs, stackPx, logoPx, hintsPx, mascotDest);
        }
    }

    private static void DrawCloudBank(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int cx,
        int cy,
        int width,
        int height,
        int inkW,
        bool back)
    {
        const int puffs = 5;
        uint ink = 0xFF030B14u;
        uint body = back
            ? Blend.Lerp(pal.CloudBand, pal.SkyHorizon, 0.34f)
            : Blend.Lerp(pal.CloudBand, pal.SkyHorizon, 0.12f);
        uint shade = back
            ? Blend.Lerp(pal.CloudBand, pal.SkyTop, 0.72f)
            : Blend.Lerp(pal.CloudBand, pal.SkyTop, 0.56f);
        uint rim = Blend.Lerp(pal.CloudBand, pal.WaterSpark, back ? 0.32f : 0.58f);
        int puffSpan = Math.Max(2, width / puffs);

        // Ink silhouette pass.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < puffs; i++)
            {
                float u = i / (puffs - 1f);
                float bulge = 1f - MathF.Abs(u - 0.5f);
                int px = cx - (width / 2) + (int)(u * width);
                int r = Math.Max(2, (int)(height * (0.40f + (0.34f * bulge))));
                int py = cy - (int)(r * 0.38f) + (int)((1f - bulge) * height * 0.22f);
                if (pass == 0)
                {
                    Shapes.FillCircle(canvas, px, py, r + inkW, ink);
                }
                else
                {
                    Shapes.FillCircle(canvas, px, py, r, body);
                }
            }
        }

        // Scalloped belly, underside shade and top rim in a second pass.
        for (int i = 0; i < puffs; i++)
        {
            float u = i / (puffs - 1f);
            float bulge = 1f - MathF.Abs(u - 0.5f);
            int px = cx - (width / 2) + (int)(u * width);
            int r = Math.Max(2, (int)(height * (0.40f + (0.34f * bulge))));
            int py = cy - (int)(r * 0.38f) + (int)((1f - bulge) * height * 0.22f);

            int shadeR = Math.Max(1, (int)(r * 0.70f));
            int shadeY = py + (int)(r * 0.28f);
            Shapes.FillCircle(canvas, px, shadeY, shadeR, shade);

            // Ordered stipple along the shade seam to break the flat band.
            int seamY = shadeY - (int)(shadeR * 0.30f);
            int x0 = Math.Max(cx - (width / 2), px - shadeR);
            int x1 = Math.Min(cx + (width / 2), px + shadeR);
            for (int sx = x0; sx <= x1; sx += 2)
            {
                if (Dither.Bayer4(sx, seamY) < 7)
                {
                    canvas.Plot(sx, seamY, Blend.WithAlpha(body, 150));
                }
            }

            int rimR = Math.Max(1, (int)(r * 0.34f));
            int rimY = py - (int)(r * 0.46f);
            Shapes.FillCircle(canvas, px, rimY, rimR, rim);
            int glintR = Math.Max(1, rimR / 2);
            Shapes.FillCircle(canvas, px - (rimR / 3), rimY - (rimR / 3), glintR,
                Blend.WithAlpha(0xFFE8EBD4u, back ? (byte)70 : (byte)115));

            // Short crisp highlight dash along the top rim.
            int dashW = Math.Max(2, Math.Min(puffSpan / 3, r));
            Shapes.FillRect(canvas, new Rect(px - (dashW / 2), rimY - rimR - 1, dashW, Math.Max(1, inkW / 2)), rim);
        }
    }

    private static void DrawDitherBand(Canvas canvas, int x0, int x1, int yStart, int rows, uint upper, uint lower)
    {
        int left = Math.Max(0, x0);
        int right = Math.Min(canvas.Width, x1);
        int top = Math.Max(0, yStart);
        int bottom = Math.Min(canvas.Height, yStart + rows);
        if (rows <= 0 || left >= right || top >= bottom)
        {
            return;
        }

        float invRows = 1f / (rows + 1);
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        bool opaque = (upper >> 24) == 0xFFu && (lower >> 24) == 0xFFu;
        for (int y = top; y < bottom; y++)
        {
            float threshold = ((y - yStart) + 1) * invRows;
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                float d = (Dither.Bayer4(k, y) + 0.5f) / 16f;
                if (d < threshold)
                {
                    mask |= 1 << k;
                }
            }

            int row = y * canvasW;
            for (int x = left; x < right; x++)
            {
                uint color = ((mask >> (x & 3)) & 1) != 0 ? lower : upper;
                int index = row + x;
                if (opaque)
                {
                    pixels[index] = color;
                }
                else
                {
                    canvas.Plot(x, y, color);
                }
            }
        }
    }

    private static void DrawCelHalo(Canvas canvas, int cx, int cy, int maxR, uint color, byte alpha, int bands)
    {
        int count = Math.Max(1, bands);
        for (int i = count; i >= 1; i--)
        {
            float u = i / (float)count;
            int r = Math.Max(1, (int)(maxR * u));
            byte a = ByteAlpha((alpha / 255f) * (0.42f + (0.58f * (1f - u))));
            Shapes.FillCircle(canvas, cx, cy, r, Blend.WithAlpha(color, a));
        }

        // Ordered dither flecks on the outer ring soften the cel edge.
        int outer = Math.Max(2, maxR);
        uint fleck = Blend.WithAlpha(color, alpha);
        if ((fleck >> 24) == 0u)
        {
            return;
        }

        int canvasW = canvas.Width;
        int canvasH = canvas.Height;
        Span<uint> pixels = canvas.Pixels;
        bool fleckOpaque = (fleck >> 24) == 0xFFu;
        int yMin = Math.Max(-outer, -cy);
        int yMax = Math.Min(outer, canvasH - 1 - cy);
        for (int y = yMin; y <= yMax; y++)
        {
            int py = cy + y;
            int span = (int)MathF.Sqrt(Math.Max(0f, (outer * outer) - (y * y)));
            int pxMin = Math.Max(0, cx - span);
            int pxMax = Math.Min(canvasW - 1, cx + span);
            int startOffset = cx - span;
            int startPx = pxMin + (((startOffset - pxMin) & 1) + 2) % 2;
            if (startPx > pxMax)
            {
                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, py) < 3)
                {
                    mask |= 1 << k;
                }
            }

            int row = py * canvasW;
            for (int px = startPx; px <= pxMax; px += 2)
            {
                if (((mask >> (px & 3)) & 1) != 0)
                {
                    int index = row + px;
                    pixels[index] = fleckOpaque ? fleck : Blend.Over(pixels[index], fleck);
                }
            }
        }
    }

    private static void DrawWaterMarks(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        float waterI,
        float shimmer,
        float waterPhase,
        float t,
        bool reducedMotion,
        float light,
        float lighthouseGlow,
        int horizonY,
        int moonCx,
        int lhX,
        Rect stackPx,
        Rect hintsPx)
    {
        float move = reducedMotion || waterI <= 0f ? 0f : waterPhase * MathF.Tau;
        float waterBase = 0.45f + (0.55f * waterI);
        int reflectTop = horizonY + Math.Max(2, h / 120);
        uint ink = 0xFF030B14u;
        int leftX = X(w, 0.010f);
        int rightX = X(w, 0.620f);
        float amp = Math.Max(1f, h * 0.009f);
        float fine = Math.Max(1f, h * 0.003f);
        int inkPx = Math.Max(1, h / 300);

        // Layered cel wave bands: flat troughs, ink contour and crisp crest lines.
        Span<ShapePoint> band = stackalloc ShapePoint[64];
        Span<ShapePoint> crest = stackalloc ShapePoint[32];
        for (int k = 0; k < 4; k++)
        {
            int baseY = Y(h, 0.570f + (k * 0.105f));
            int bandH = Math.Max(2, (int)(h * (0.018f + (k * 0.006f))));
            int count = 0;
            for (int i = 0; i < 32; i++)
            {
                float u = i / 31f;
                float x = leftX + ((rightX - leftX) * u);
                float y = baseY
                    + (MathF.Sin((u * 6.0f) + move + (k * 1.35f)) * amp)
                    + (MathF.Sin((u * 15.0f) + (k * 0.8f)) * fine);
                crest[i] = new ShapePoint(x, y);
                band[count++] = new ShapePoint(x, y);
            }

            for (int i = 31; i >= 0; i--)
            {
                band[count++] = new ShapePoint(crest[i].X, crest[i].Y + bandH);
            }

            float troughAlpha = (0.26f + (0.18f * waterI * shimmer)) * waterBase * (k == 0 ? 0.72f : 1f);
            Shapes.FillPolygon(canvas, band[..count], Blend.WithAlpha(ink, ByteAlpha(troughAlpha)));
            Shapes.StrokePolyline(canvas, crest, Blend.WithAlpha(ink, ByteAlpha(0.50f + (0.30f * waterI))), Math.Max(1f, inkPx));

            float crestAlpha = (0.30f + (0.42f * waterI * shimmer)) * waterBase;
            uint crestColor = k == 0 ? pal.WaterSpark : Blend.Lerp(pal.WaterMark, pal.WaterSpark, 0.55f);
            Shapes.StrokePolyline(canvas, crest, Blend.WithAlpha(crestColor, ByteAlpha(crestAlpha)), Math.Max(1.2f, h / 300f));

            // Short foam crescents riding the crest peaks.
            for (int f = 0; f < 4; f++)
            {
                float fu = 0.12f + (f * 0.22f) + (k * 0.05f);
                float fx = leftX + ((rightX - leftX) * fu);
                float fy = baseY
                    + (MathF.Sin((fu * 6.0f) + move + (k * 1.35f)) * amp)
                    + (MathF.Sin((fu * 15.0f) + (k * 0.8f)) * fine) - (amp * 0.5f);
                int dashW = Math.Max(2, (int)(w * (0.010f + (f * 0.004f))));
                Shapes.StrokeQuadraticBezier(canvas,
                    new ShapePoint(fx - (dashW * 0.5f), fy + 1f),
                    new ShapePoint(fx, fy - (amp * 0.9f)),
                    new ShapePoint(fx + (dashW * 0.5f), fy + 1f),
                    Blend.WithAlpha(pal.WaterSpark, ByteAlpha(crestAlpha * 0.95f)), Math.Max(1f, h / 320f));
            }
        }

        // Moon path broken into crisp cel dashes widening toward the foreground.
        int pathDrift = reducedMotion || waterI <= 0f ? 0 : 1;
        for (int i = 0; i < 20; i++)
        {
            float u = i / 19f;
            int yy = reflectTop + (int)(u * Math.Max(1, h - reflectTop - 2));
            float nj = Grain.Noise01(i, 7, 0xA11CEu);
            int segW = Math.Max(2, (int)((0.012f + (u * 0.056f)) * w));
            int jitter = (int)((nj - 0.5f) * 0.040f * w);
            int drift = pathDrift == 0 ? 0 : (int)(MathF.Sin((t * 1.3f) + (i * 0.7f)) * 0.006f * w);
            int cxp = moonCx + jitter + drift;
            if ((uint)cxp >= (uint)w || stackPx.Contains(cxp, yy) || hintsPx.Contains(cxp, yy))
            {
                continue;
            }

            float fade = (0.62f - (u * 0.34f)) * waterBase * (0.74f + (0.26f * shimmer));
            uint pc = nj > 0.60f ? pal.Moon : nj > 0.30f ? pal.WaterSpark : pal.WaterMark;
            int dashH = Math.Max(1, h / 280);
            Shapes.FillRect(canvas, new Rect(cxp - (segW / 2), yy, segW, dashH), Blend.WithAlpha(ink, ByteAlpha(fade * 0.55f)));
            Shapes.FillRect(canvas, new Rect(cxp - (segW / 2), yy, Math.Max(2, segW - 3), Math.Max(1, dashH - 1)),
                Blend.WithAlpha(pc, ByteAlpha(fade)));
        }

        // Amber lighthouse reflection segmented into short dither-broken dashes.
        for (int i = 0; i < 12; i++)
        {
            float u = i / 11f;
            int yy = reflectTop + (int)(u * Math.Max(1, h - reflectTop - 2) * 0.72f);
            float nj = Grain.Noise01(i, 21, 0x117u);
            int segW = Math.Max(2, (int)((0.012f + (u * 0.036f)) * w));
            int drift = pathDrift == 0 ? 0 : (int)(MathF.Sin((t * 1.1f) + i) * 0.003f * w);
            int cxp = lhX + (int)((nj - 0.5f) * 0.024f * w) + drift;
            if ((uint)cxp >= (uint)w || stackPx.Contains(cxp, yy))
            {
                continue;
            }

            float fade = (0.46f - (u * 0.30f)) * waterBase * (0.35f + (0.65f * light * lighthouseGlow));
            int dashW = Math.Max(2, segW - (i & 1) * 2);
            Shapes.FillRect(canvas, new Rect(cxp - (dashW / 2), yy, dashW, Math.Max(1, h / 310)),
                Blend.WithAlpha(pal.LighthouseLamp, ByteAlpha(fade)));
            if (Dither.Bayer4(i, yy) < 8)
            {
                Shapes.FillRect(canvas, new Rect(cxp - (dashW / 2) - 1, yy + 1, Math.Max(1, dashW / 3), Math.Max(1, h / 420)),
                    Blend.WithAlpha(pal.LanternCore, ByteAlpha(fade * 0.5f)));
            }
        }

        // Sparse cool glints on the open sea with a stippled halo.
        int stepX = Math.Max(10, w / 72);
        int stepY = Math.Max(4, h / 56);
        int topY = horizonY + Math.Max(2, h / 90);
        for (int gy = topY; gy < h; gy += stepY)
        {
            for (int gx = stepX / 2; gx < w; gx += stepX)
            {
                if (stackPx.Contains(gx, gy) || hintsPx.Contains(gx, gy))
                {
                    continue;
                }

                float n = Grain.Noise01(gx, gy, 0x5EAu);
                if (n < 0.90f)
                {
                    continue;
                }

                float shim = reducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin((t * 1.6f) + (n * 33f)));
                float alpha = (0.12f + (0.26f * ((n - 0.90f) / 0.10f))) * waterBase * shimmer * Math.Clamp(shim, 0f, 1f);
                int len = Math.Max(2, (int)(((12f + (n * 42f)) / 747f) * w));
                uint color = n > 0.965f ? pal.WaterSpark : pal.WaterMark;
                int glintH = Math.Max(1, h / 320);
                Shapes.FillRect(canvas, new Rect(gx, gy, len, glintH), Blend.WithAlpha(color, ByteAlpha(alpha)));
                if (Dither.Bayer4(gx, gy) < 6)
                {
                    Shapes.FillRect(canvas, new Rect(gx - 1, gy - 1, Math.Max(1, len / 3), glintH),
                        Blend.WithAlpha(0xFFE8F4ECu, ByteAlpha(alpha * 0.6f)));
                }
            }
        }
    }

    private static void DrawLighthouse(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        float light,
        float lighthouseGlow,
        float beamScale)
    {
        int lhX = X(w, 0.295f);
        int lhBaseY = Y(h, 0.548f);
        int lhTopY = Y(h, 0.412f);
        int lhRoofY = Y(h, 0.356f);
        int lhLampY = Y(h, 0.392f);
        int halfBase = Math.Max(2, (int)(0.0135f * w));
        int halfTop = Math.Max(1, (int)(0.0075f * w));
        float power = 0.35f + (0.65f * Clamp01(light) * Clamp01(lighthouseGlow));

        // Banded cel lamp bloom and a stepped translucent fan of light reaching left.
        DrawCelHalo(canvas, lhX, lhLampY, Math.Max(3, (int)(0.085f * w)), pal.LighthouseLamp,
            ByteAlpha(0.36f * power), 3);

        int inkW = Math.Max(2, Math.Min(4, h / 200));
        uint ink = 0xFF030B14u;
        int beamFarX = Math.Max(0, lhX - (int)(0.205f * beamScale * w));
        Span<ShapePoint> beamPts = stackalloc ShapePoint[4];
        beamPts[0] = new ShapePoint(lhX, lhLampY - (h * 0.008f));
        beamPts[1] = new ShapePoint(beamFarX, lhLampY - (h * 0.095f));
        beamPts[2] = new ShapePoint(beamFarX, lhLampY + (h * 0.050f));
        beamPts[3] = new ShapePoint(lhX, lhLampY + (h * 0.010f));
        Shapes.FillPolygon(canvas, beamPts, Blend.WithAlpha(0xFFFFD98Au, ByteAlpha((0.04f + (0.09f * Clamp01(light))) * power)));
        beamPts[1] = new ShapePoint(beamFarX, lhLampY - (h * 0.050f));
        beamPts[2] = new ShapePoint(beamFarX, lhLampY + (h * 0.028f));
        Shapes.FillPolygon(canvas, beamPts, Blend.WithAlpha(0xFFFFE6A8u, ByteAlpha((0.04f + (0.08f * Clamp01(light))) * power)));
        Shapes.StrokeLine(canvas, beamPts[0], beamPts[1], Blend.WithAlpha(ink, 60), Math.Max(1f, h / 420f));
        Shapes.StrokeLine(canvas, beamPts[2], beamPts[3], Blend.WithAlpha(ink, 60), Math.Max(1f, h / 420f));

        // Low rocky headland under the tower: ink contour, lit facet and dither.
        Span<ShapePoint> headland = stackalloc ShapePoint[8];
        headland[0] = new ShapePoint(X(w, 0.190f), Y(h, 0.568f));
        headland[1] = new ShapePoint(X(w, 0.225f), Y(h, 0.552f));
        headland[2] = new ShapePoint(X(w, 0.262f), Y(h, 0.538f));
        headland[3] = new ShapePoint(X(w, 0.305f), Y(h, 0.532f));
        headland[4] = new ShapePoint(X(w, 0.352f), Y(h, 0.539f));
        headland[5] = new ShapePoint(X(w, 0.388f), Y(h, 0.552f));
        headland[6] = new ShapePoint(X(w, 0.405f), Y(h, 0.570f));
        headland[7] = headland[0];
        Shapes.FillPolygon(canvas, headland[..7], 0xFF07131Eu);
        Span<ShapePoint> rockLit = stackalloc ShapePoint[4];
        rockLit[0] = headland[2];
        rockLit[1] = headland[3];
        rockLit[2] = new ShapePoint(X(w, 0.315f), Y(h, 0.552f));
        rockLit[3] = new ShapePoint(X(w, 0.262f), Y(h, 0.552f));
        Shapes.FillPolygon(canvas, rockLit, Blend.WithAlpha(0xFF2F6474u, 150));
        Shapes.StrokePolyline(canvas, headland[..8], Blend.WithAlpha(ink, 230), Math.Max(1f, inkW * 0.8f));
        Shapes.StrokeLine(canvas, headland[2], headland[4], Blend.WithAlpha(0xFF5C99A0u, 160), Math.Max(1f, h / 360f));

        // Tapered tower in two cel tones with ink contour and warm cream bands.
        Span<ShapePoint> tower = stackalloc ShapePoint[4];
        tower[0] = new ShapePoint(lhX - halfBase, lhBaseY);
        tower[1] = new ShapePoint(lhX - halfTop, lhTopY);
        tower[2] = new ShapePoint(lhX + halfTop, lhTopY);
        tower[3] = new ShapePoint(lhX + halfBase, lhBaseY);
        Shapes.FillPolygon(canvas, tower, pal.LighthouseDark);
        Span<ShapePoint> towerLit = stackalloc ShapePoint[4];
        towerLit[0] = new ShapePoint(lhX - (halfBase * 0.15f), lhBaseY);
        towerLit[1] = new ShapePoint(lhX - (halfTop * 0.15f), lhTopY);
        towerLit[2] = tower[2];
        towerLit[3] = tower[3];
        Shapes.FillPolygon(canvas, towerLit, Blend.Lerp(pal.LighthouseDark, 0xFF3D7581u, 0.42f));
        Span<ShapePoint> towerEdge = stackalloc ShapePoint[5];
        tower.CopyTo(towerEdge);
        towerEdge[4] = tower[0];
        Shapes.StrokePolyline(canvas, towerEdge, Blend.WithAlpha(ink, 235), Math.Max(1f, inkW * 0.8f));
        Shapes.StrokeLine(canvas, tower[2], tower[3], Blend.WithAlpha(0xFF67A1AAu, 200), Math.Max(1f, h / 380f));

        int bandH = Math.Max(2, (int)(0.020f * h));
        Span<ShapePoint> band = stackalloc ShapePoint[4];
        for (int b = 0; b < 2; b++)
        {
            int by0 = Y(h, 0.430f + (b * 0.058f));
            int by1 = by0 + bandH;
            float w0 = HalfWidthAt(by0, lhTopY, lhBaseY, halfTop, halfBase);
            float w1 = HalfWidthAt(by1, lhTopY, lhBaseY, halfTop, halfBase);
            band[0] = new ShapePoint(lhX - w0, by0);
            band[1] = new ShapePoint(lhX + w0, by0);
            band[2] = new ShapePoint(lhX + w1, by1);
            band[3] = new ShapePoint(lhX - w1, by1);
            Shapes.FillPolygon(canvas, band, pal.LighthouseCream);
            Shapes.StrokeLine(canvas, band[0], band[1], Blend.WithAlpha(ink, 170), Math.Max(1f, h / 520f));
            Shapes.StrokeLine(canvas, band[3], band[2], Blend.WithAlpha(pal.MoonShade, 210), Math.Max(1f, h / 480f));
        }

        // Gallery, lantern room and conical cap with ink frame and glint.
        int galW = (halfTop * 2) + Math.Max(4, (int)(0.012f * w));
        int galH = Math.Max(2, (int)(0.010f * h));
        Shapes.FillRect(canvas, new Rect(lhX - (galW / 2), lhTopY - (galH / 2), galW, galH), pal.LighthouseDark);
        Shapes.FillRect(canvas, new Rect(lhX - (galW / 2), lhTopY - (galH / 2), galW, Math.Max(1, galH / 3)),
            Blend.WithAlpha(pal.LighthouseCream, 180));
        Shapes.StrokeRect(canvas, new Rect(lhX - (galW / 2), lhTopY - (galH / 2), galW, galH),
            Blend.WithAlpha(ink, 220), Math.Max(1, inkW / 2));

        int roomTop = lhTopY - (int)(0.034f * h);
        int roomH = Math.Max(3, (int)(0.032f * h));
        int roomW = Math.Max(3, halfTop * 2);
        Shapes.FillRect(canvas, new Rect(lhX - (roomW / 2), roomTop, roomW, roomH), 0xFF0B1A22u);
        Shapes.FillRect(canvas, new Rect(lhX - (roomW / 2) + 1, roomTop + 1, Math.Max(1, roomW - 2), Math.Max(1, roomH - 2)),
            pal.LighthouseLamp);
        Shapes.StrokeRect(canvas, new Rect(lhX - (roomW / 2), roomTop, roomW, roomH),
            Blend.WithAlpha(ink, 210), Math.Max(1, inkW / 2));

        Span<ShapePoint> roof = stackalloc ShapePoint[3];
        roof[0] = new ShapePoint(lhX - (int)(halfTop * 1.9f), roomTop);
        roof[1] = new ShapePoint(lhX, lhRoofY);
        roof[2] = new ShapePoint(lhX + (int)(halfTop * 1.9f), roomTop);
        Shapes.FillPolygon(canvas, roof, pal.LighthouseDark);
        Span<ShapePoint> roofEdge = stackalloc ShapePoint[4];
        roofEdge[0] = roof[0];
        roofEdge[1] = roof[1];
        roofEdge[2] = roof[2];
        roofEdge[3] = roof[0];
        Shapes.StrokePolyline(canvas, roofEdge, Blend.WithAlpha(ink, 235), Math.Max(1f, inkW * 0.8f));
        Shapes.StrokeLine(canvas, roof[1], roof[2], Blend.WithAlpha(0xFFD9A355u, 165), Math.Max(1f, h / 420f));
        Shapes.FillCircle(canvas, lhX, lhLampY, Math.Max(2, (int)(0.0065f * w)),
            Blend.WithAlpha(pal.LanternCore, ByteAlpha(0.82f + (0.18f * lighthouseGlow))));
        Shapes.FillCircle(canvas, lhX, lhRoofY, Math.Max(1, w / 720), Blend.WithAlpha(pal.LighthouseLamp, 220));
    }

    private static void DrawPier(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        float light,
        float lanternGlow,
        float waterI,
        float t,
        bool reducedMotion,
        int swayPx,
        Rect stackPx)
    {
        int yBack = Y(h, 0.632f);
        Span<ShapePoint> deck = stackalloc ShapePoint[4];
        deck[0] = new ShapePoint(X(w, 0.650f), yBack);
        deck[1] = new ShapePoint(w, yBack);
        deck[2] = new ShapePoint(w, h);
        deck[3] = new ShapePoint(X(w, 0.625f), h);
        Shapes.FillPolygon(canvas, deck, pal.DeckDark);

        // Alternating plank bands widening toward the foreground.
        uint woodEven = pal.DeckWood;
        uint woodOdd = Blend.Lerp(pal.DeckDark, pal.DeckWood, 0.58f);
        Span<ShapePoint> plank = stackalloc ShapePoint[4];
        for (int i = 0; i < PlankSeams.Length - 1; i++)
        {
            float yf0 = PlankSeams[i];
            float yf1 = PlankSeams[i + 1];
            int y0 = Y(h, yf0);
            int y1 = Y(h, yf1);
            plank[0] = new ShapePoint(X(w, PierLeft(yf0)), y0);
            plank[1] = new ShapePoint(w, y0);
            plank[2] = new ShapePoint(w, y1);
            plank[3] = new ShapePoint(X(w, PierLeft(yf1)), y1);
            Shapes.FillPolygon(canvas, plank, i % 2 == 0 ? woodEven : woodOdd);
        }

        // Ink contour around the pier silhouette.
        uint pierInk = 0xFF030B14u;
        int pierInkW = Math.Max(2, Math.Min(4, h / 200));
        Shapes.StrokeLine(canvas, deck[0], deck[3], Blend.WithAlpha(pierInk, 240), pierInkW * 0.85f);
        Shapes.StrokeLine(canvas, deck[0], deck[1], Blend.WithAlpha(pierInk, 240), pierInkW * 0.85f);

        // Dark seams with a crisp lit lip.
        float seamW = Math.Max(2f, w / 420f);
        for (int i = 1; i < PlankSeams.Length - 1; i++)
        {
            int yy = Y(h, PlankSeams[i]);
            int lx = X(w, PierLeft(PlankSeams[i]));
            Shapes.StrokeLine(canvas, new ShapePoint(lx, yy), new ShapePoint(w, yy), Blend.WithAlpha(0xFF05090Cu, 210), seamW);
            Shapes.StrokeLine(canvas, new ShapePoint(lx + 2, yy - 2), new ShapePoint(w, yy - 2),
                Blend.WithAlpha(pal.DeckPlank, 115), Math.Max(1f, seamW * 0.5f));
        }

        // Staggered board joints.
        for (int i = 1; i < 7; i++)
        {
            float yf0 = PlankSeams[i];
            float yf1 = PlankSeams[i + 1];
            float left = PierLeft(yf0);
            float xf = left + 0.18f + (Grain.Noise01(i, 44, 0x6A17u) * 0.30f);
            int jx0 = X(w, xf);
            int jy0 = Y(h, yf0) + 3;
            int jy1 = Y(h, yf1) - 2;
            Shapes.StrokeLine(canvas, new ShapePoint(jx0, jy0), new ShapePoint(jx0 - (int)(0.004f * w), jy1),
                Blend.WithAlpha(0xFF04080Bu, 165), Math.Max(1f, w / 520f));
        }

        // Warm grain strokes concentrated around the lantern pool.
        float lit = light * lanternGlow;
        for (int i = 0; i < 26; i++)
        {
            float yf = 0.660f + (Grain.Noise01(i, 31, 0x6A17u) * 0.315f);
            float leftF = PierLeft(yf) + 0.012f;
            float xf = leftF + (Grain.Noise01(i, 32, 0x6A17u) * (0.985f - leftF));
            float len = 0.018f + (Grain.Noise01(i, 34, 0x6A17u) * 0.045f);
            if (xf + len > 0.988f)
            {
                len = 0.988f - xf;
            }

            if (len <= 0.005f)
            {
                continue;
            }

            float na = Grain.Noise01(i, 33, 0x6A17u);
            float warm = (1f - Math.Clamp(MathF.Abs(xf - 0.81f) / 0.22f, 0f, 1f)) * (0.40f + (0.60f * lit));
            uint gc = na > 0.72f
                ? Blend.WithAlpha(pal.DeckLit, ByteAlpha(0.14f + (0.50f * warm)))
                : na > 0.36f
                    ? Blend.WithAlpha(pal.DeckPlank, ByteAlpha(0.22f + (0.42f * warm)))
                    : Blend.WithAlpha(0xFF15242Bu, 120);
            Shapes.StrokeLine(canvas, new ShapePoint(X(w, xf), Y(h, yf)), new ShapePoint(X(w, xf + len), Y(h, yf - 0.003f)),
                gc, Math.Max(1f, w / 600f));
        }

        // Warm lantern pool on the wet boards: three stepped cel ellipses.
        int poolCx = X(w, 0.845f) + (swayPx / 2);
        int poolCy = Y(h, 0.878f);
        int poolRx = Math.Max(6, (int)(0.145f * w));
        int poolRy = Math.Max(2, (int)(0.075f * h));
        float poolA = 0.10f + (0.13f * lit);
        FillCelEllipse(canvas, poolCx, poolCy, poolRx, poolRy, Blend.WithAlpha(pal.LanternHalo, ByteAlpha(poolA)));
        FillCelEllipse(canvas, poolCx, poolCy, (int)(poolRx * 0.66f), (int)(poolRy * 0.70f),
            Blend.WithAlpha(pal.LanternHalo, ByteAlpha(poolA * 1.45f)));
        FillCelEllipse(canvas, X(w, 0.830f) + (swayPx / 3), Y(h, 0.872f), Math.Max(4, (int)(0.075f * w)), Math.Max(2, (int)(0.038f * h)),
            Blend.WithAlpha(0xFFFFC965u, ByteAlpha(poolA * 1.55f)));

        // Stippled rim flecks around the pool break the cel edge.
        uint poolColor = Blend.WithAlpha(pal.LanternHalo, ByteAlpha(poolA * 0.9f));
        for (int i = 0; i < 36; i++)
        {
            float a = (i / 36f) * MathF.Tau;
            int fx = poolCx + (int)(MathF.Cos(a) * poolRx * 1.02f);
            int fy = poolCy + (int)(MathF.Sin(a) * poolRy * 1.02f);
            if (fy >= yBack && fy < h && fx >= X(w, PierLeft((float)fy / h)) && Dither.Bayer4(fx, fy) < 11)
            {
                canvas.Plot(fx, fy, poolColor);
            }
        }

        // Reflected lantern glints over the wet planks.
        if (waterI > 0f)
        {
            for (int i = 0; i < 18; i++)
            {
                float nx = Grain.Noise01(i, 41, 0xBAD0u);
                float ny = Grain.Noise01(i, 42, 0xBAD0u);
                float xf = 0.70f + (nx * 0.27f);
                float yf = 0.69f + (ny * 0.28f);
                if (xf < PierLeft(yf) + 0.02f)
                {
                    continue;
                }

                int rx = X(w, xf);
                int ry = Y(h, yf);
                if (stackPx.Contains(rx, ry))
                {
                    continue;
                }

                float pulse = reducedMotion ? 1f : 0.70f + (0.30f * MathF.Sin((t * 1.4f) + (i * 0.9f)));
                int len = Math.Max(2, (int)((0.010f + (nx * 0.024f)) * w));
                float fade = (0.12f + (ny * 0.18f)) * waterI * (0.40f + (0.60f * lit)) * pulse;
                uint rc = nx > 0.5f ? pal.DeckLit : pal.LanternHalo;
                Shapes.FillRect(canvas, new Rect(rx, ry, len, Math.Max(1, h / 320)), Blend.WithAlpha(rc, ByteAlpha(fade)));
            }
        }

        // Pier end fascia board and timber edge beam.
        int leftBackX = X(w, PierLeft(0.632f));
        int fasciaH = Math.Max(2, (int)(0.020f * h));
        Shapes.FillRect(canvas, new Rect(leftBackX, yBack, w - leftBackX, fasciaH), pal.DeckPlank);
        Shapes.FillRect(canvas, new Rect(leftBackX, yBack, w - leftBackX, Math.Max(1, h / 260)), Blend.WithAlpha(pal.DeckLit, 165));
        int fasciaLip = Math.Max(1, h / 360);
        Shapes.FillRect(canvas, new Rect(leftBackX, yBack + fasciaH - fasciaLip, w - leftBackX, fasciaLip), Blend.WithAlpha(0xFF05080Bu, 200));
        Shapes.StrokeLine(canvas, new ShapePoint(leftBackX, yBack), new ShapePoint(w, yBack),
            Blend.WithAlpha(pierInk, 225), Math.Max(1f, pierInkW * 0.7f));
        int notchX = leftBackX + Math.Max(2, w / 50);
        int notchY = yBack + (fasciaH / 2);
        int notchW = Math.Max(2, w / 120);
        Shapes.FillRect(canvas, new Rect(notchX, notchY, notchW, Math.Max(1, h / 420)), Blend.WithAlpha(pierInk, 190));

        int ex0 = X(w, PierLeft(0.632f));
        int ex1 = X(w, PierLeft(1f));
        uint rail = Blend.Lerp(pal.DeckWood, pal.DeckPlank, 0.55f);
        Shapes.StrokeLine(canvas, new ShapePoint(ex0, yBack), new ShapePoint(ex1, h), rail, Math.Max(3f, w / 95f));
        Shapes.StrokeLine(canvas, new ShapePoint(ex0 + (int)(0.003f * w), yBack), new ShapePoint(ex1 + (int)(0.003f * w), h),
            Blend.WithAlpha(pal.GunwaleLight, 195), Math.Max(1f, w / 380f));
        Shapes.StrokeLine(canvas, new ShapePoint(ex0 + (int)(0.007f * w), yBack), new ShapePoint(ex1 + (int)(0.007f * w), h),
            Blend.WithAlpha(pal.DeckLit, 90), Math.Max(1f, w / 560f));
        Shapes.StrokeLine(canvas, new ShapePoint(ex0 - (int)(0.005f * w), yBack), new ShapePoint(ex1 - (int)(0.005f * w), h),
            Blend.WithAlpha(0xFF04090Du, 235), Math.Max(1f, w / 420f));
    }

    private static void DrawPostAndLantern(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        float glow,
        int swayPx,
        float t,
        bool reducedMotion)
    {
        float unit = Math.Max(1f, w / 900f);
        int baseX = X(w, 0.648f);
        int baseY = Y(h, 0.632f);
        int postTopX = X(w, 0.650f);
        int postTopY = Y(h, 0.165f);
        float postW = Math.Max(3f, w / 78f);
        int midX = X(w, 0.646f);
        int midY = Y(h, 0.390f);

        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX, baseY),
            new ShapePoint(midX, midY),
            new ShapePoint(postTopX, postTopY), pal.PostInk, postW);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX + (postW * 0.24f), baseY),
            new ShapePoint(midX + (postW * 0.24f), midY),
            new ShapePoint(postTopX + (postW * 0.24f), postTopY),
            Blend.WithAlpha(pal.PostHighlight, 185), Math.Max(1f, postW * 0.22f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX - (postW * 0.26f), baseY),
            new ShapePoint(midX - (postW * 0.26f), midY),
            new ShapePoint(postTopX - (postW * 0.26f), postTopY),
            Blend.WithAlpha(0xFF3C6C78u, 90), Math.Max(1f, postW * 0.18f));

        int hookX = X(w, 0.718f);
        int hookY = Y(h, 0.152f);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY),
            new ShapePoint(X(w, 0.652f), Y(h, 0.096f)),
            new ShapePoint(hookX, hookY), pal.PostInk, Math.Max(2f, postW * 0.72f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY - (postW * 0.20f)),
            new ShapePoint(X(w, 0.652f), Y(h, 0.096f) - (postW * 0.20f)),
            new ShapePoint(hookX, hookY - (postW * 0.20f)),
            Blend.WithAlpha(pal.PostHighlight, 150), Math.Max(1f, postW * 0.18f));
        Shapes.FillCircle(canvas, hookX, hookY, Math.Max(2, (int)(postW * 0.32f)), pal.PostInk);

        int lanternCx = hookX + swayPx;
        int lanternCy = Y(h, 0.292f);
        int lanternTopY = lanternCy - (int)(54f * unit);
        Shapes.StrokeLine(canvas, new ShapePoint(hookX, hookY), new ShapePoint(lanternCx, lanternTopY),
            pal.PostInk, Math.Max(1f, w / 420f));
        DrawLantern(canvas, lanternCx, lanternCy, unit, pal, glow, t, reducedMotion);
    }

    private static void DrawLantern(
        Canvas canvas,
        int cx,
        int cy,
        float unit,
        BosunNightWatchPalette pal,
        float glow,
        float t,
        bool reducedMotion)
    {
        float g = Math.Clamp(glow, 0f, 1f);
        uint ink = 0xFF030B14u;
        DrawCelHalo(canvas, cx, cy, Math.Max(4, (int)(150f * unit)), pal.LanternHalo,
            ByteAlpha(0.30f + (0.24f * g)), 3);
        DrawCelHalo(canvas, cx, cy, Math.Max(3, (int)(78f * unit)), 0xFFFFC965u,
            ByteAlpha(0.34f + (0.28f * g)), 2);

        int hw = Math.Max(2, (int)(22f * unit));
        int capY = cy - (int)(30f * unit);
        int glassY = cy - (int)(20f * unit);
        int glassH = Math.Max(3, (int)(34f * unit));
        Shapes.StrokeLine(canvas, new ShapePoint(cx, cy - (int)(54f * unit)), new ShapePoint(cx, capY),
            pal.PostInk, Math.Max(1f, 4f * unit));

        Span<ShapePoint> capPts = stackalloc ShapePoint[4];
        capPts[0] = new ShapePoint(cx - hw, capY);
        capPts[1] = new ShapePoint(cx + hw, capY);
        capPts[2] = new ShapePoint(cx + Math.Max(1, (int)(17f * unit)), glassY);
        capPts[3] = new ShapePoint(cx - Math.Max(1, (int)(17f * unit)), glassY);
        Shapes.FillPolygon(canvas, capPts, 0xFF07161Du);
        Span<ShapePoint> capEdge = stackalloc ShapePoint[5];
        capPts.CopyTo(capEdge);
        capEdge[4] = capEdge[0];
        Shapes.StrokePolyline(canvas, capEdge, Blend.WithAlpha(ink, 235), Math.Max(1f, 2f * unit));
        Shapes.StrokeLine(canvas, capPts[0], capPts[1], Blend.WithAlpha(pal.PostHighlight, 170), Math.Max(1f, 2.2f * unit));

        Span<ShapePoint> bodyPts = stackalloc ShapePoint[4];
        bodyPts[0] = new ShapePoint(cx - Math.Max(1, (int)(15f * unit)), glassY);
        bodyPts[1] = new ShapePoint(cx + Math.Max(1, (int)(15f * unit)), glassY);
        bodyPts[2] = new ShapePoint(cx + Math.Max(1, (int)(19f * unit)), glassY + glassH);
        bodyPts[3] = new ShapePoint(cx - Math.Max(1, (int)(19f * unit)), glassY + glassH);
        Shapes.FillPolygon(canvas, bodyPts, pal.LanternFrame);
        Span<ShapePoint> edgePts = stackalloc ShapePoint[5];
        bodyPts.CopyTo(edgePts);
        edgePts[4] = edgePts[0];
        Shapes.StrokePolyline(canvas, edgePts, Blend.WithAlpha(0xFFD08B31u, ByteAlpha(0.55f + (0.40f * g))), Math.Max(1f, 1.8f * unit));

        int glassW = Math.Max(2, (int)(22f * unit));
        int glassX = cx - (glassW / 2);
        int glassTop = cy - (int)(15f * unit);
        int glassHH = Math.Max(2, (int)(25f * unit));
        int glassThird = Math.Max(1, glassHH / 3);
        uint glassA = Blend.WithAlpha(pal.LanternGlass, ByteAlpha(0.74f + (0.26f * g)));
        uint glassB = Blend.WithAlpha(0xFFF0A13Au, ByteAlpha(0.74f + (0.26f * g)));
        Shapes.FillRect(canvas, new Rect(glassX, glassTop, glassW, glassThird), glassA);
        Shapes.FillRect(canvas, new Rect(glassX, glassTop + glassThird, glassW, glassThird), Blend.Lerp(glassA, glassB, 0.55f));
        Shapes.FillRect(canvas, new Rect(glassX, glassTop + (glassThird * 2), glassW, Math.Max(1, glassHH - (glassThird * 2))), glassB);
        Shapes.StrokeRect(canvas, new Rect(glassX, glassTop, glassW, glassHH), Blend.WithAlpha(ink, 190), Math.Max(1, (int)unit));
        Shapes.FillCircle(canvas, cx, cy - (int)(2f * unit), Math.Max(1, (int)(11f * unit)),
            Blend.WithAlpha(pal.LanternCore, ByteAlpha(0.72f + (0.24f * g))));

        uint bar = Blend.WithAlpha(0xFF9B541Fu, 220);
        float barW = Math.Max(1f, 1.5f * unit);
        Shapes.StrokeLine(canvas, new ShapePoint(cx, glassTop), new ShapePoint(cx, glassTop + glassHH), bar, barW);
        Shapes.StrokeLine(canvas, new ShapePoint(glassX, cy - (int)(2f * unit)),
            new ShapePoint(glassX + glassW, cy - (int)(2f * unit)), bar, barW);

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
            Blend.WithAlpha(pal.LanternHalo, ByteAlpha(0.45f + (0.45f * g))), Math.Max(1f, 1.8f * unit));

        // Warm motes drifting around the lamp.
        for (int i = 0; i < SparkDx.Length; i++)
        {
            float drift = reducedMotion ? 0f : MathF.Sin((t * 1.6f) + (i * 1.3f)) * 2.4f * unit;
            float rise = reducedMotion ? 0f : MathF.Cos((t * 1.1f) + (i * 0.8f)) * 1.8f * unit;
            int mx = cx + (int)((SparkDx[i] * unit) + drift);
            int my = cy + (int)((SparkDy[i] * unit) + rise);
            float pulse = reducedMotion ? 1f : 0.65f + (0.35f * MathF.Sin((t * 2.2f) + (i * 1.7f)));
            Shapes.FillCircle(canvas, mx, my, Math.Max(1, (int)(1.15f * unit)),
                Blend.WithAlpha(0xFFFFD275u, ByteAlpha((0.35f + (0.40f * g)) * Clamp01(pulse))));
        }
    }

    private static void DrawRain(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        float particles,
        bool reducedMotion,
        long timeMs,
        Rect stackPx,
        Rect logoPx,
        Rect hintsPx,
        Rect mascotDest)
    {
        int rainBottom = Y(h, 0.900f);
        int rainRange = Math.Max(1, rainBottom);
        float fall = reducedMotion ? 0f : ((((timeMs % 4000) + 4000) % 4000) / 4000f) * (0.25f * h);
        for (int i = 0; i < 90; i++)
        {
            float nx = Grain.Noise01(i, 51, 0xACEu);
            float ny = Grain.Noise01(i, 52, 0xACEu);
            int rx = X(w, 0.005f + (nx * 0.990f));
            int ry = (int)(((ny * rainRange) + fall) % rainRange);
            if (stackPx.Contains(rx, ry) || logoPx.Contains(rx, ry) || hintsPx.Contains(rx, ry) || mascotDest.Contains(rx, ry))
            {
                continue;
            }

            int len = Math.Max(2, (int)(((5f + (nx * 9f)) / 412f) * h));
            int ex = rx - (int)(len * 0.28f);
            int ey = ry + len;
            if (stackPx.Contains(ex, ey) || logoPx.Contains(ex, ey) || hintsPx.Contains(ex, ey) || mascotDest.Contains(ex, ey))
            {
                continue;
            }

            uint rc = nx > 0.66f ? 0xFFA9CFD0u : nx > 0.33f ? pal.RopeParchment : pal.LanternGlass;
            float alpha = (0.05f + (ny * 0.11f)) * particles;
            Shapes.StrokeLine(canvas, new ShapePoint(rx, ry), new ShapePoint(ex, ey),
                Blend.WithAlpha(rc, ByteAlpha(alpha)), Math.Max(1f, w / 620f));
        }
    }

    private static void GradeMascot(Canvas canvas, Rect dest, Rect keepOut, MascotLayer mascot)
    {
        int srcW = mascot.Width;
        int srcH = mascot.Height;
        if (srcW <= 0 || srcH <= 0)
        {
            return;
        }

        ReadOnlySpan<uint> source = mascot.LastPixels;
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        int canvasH = canvas.Height;
        int startDx = Math.Max(0, -dest.X);
        int endDx = Math.Min(dest.Width, canvasW - dest.X);
        int startDy = Math.Max(0, -dest.Y);
        int endDy = Math.Min(dest.Height, canvasH - dest.Y);
        if (startDx >= endDx || startDy >= endDy)
        {
            return;
        }

        bool hasKeepOut = keepOut.Width > 0 && keepOut.Height > 0;
        int destWidth = dest.Width;
        for (int dy = startDy; dy < endDy; dy++)
        {
            int canvasY = dest.Y + dy;
            int sy = (dy * srcH) / dest.Height;
            int row = sy * srcW;
            int destRow = canvasY * canvasW;
            bool keepRow = hasKeepOut && canvasY >= keepOut.Y && canvasY < keepOut.Bottom;
            int sx = (startDx * srcW) / destWidth;
            int acc = (startDx * srcW) - (sx * destWidth);
            for (int dx = startDx; dx < endDx; dx++)
            {
                int canvasX = dest.X + dx;
                uint sourcePixel = source[row + sx];
                acc += srcW;
                while (acc >= destWidth)
                {
                    acc -= destWidth;
                    sx++;
                }

                if ((sourcePixel >> 24) == 0u)
                {
                    continue;
                }

                if (keepRow && canvasX >= keepOut.X && canvasX < keepOut.Right)
                {
                    continue;
                }

                int index = destRow + canvasX;
                uint pixel = pixels[index];
                uint alpha = pixel >> 24;
                if (alpha == 0u)
                {
                    continue;
                }

                int r = Blend.RedOf(pixel);
                int g = Blend.GreenOf(pixel);
                int b = Blend.BlueOf(pixel);
                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                int lum = ((r * 30) + (g * 59) + (b * 11)) / 100;
                int nr;
                int ng;
                int nb;
                if (lum >= 120 && (max - min) <= 48)
                {
                    // Map the white rim and pale fur to warm lantern amber.
                    nr = Math.Min(255, (lum * 106) / 100);
                    ng = Math.Min(255, (lum * 80) / 100);
                    nb = Math.Min(255, (lum * 48) / 100);
                }
                else if (lum <= 60)
                {
                    nr = (r * 88) / 100;
                    ng = (g * 94) / 100;
                    nb = Math.Min(255, ((b * 108) / 100) + 4);
                }
                else
                {
                    nr = Math.Min(255, r + 3);
                    ng = Math.Min(255, (g * 93) / 100);
                    nb = Math.Min(255, (b * 84) / 100);
                }

                pixels[index] = (alpha << 24) | ((uint)nr << 16) | ((uint)ng << 8) | (uint)nb;
            }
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

    private static void FillCelEllipse(Canvas canvas, int cx, int cy, int rx, int ry, uint color)
    {
        if (rx <= 0 || ry <= 0)
        {
            return;
        }

        Span<ShapePoint> pts = stackalloc ShapePoint[24];
        for (int i = 0; i < 24; i++)
        {
            float a = (i / 24f) * MathF.Tau;
            pts[i] = new ShapePoint(cx + (MathF.Cos(a) * rx), cy + (MathF.Sin(a) * ry));
        }

        Shapes.FillPolygon(canvas, pts, color);
    }

    private static float PierLeft(float yFraction) =>
        0.650f - (0.025f * ((yFraction - 0.632f) / 0.368f));

    private static float HalfWidthAt(int y, int topY, int baseY, float halfTop, float halfBase)
    {
        if (baseY <= topY)
        {
            return halfTop;
        }

        float u = Math.Clamp((y - topY) / (float)(baseY - topY), 0f, 1f);
        return halfTop + ((halfBase - halfTop) * u);
    }

    private static byte ByteAlpha(float value) => (byte)Math.Clamp(value * 255f, 0f, 255f);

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
