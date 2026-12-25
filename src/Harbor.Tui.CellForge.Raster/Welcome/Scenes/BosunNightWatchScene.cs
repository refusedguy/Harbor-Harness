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
/// Chunky pixel-art night harbor: Bosun-Cat keeps watch as a large clean hero on
/// a simple wooden pier in the right foreground under a hanging amber lantern,
/// while the left opens onto moonlit sea, cloud banks and a far lighthouse.
/// The background is painted on a coarse pixel grid with hard cel bands, ink
/// contours and chunky ordered-dither seams to match the approved mascot.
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

    private readonly MascotLayer _mascot = new();
    private Canvas? _gridScratch;

    private const uint Ink = 0xFF030A14u;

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
        int block = PixelBlockSize(w, h);
        int gw = Math.Max(1, (w + block - 1) / block);
        int gh = Math.Max(1, (h + block - 1) / block);
        int swayG = (int)MathF.Round(LanternSway(frame) * gw);
        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);
        Rect hintsPx = CellToPixel(HintsCellRect, w, h);
        Rect mascotDest = GetMascotPixelRect(w, h, BosunBob(frame) * mascotI);
        Rect stackG = ToGridRect(stackPx, block);
        Rect logoG = ToGridRect(logoPx, block);
        Rect hintsG = ToGridRect(hintsPx, block);
        Rect mascotG = ToGridRect(mascotDest, block);

        Canvas g = EnsureGrid(gw, gh);
        g.Clear(0);
        int horizonY = Y(gh, 0.555f);
        int moonCx = X(gw, 0.195f);
        int moonCy = Y(gh, 0.255f);
        int moonR = Math.Max(3, (int)(0.052f * gw));
        int lhX = X(gw, 0.295f);
        int bandRows = Math.Max(1, gh / 80);

        DrawSky(g, pal, gw, gh, horizonY, bandRows);
        DrawStars(g, pal, gw, gh, moonCx, moonCy, moonR, particles, t, frame.ReducedMotion);
        DrawMist(g, pal, gw, gh, t, frame.ReducedMotion);

        // Cloud banks ride the same pixel grid with quantized cell drift.
        int cloudH = Math.Max(5, (int)(0.070f * gh));
        int driftA = QuantizedDrift(t, 0.14f, 0f, gw, 0.012f, frame.ReducedMotion);
        int driftB = QuantizedDrift(t, 0.11f, 1.7f, gw, 0.009f, frame.ReducedMotion);
        int driftC = QuantizedDrift(t, 0.09f, 3.1f, gw, 0.007f, frame.ReducedMotion);
        DrawCloudBank(g, pal, X(gw, 0.515f) + driftB, Y(gh, 0.100f), X(gw, 0.220f), Math.Max(4, (int)(0.044f * gh)), true, 23);
        DrawCloudBank(g, pal, X(gw, 0.135f) + driftC, Y(gh, 0.438f), X(gw, 0.250f), Math.Max(4, (int)(0.048f * gh)), true, 37);
        DrawCloudBank(g, pal, X(gw, 0.720f) + driftA, Y(gh, 0.140f), X(gw, 0.410f), cloudH, false, 11);

        DrawMoon(g, pal, moonCx, moonCy, moonR, light);
        DrawSea(g, pal, gw, gh, horizonY, bandRows);

        DrawWaterMarks(g, pal, gw, gh, waterI, shimmer, waterPhase, t, frame.ReducedMotion,
            light, lighthouseGlow, horizonY, moonCx, lhX, stackG, hintsG);
        DrawLighthouse(g, pal, gw, gh, light, lighthouseGlow, beamScale);
        DrawPier(g, pal, gw, gh, light, lanternGlow, waterI, t, frame.ReducedMotion, swayG, stackG);
        DrawPostAndLantern(g, pal, gw, gh, Clamp01(lanternGlow * (0.35f + (0.65f * light))), swayG);

        DrawCelPocket(g, stackG, pal.StackCalm, 195);
        DrawCelPocket(g, logoG, pal.StackCalm, 135);

        if (mascotI > 0f)
        {
            int shadowCx = (mascotDest.X + (int)(mascotDest.Width * 0.52f)) / block;
            int shadowCy = (mascotDest.Bottom - Math.Max(1, (int)(0.012f * h))) / block;
            int shadowRx = Math.Max(3, (int)(0.085f * gw));
            int shadowRy = Math.Max(2, (int)(0.022f * gh));
            FillCelEllipse(g, shadowCx, shadowCy, shadowRx, shadowRy, Blend.WithAlpha(0xFF020A0Fu, 150));
        }

        if (particles > 0f)
        {
            DrawRain(g, pal, gw, gh, particles, frame.ReducedMotion, frame.TimeMs, stackG, logoG, hintsG, mascotG);
        }

        UpscaleGrid(g, canvas, block);

        // Bosun-Cat sprite is rendered at full canvas resolution, untouched.
        if (mascotI > 0f)
        {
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
    }

    private static int PixelBlockSize(int w, int h) =>
        Math.Max(2, Math.Min(w / 300, h / 160));

    private Canvas EnsureGrid(int gw, int gh)
    {
        if (_gridScratch is null)
        {
            _gridScratch = new Canvas(gw, gh);
        }
        else if (_gridScratch.Width != gw || _gridScratch.Height != gh)
        {
            _gridScratch.Resize(gw, gh);
        }

        return _gridScratch;
    }

    private static Rect ToGridRect(Rect pixel, int block)
    {
        int x0 = pixel.X / block;
        int y0 = pixel.Y / block;
        int x1 = (pixel.X + pixel.Width + block - 1) / block;
        int y1 = (pixel.Y + pixel.Height + block - 1) / block;
        return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    private static int QuantizedDrift(float t, float speed, float phase, int w, float fraction, bool reducedMotion)
    {
        if (reducedMotion)
        {
            return 0;
        }

        return (int)MathF.Round(MathF.Sin((t * speed) + phase) * w * fraction);
    }

    private static void UpscaleGrid(Canvas grid, Canvas target, int block)
    {
        int w = target.Width;
        int h = target.Height;
        int gw = grid.Width;
        int gh = grid.Height;
        ReadOnlySpan<uint> src = grid.Pixels;
        Span<uint> dst = target.Pixels;
        for (int gy = 0; gy < gh; gy++)
        {
            int y0 = gy * block;
            if (y0 >= h)
            {
                break;
            }

            int y1 = Math.Min(h, y0 + block);
            int srcRow = gy * gw;
            Span<uint> row = dst.Slice(y0 * w, w);
            for (int gx = 0; gx < gw; gx++)
            {
                int x0 = gx * block;
                if (x0 >= w)
                {
                    break;
                }

                int x1 = Math.Min(w, x0 + block);
                row.Slice(x0, x1 - x0).Fill(src[srcRow + gx]);
            }

            for (int y = y0 + 1; y < y1; y++)
            {
                row.CopyTo(dst.Slice(y * w, w));
            }
        }
    }

    private static void FillBand(Canvas canvas, int x, int width, int y0, int y1, uint color)
    {
        if (y1 > y0 && width > 0)
        {
            Shapes.FillRect(canvas, new Rect(x, y0, width, y1 - y0), color);
        }
    }

    private static void DrawSky(Canvas canvas, BosunNightWatchPalette pal, int w, int h, int horizonY, int bandRows)
    {
        int bandA = Y(h, 0.130f);
        int bandB = Y(h, 0.270f);
        int bandC = Y(h, 0.400f);
        int hazeH = Math.Max(2, (int)(0.110f * h));
        int hazeTop = Math.Max(bandC + 1, horizonY - hazeH);
        uint sky1 = Blend.Lerp(pal.SkyTop, pal.SkyHorizon, 0.28f);
        uint sky2 = Blend.Lerp(pal.SkyTop, pal.SkyHorizon, 0.54f);
        uint sky3 = Blend.Lerp(pal.SkyTop, pal.SkyHorizon, 0.78f);
        uint haze = Blend.Lerp(pal.SkyHorizon, 0xFF58A8A2u, 0.42f);
        FillBand(canvas, 0, w, 0, Math.Max(1, bandA), pal.SkyTop);
        FillBand(canvas, 0, w, bandA, Math.Max(bandA + 1, bandB), sky1);
        FillBand(canvas, 0, w, bandB, Math.Max(bandB + 1, bandC), sky2);
        FillBand(canvas, 0, w, bandC, Math.Max(bandC + 1, hazeTop), sky3);
        FillBand(canvas, 0, w, hazeTop, horizonY, haze);
        int half = Math.Max(0, bandRows / 2);
        DrawDitherBand(canvas, 0, w, Math.Max(0, bandA - half), bandRows, pal.SkyTop, sky1);
        DrawDitherBand(canvas, 0, w, Math.Max(0, bandB - half), bandRows, sky1, sky2);
        DrawDitherBand(canvas, 0, w, Math.Max(0, bandC - half), bandRows, sky2, sky3);
        DrawDitherBand(canvas, 0, w, Math.Max(0, hazeTop - half), bandRows, sky3, haze);
    }

    private static void DrawStars(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        int moonCx,
        int moonCy,
        int moonR,
        float particles,
        float t,
        bool reducedMotion)
    {
        if (particles <= 0f)
        {
            return;
        }

        int stepX = Math.Max(4, w / 90);
        int stepY = Math.Max(3, h / 52);
        int clearR = moonR + Math.Max(3, moonR / 2);
        int skyLimit = Y(h, 0.470f);
        for (int gy = stepY / 2; gy < skyLimit; gy += stepY)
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

                int twinkle = reducedMotion
                    ? 2
                    : (int)MathF.Round(1f + MathF.Sin((t * 1.8f) + (n * 42f)));
                float alpha = (0.45f + (0.35f * ((n - 0.92f) / 0.08f))) * particles;
                float twinkleAlpha = twinkle switch { 0 => 0.55f, 1 => 0.80f, _ => 1f };
                byte a = ByteAlpha(Clamp01(alpha * twinkleAlpha));
                if (a == 0)
                {
                    continue;
                }

                uint color = n > 0.975f
                    ? pal.Moon
                    : n > 0.945f
                        ? pal.WaterSpark
                        : Blend.Lerp(pal.WaterMark, pal.WaterSpark, 0.5f);
                uint plot = Blend.WithAlpha(color, a);
                if (n > 0.985f)
                {
                    Shapes.FillRect(canvas, new Rect(gx, gy, 1, 1), plot);
                    Shapes.FillRect(canvas, new Rect(gx - 1, gy, 3, 1), plot);
                    Shapes.FillRect(canvas, new Rect(gx, gy - 1, 1, 3), plot);
                }
                else
                {
                    Shapes.FillRect(canvas, new Rect(gx, gy, n > 0.975f ? 2 : 1, 1), plot);
                }
            }
        }
    }

    private static void DrawMist(Canvas canvas, BosunNightWatchPalette pal, int w, int h, float t, bool reducedMotion)
    {
        int mistY = Math.Clamp(Y(h, 0.455f), 0, Math.Max(0, Y(h, 0.555f) - 1));
        int shift = reducedMotion ? 0 : (int)MathF.Round(MathF.Sin(t * 0.17f) * w * 0.020f);
        uint mistColor = Blend.Lerp(pal.SkyHorizon, pal.WaterSpark, 0.34f);
        int gx = 0;
        int segment = 0;
        while (gx < w)
        {
            int len = 4 + (int)(Grain.Noise01(segment, 3, 0x3A17u) * 9f);
            if (len < 2)
            {
                len = 2;
            }

            float n = Grain.Noise01(segment, 9, 0x7E1Du);
            if (n > 0.42f)
            {
                int sx = ((gx + shift) % Math.Max(1, w) + w) % w;
                int drawW = Math.Min(len, w - sx);
                Shapes.FillRect(canvas, new Rect(sx, mistY, drawW, 1), Blend.WithAlpha(mistColor, (byte)(n > 0.72f ? 86 : 54)));
                if (n > 0.80f && mistY + 1 < Y(h, 0.555f) && sx + (drawW / 2) < w)
                {
                    Shapes.FillRect(canvas, new Rect(sx + (drawW / 2), mistY + 1, Math.Max(1, drawW / 2), 1),
                        Blend.WithAlpha(mistColor, 42));
                }
            }

            gx += len + 2;
            segment++;
        }
    }

    private static void DrawCloudBank(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int cx,
        int cy,
        int width,
        int height,
        bool back,
        int seed)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        int w = canvas.Width;
        int left = cx - (width / 2);
        int right = left + width;
        int baseH = Math.Max(3, height / 2);
        int baseBottom = cy + (height / 2);
        int baseTop = baseBottom - baseH;
        int puffs = Math.Max(4, width / Math.Max(4, (height * 3) / 4));
        puffs = Math.Min(puffs, 18);
        uint body = back
            ? Blend.Lerp(pal.CloudBand, pal.SkyHorizon, 0.44f)
            : Blend.Lerp(pal.CloudBand, pal.SkyHorizon, 0.16f);
        uint shade = back
            ? Blend.Lerp(pal.CloudBand, pal.SkyTop, 0.72f)
            : Blend.Lerp(pal.CloudBand, pal.SkyTop, 0.52f);
        uint rim = Blend.Lerp(body, pal.WaterSpark, back ? 0.35f : 0.58f);
        uint glint = Blend.Lerp(pal.WaterSpark, pal.Moon, 0.35f);

        for (int pass = 0; pass < 3; pass++)
        {
            for (int i = 0; i < puffs; i++)
            {
                float u = puffs <= 1 ? 0.5f : i / (float)(puffs - 1);
                float bulge = 1f - MathF.Abs((u - 0.5f) * 2f);
                float jitter = Grain.Noise01(i, seed, 0xC10Du) - 0.5f;
                int px = left + (int)(u * Math.Max(1, width - 1));
                int py = baseTop + (((i & 1) == 0) ? 0 : 1);
                int maxR = Math.Max(2, (baseH - 1) - (py - baseTop));
                int r = Math.Clamp((int)(height * (0.30f + (0.16f * bulge) + (0.08f * jitter))), 2, maxR);
                if (pass == 0)
                {
                    Shapes.FillCircle(canvas, px, py, r + 1, Ink);
                }
                else if (pass == 1)
                {
                    Shapes.FillCircle(canvas, px, py, r, body);
                }
                else
                {
                    int shadeR = Math.Max(1, r - 2);
                    Shapes.FillCircle(canvas, px, py + 1, shadeR, shade);
                    int seamY = py - r + 2;
                    int dy = py - seamY;
                    int inner = (int)MathF.Sqrt(Math.Max(0, (r * r) - (dy * dy)));
                    int x0 = Math.Max(left, px - inner + 1);
                    int x1 = Math.Min(right - 1, px + inner - 1);
                    for (int sx = x0; sx <= x1; sx++)
                    {
                        if (Dither.Bayer4(sx, seamY) < 5)
                        {
                            Shapes.FillRect(canvas, new Rect(sx, seamY, 1, 1), shade);
                        }
                    }

                    int hr = Math.Max(1, r / 3);
                    int hx = px - (r / 5);
                    int hy = py - Math.Max(1, r / 2);
                    Shapes.FillCircle(canvas, hx, hy, hr, rim);
                    int dashW = Math.Max(2, Math.Min(5, (r / 2) + 1));
                    int dashY = py - r + 2;
                    Shapes.FillRect(canvas, new Rect(px - (dashW / 2), dashY, dashW, 1), back ? rim : glint);
                }
            }

            if (pass == 0)
            {
                Shapes.FillRect(canvas, new Rect(left - 1, baseTop, width + 2, baseH + 1), Ink);
            }
            else if (pass == 1)
            {
                Shapes.FillRect(canvas, new Rect(left, baseTop, width, baseH), body);
            }
            else
            {
                int shadeTop = baseTop + Math.Max(1, baseH / 2);
                Shapes.FillRect(canvas, new Rect(left, shadeTop, width, Math.Max(1, baseBottom - shadeTop)), shade);
                for (int sx = Math.Max(0, left + 1); sx < Math.Min(w - 1, right - 1); sx++)
                {
                    if (Dither.Bayer4(sx, shadeTop - 1) < 5)
                    {
                        Shapes.FillRect(canvas, new Rect(sx, shadeTop - 1, 1, 1), shade);
                    }
                }
            }
        }
    }

    private static void DrawMoon(Canvas canvas, BosunNightWatchPalette pal, int cx, int cy, int r, float light)
    {
        uint glowColor = Blend.Lerp(pal.SkyHorizon, pal.WaterSpark, 0.42f);
        int level = (int)MathF.Round(Clamp01(light) * 3f);
        byte glowAlpha = level switch { 0 => 45, 1 => 72, _ => 98 };
        DrawDitherHalo(canvas, cx, cy, r + 1, r + Math.Max(4, r / 2), glowColor, glowAlpha, 9, 3);
        Shapes.FillCircle(canvas, cx, cy, r + 1, Ink);
        Shapes.FillCircle(canvas, cx, cy, r, pal.MoonShade);
        int innerR = Math.Max(1, r - 1);
        Shapes.FillCircle(canvas, cx - 1, cy - 1, innerR, pal.Moon);

        uint mare = Blend.Lerp(pal.Moon, pal.MoonShade, 0.58f);
        int mw1 = Math.Max(2, r / 4);
        int mh1 = Math.Max(1, r / 6);
        int m1x = cx + (r / 3);
        int m1y = cy - (r / 4);
        Shapes.FillRect(canvas, new Rect(m1x, m1y, mw1, mh1), mare);
        Shapes.FillRect(canvas, new Rect(m1x - 1, m1y + mh1, Math.Max(2, r / 5), 1), mare);
        int m2x = cx - (r / 3);
        int m2y = cy + (r / 4);
        Shapes.FillRect(canvas, new Rect(m2x, m2y, Math.Max(2, r / 5), Math.Max(1, r / 7)), mare);
        Shapes.FillRect(canvas, new Rect(m2x + 1, m2y - 1, Math.Max(1, r / 7), 1), mare);
        Shapes.FillRect(canvas, new Rect(cx + (r / 8), cy + (r / 3), 2, 1), mare);

        uint hi = 0xFFFFF6D8u;
        int dashW1 = Math.Max(2, r / 4);
        int dashW2 = Math.Max(2, r / 5);
        Shapes.FillRect(canvas, new Rect(cx - ((r * 55) / 100), cy - ((r * 62) / 100), dashW1, 1), hi);
        Shapes.FillRect(canvas, new Rect(cx - ((r * 78) / 100), cy - ((r * 28) / 100), 1, Math.Max(2, r / 5)), hi);
        Shapes.FillRect(canvas, new Rect(cx - ((r * 20) / 100), cy - ((r * 82) / 100), dashW2, 1), hi);
    }

    private static void DrawSea(Canvas canvas, BosunNightWatchPalette pal, int w, int h, int horizonY, int bandRows)
    {
        int seaBandA = Y(h, 0.650f);
        int seaBandB = Y(h, 0.755f);
        int seaBandC = Y(h, 0.870f);
        uint seaUpper = Blend.Lerp(pal.SeaTop, pal.SeaDeep, 0.34f);
        uint seaMid = Blend.Lerp(pal.SeaTop, pal.SeaDeep, 0.62f);
        uint seaLow = Blend.Lerp(pal.SeaTop, pal.SeaDeep, 0.82f);
        FillBand(canvas, 0, w, horizonY, Math.Max(horizonY + 1, seaBandA), pal.SeaTop);
        FillBand(canvas, 0, w, seaBandA, Math.Max(seaBandA + 1, seaBandB), seaUpper);
        FillBand(canvas, 0, w, seaBandB, Math.Max(seaBandB + 1, seaBandC), seaMid);
        FillBand(canvas, 0, w, seaBandC, h, seaLow);
        int half = Math.Max(0, bandRows / 2);
        DrawDitherBand(canvas, 0, w, Math.Max(horizonY, seaBandA - half), bandRows, pal.SeaTop, seaUpper);
        DrawDitherBand(canvas, 0, w, Math.Max(horizonY, seaBandB - half), bandRows, seaUpper, seaMid);
        DrawDitherBand(canvas, 0, w, Math.Max(horizonY, seaBandC - half), bandRows, seaMid, seaLow);
        Shapes.FillRect(canvas, new Rect(0, Math.Max(0, horizonY - 1), w, 1), Ink);
        Shapes.FillRect(canvas, new Rect(0, horizonY, w, 1), Blend.Lerp(pal.SeaTop, pal.WaterSpark, 0.45f));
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

    private static void DrawDitherHalo(
        Canvas canvas,
        int cx,
        int cy,
        int innerR,
        int outerR,
        uint color,
        byte alpha,
        int innerThreshold,
        int outerThreshold)
    {
        if (alpha == 0 || outerR <= 0)
        {
            return;
        }

        uint plot = Blend.WithAlpha(color, alpha);
        if ((plot >> 24) == 0u)
        {
            return;
        }

        int w = canvas.Width;
        int h = canvas.Height;
        int x0 = Math.Max(0, cx - outerR);
        int x1 = Math.Min(w - 1, cx + outerR);
        int y0 = Math.Max(0, cy - outerR);
        int y1 = Math.Min(h - 1, cy + outerR);
        long inner2 = (long)Math.Max(0, innerR) * Math.Max(0, innerR);
        long outer2 = (long)outerR * outerR;
        bool opaque = (plot >> 24) == 0xFFu;
        Span<uint> pixels = canvas.Pixels;
        for (int y = y0; y <= y1; y++)
        {
            int dy = y - cy;
            int row = y * w;
            for (int x = x0; x <= x1; x++)
            {
                int dx = x - cx;
                long d2 = ((long)dx * dx) + ((long)dy * dy);
                if (d2 > outer2)
                {
                    continue;
                }

                int threshold = d2 <= inner2 ? innerThreshold : outerThreshold;
                if (Dither.Bayer4(x, y) >= threshold)
                {
                    continue;
                }

                int index = row + x;
                pixels[index] = opaque ? plot : Blend.Over(pixels[index], plot);
            }
        }
    }

    private static int WaveY(float u, int baseY, int amp, float move, int k)
    {
        int primary = (int)MathF.Round(MathF.Sin((u * 6.0f) + move + (k * 1.35f)) * amp);
        int fine = (int)MathF.Round(MathF.Sin((u * 15.0f) + (k * 0.8f)) * Math.Max(1f, amp * 0.35f));
        return baseY + primary + fine;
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
        Rect stackG,
        Rect hintsG)
    {
        float shimmerQ = MathF.Round(shimmer * 4f) / 4f;
        float phase = reducedMotion || waterI <= 0f ? 0f : MathF.Floor(waterPhase * 12f) / 12f;
        float move = phase * MathF.Tau;
        float waterBase = 0.45f + (0.55f * waterI);
        int reflectTop = horizonY + Math.Max(2, h / 120);
        int leftX = X(w, 0.010f);
        int rightX = X(w, 0.620f);
        int segCount = Math.Max(6, (rightX - leftX) / Math.Max(3, w / 42));
        byte troughBaseAlpha = ByteAlpha((0.26f + (0.18f * waterI * shimmerQ)) * waterBase);
        byte crestInkAlpha = ByteAlpha(0.55f + (0.30f * waterI));
        byte crestAlpha = ByteAlpha(Math.Clamp((0.30f + (0.42f * waterI * shimmerQ)) * waterBase, 0.15f, 0.95f));

        for (int k = 0; k < 4; k++)
        {
            int baseY = Y(h, 0.570f + (k * 0.105f));
            int bandH = Math.Max(2, (int)(h * (0.018f + (k * 0.006f))));
            int amp = Math.Max(1, (int)MathF.Round(h * (0.010f + (k * 0.003f))));
            uint troughColor = Blend.WithAlpha(Ink, (byte)(troughBaseAlpha * (k == 0 ? 0.72f : 1f)));
            uint crestInk = Blend.WithAlpha(Ink, crestInkAlpha);
            uint crestBase = k == 0 ? pal.WaterSpark : Blend.Lerp(pal.WaterMark, pal.WaterSpark, 0.55f);
            uint crestColor = Blend.WithAlpha(crestBase, crestAlpha);
            for (int s = 0; s < segCount; s++)
            {
                float u = (s + 0.5f) / segCount;
                int x0 = leftX + ((rightX - leftX) * s / segCount);
                int x1 = leftX + ((rightX - leftX) * (s + 1) / segCount);
                int xw = x1 - x0;
                if (xw <= 0)
                {
                    continue;
                }

                int cy = Math.Max(horizonY + 2, WaveY(u, baseY, amp, move, k));
                FillBand(canvas, x0, xw, cy + 2, cy + 2 + bandH, troughColor);
                Shapes.FillRect(canvas, new Rect(x0, cy + 1, xw, 1), crestInk);
                Shapes.FillRect(canvas, new Rect(x0, cy, xw, 1), crestColor);
            }

            byte foamAlpha = ByteAlpha(Math.Clamp((0.40f + (0.45f * waterI * shimmerQ)) * waterBase, 0f, 0.95f));
            uint foamColor = Blend.WithAlpha(pal.WaterSpark, foamAlpha);
            for (int f = 0; f < 4; f++)
            {
                float fu = 0.12f + (f * 0.22f) + (k * 0.05f);
                int fx = leftX + (int)((rightX - leftX) * fu);
                int fy = Math.Max(horizonY + 2, WaveY(fu, baseY, amp, move, k) - 1);
                int dashW = Math.Max(2, (int)(w * (0.012f + (f * 0.004f))));
                if (fx + dashW > rightX)
                {
                    dashW = rightX - fx;
                }

                if (dashW > 0)
                {
                    Shapes.FillRect(canvas, new Rect(fx, fy, dashW, 1), foamColor);
                }
            }
        }

        // Moon path as hard stepped dashes widening toward the foreground.
        int pathDrift = reducedMotion || waterI <= 0f ? 0 : 1;
        for (int i = 0; i < 18; i++)
        {
            float u = i / 17f;
            int yy = reflectTop + (int)(u * Math.Max(1, h - reflectTop - 2));
            float nj = Grain.Noise01(i, 7, 0xA11CEu);
            int segW = Math.Max(2, (int)((0.012f + (u * 0.056f)) * w));
            int jitter = (int)((nj - 0.5f) * 0.040f * w);
            int drift = pathDrift == 0 ? 0 : (int)MathF.Round(MathF.Sin((t * 1.3f) + (i * 0.7f)) * 0.006f * w);
            int cxp = moonCx + jitter + drift;
            if (cxp < 0 || cxp >= w || stackG.Contains(cxp, yy) || hintsG.Contains(cxp, yy))
            {
                continue;
            }

            float fade = (0.62f - (u * 0.34f)) * waterBase * (0.74f + (0.26f * shimmerQ));
            uint pc = nj > 0.60f ? pal.Moon : nj > 0.30f ? pal.WaterSpark : pal.WaterMark;
            int x0 = cxp - (segW / 2);
            Shapes.FillRect(canvas, new Rect(x0, yy + 1, segW, 1), Blend.WithAlpha(Ink, ByteAlpha(fade * 0.55f)));
            Shapes.FillRect(canvas, new Rect(x0 + 1, yy, Math.Max(2, segW - 2), 1), Blend.WithAlpha(pc, ByteAlpha(fade)));
        }

        // Amber lighthouse reflection in short chunky dashes.
        for (int i = 0; i < 12; i++)
        {
            float u = i / 11f;
            int yy = reflectTop + (int)(u * Math.Max(1, h - reflectTop - 2) * 0.72f);
            float nj = Grain.Noise01(i, 21, 0x117u);
            int segW = Math.Max(2, (int)((0.012f + (u * 0.036f)) * w));
            int drift = pathDrift == 0 ? 0 : (int)MathF.Round(MathF.Sin((t * 1.1f) + i) * 0.003f * w);
            int cxp = lhX + (int)((nj - 0.5f) * 0.024f * w) + drift;
            if (cxp < 0 || cxp >= w || stackG.Contains(cxp, yy))
            {
                continue;
            }

            float fade = (0.46f - (u * 0.30f)) * waterBase * (0.35f + (0.65f * light * lighthouseGlow));
            int dashW = Math.Max(2, segW - ((i & 1) * 2));
            Shapes.FillRect(canvas, new Rect(cxp - (dashW / 2), yy, dashW, 1),
                Blend.WithAlpha(pal.LighthouseLamp, ByteAlpha(fade)));
            if (Dither.Bayer4(i, yy) < 8)
            {
                Shapes.FillRect(canvas, new Rect(cxp - (dashW / 2) - 1, yy + 1, Math.Max(1, dashW / 3), 1),
                    Blend.WithAlpha(pal.LanternCore, ByteAlpha(fade * 0.5f)));
            }
        }

        // Sparse cool glints on the open sea, alternating hard twinkle levels.
        int stepX = Math.Max(4, w / 72);
        int stepY = Math.Max(3, h / 56);
        int topY = horizonY + Math.Max(2, h / 90);
        for (int gy = topY; gy < h; gy += stepY)
        {
            for (int gx = stepX / 2; gx < w; gx += stepX)
            {
                if (stackG.Contains(gx, gy) || hintsG.Contains(gx, gy))
                {
                    continue;
                }

                float n = Grain.Noise01(gx, gy, 0x5EAu);
                if (n < 0.90f)
                {
                    continue;
                }

                int shimLevel = reducedMotion
                    ? 3
                    : (int)MathF.Round((0.70f + (0.30f * MathF.Sin((t * 1.6f) + (n * 33f)))) * 3f);
                float shim = 0.55f + (0.15f * shimLevel);
                float alpha = (0.16f + (0.30f * ((n - 0.90f) / 0.10f))) * waterBase * shimmerQ * shim;
                int len = Math.Max(2, (int)(((12f + (n * 42f)) / 747f) * w));
                uint color = n > 0.965f ? pal.WaterSpark : pal.WaterMark;
                byte ga = ByteAlpha(alpha);
                if (ga == 0)
                {
                    continue;
                }

                uint glintColor = Blend.WithAlpha(color, ga);
                Shapes.FillRect(canvas, new Rect(gx, gy, len, 1), glintColor);
                if (Dither.Bayer4(gx, gy) < 6)
                {
                    Shapes.FillRect(canvas, new Rect(gx, gy, Math.Max(1, len / 3), 1),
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
        int halfBase = Math.Max(3, (int)(0.0135f * w));
        int halfTop = Math.Max(2, (int)(0.0075f * w));
        float power = 0.35f + (0.65f * Clamp01(light) * Clamp01(lighthouseGlow));
        float powerQ = MathF.Round(power * 4f) / 4f;
        float lhGlowQ = MathF.Round(Clamp01(lighthouseGlow) * 4f) / 4f;
        byte haloAlpha = ByteAlpha(Math.Clamp((0.22f + (0.20f * powerQ)), 0f, 0.75f));

        DrawDitherHalo(canvas, lhX, lhLampY, 2, Math.Max(5, (int)(0.032f * w)), pal.LighthouseLamp, haloAlpha, 9, 3);

        int beamFarX = Math.Max(0, lhX - (int)(0.205f * beamScale * w));
        Span<ShapePoint> beamPts = stackalloc ShapePoint[4];
        beamPts[0] = new ShapePoint(lhX, lhLampY - (h * 0.008f));
        beamPts[1] = new ShapePoint(beamFarX, lhLampY - (h * 0.095f));
        beamPts[2] = new ShapePoint(beamFarX, lhLampY + (h * 0.050f));
        beamPts[3] = new ShapePoint(lhX, lhLampY + (h * 0.010f));
        Shapes.FillPolygon(canvas, beamPts, Blend.WithAlpha(0xFFFFD98Au,
            ByteAlpha((0.14f + (0.16f * Clamp01(light))) * powerQ)));
        beamPts[1] = new ShapePoint(beamFarX, lhLampY - (h * 0.050f));
        beamPts[2] = new ShapePoint(beamFarX, lhLampY + (h * 0.028f));
        Shapes.FillPolygon(canvas, beamPts, Blend.WithAlpha(0xFFFFE6A8u,
            ByteAlpha((0.22f + (0.22f * Clamp01(light))) * powerQ)));

        // Rocky headland in flat cel tones with a dark contour.
        Span<ShapePoint> headland = stackalloc ShapePoint[8];
        headland[0] = new ShapePoint(X(w, 0.190f), Y(h, 0.568f));
        headland[1] = new ShapePoint(X(w, 0.225f), Y(h, 0.552f));
        headland[2] = new ShapePoint(X(w, 0.262f), Y(h, 0.538f));
        headland[3] = new ShapePoint(X(w, 0.305f), Y(h, 0.532f));
        headland[4] = new ShapePoint(X(w, 0.352f), Y(h, 0.539f));
        headland[5] = new ShapePoint(X(w, 0.388f), Y(h, 0.552f));
        headland[6] = new ShapePoint(X(w, 0.405f), Y(h, 0.570f));
        headland[7] = headland[0];
        uint rockBase = 0xFF07131Eu;
        uint rockLit = Blend.Lerp(rockBase, pal.SeaTop, 0.52f);
        Shapes.FillPolygon(canvas, headland[..7], rockBase);
        Span<ShapePoint> rockLitPts = stackalloc ShapePoint[4];
        rockLitPts[0] = headland[2];
        rockLitPts[1] = headland[3];
        rockLitPts[2] = new ShapePoint(X(w, 0.315f), Y(h, 0.552f));
        rockLitPts[3] = new ShapePoint(X(w, 0.262f), Y(h, 0.552f));
        Shapes.FillPolygon(canvas, rockLitPts, rockLit);
        Shapes.StrokePolyline(canvas, headland[..8], Ink, 1f);
        uint ridgeHi = Blend.Lerp(rockLit, pal.WaterSpark, 0.42f);
        Shapes.FillRect(canvas, new Rect(X(w, 0.238f), Y(h, 0.548f), Math.Max(2, w / 60), 1), ridgeHi);
        Shapes.FillRect(canvas, new Rect(X(w, 0.282f), Y(h, 0.536f), Math.Max(2, w / 70), 1), ridgeHi);
        Shapes.FillRect(canvas, new Rect(X(w, 0.335f), Y(h, 0.543f), Math.Max(2, w / 75), 1), ridgeHi);

        // Tapered tower in two cel tones plus ink contour.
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
        uint towerLitColor = Blend.Lerp(pal.LighthouseDark, 0xFF3D7581u, 0.55f);
        Shapes.FillPolygon(canvas, towerLit, towerLitColor);
        Span<ShapePoint> towerEdge = stackalloc ShapePoint[5];
        tower.CopyTo(towerEdge);
        towerEdge[4] = tower[0];
        Shapes.StrokePolyline(canvas, towerEdge, Ink, 1f);
        Shapes.StrokeLine(canvas, tower[2], tower[3], Blend.Lerp(towerLitColor, pal.WaterSpark, 0.35f), 1f);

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
            Shapes.StrokeLine(canvas, band[0], band[1], Ink, 1f);
            Shapes.StrokeLine(canvas, band[3], band[2], pal.MoonShade, 1f);
        }

        int galW = (halfTop * 2) + Math.Max(4, (int)(0.012f * w));
        int galH = Math.Max(3, (int)(0.012f * h));
        int galX = lhX - (galW / 2);
        int galY = lhTopY - (galH / 2);
        Shapes.FillRect(canvas, new Rect(galX, galY, galW, galH), Ink);
        Shapes.FillRect(canvas, new Rect(galX + 1, galY + 1, Math.Max(1, galW - 2), Math.Max(1, galH - 2)), pal.LighthouseDark);
        Shapes.FillRect(canvas, new Rect(galX + 1, galY + 1, Math.Max(1, galW - 2), 1), Blend.Lerp(pal.LighthouseCream, pal.MoonShade, 0.35f));

        int roomTop = lhTopY - Math.Max(3, (int)(0.034f * h));
        int roomH = Math.Max(4, (int)(0.032f * h));
        int roomW = Math.Max(5, (halfTop * 2) + 1);
        int roomX = lhX - (roomW / 2);
        Shapes.FillRect(canvas, new Rect(roomX, roomTop, roomW, roomH), Ink);
        Shapes.FillRect(canvas, new Rect(roomX + 1, roomTop + 1, Math.Max(1, roomW - 2), Math.Max(1, roomH - 2)),
            Blend.Lerp(0xFF0B1A22u, pal.LighthouseLamp, 0.35f + (0.35f * lhGlowQ)));
        Shapes.FillRect(canvas, new Rect(roomX + 1, roomTop + 1, Math.Max(1, roomW - 2), 1), pal.LighthouseLamp);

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
        Shapes.StrokePolyline(canvas, roofEdge, Ink, 1f);
        Shapes.StrokeLine(canvas, roof[1], roof[2], Blend.WithAlpha(0xFFD9A355u, 200), 1f);
        Shapes.FillRect(canvas, new Rect(lhX, lhRoofY - 1, 1, 1), pal.LighthouseLamp);
        int lampR = Math.Max(1, (int)(0.005f * w));
        FillPixelDiamond(canvas, lhX, lhLampY, lampR, Blend.WithAlpha(pal.LanternCore, ByteAlpha(0.85f + (0.15f * lhGlowQ))));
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
        int swayG,
        Rect stackG)
    {
        int yBack = Y(h, 0.632f);
        float litQ = MathF.Round(Clamp01(light * lanternGlow) * 4f) / 4f;
        Span<ShapePoint> deck = stackalloc ShapePoint[4];
        deck[0] = new ShapePoint(X(w, 0.650f), yBack);
        deck[1] = new ShapePoint(w, yBack);
        deck[2] = new ShapePoint(w, h);
        deck[3] = new ShapePoint(X(w, 0.625f), h);
        Shapes.FillPolygon(canvas, deck, pal.DeckDark);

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

        uint pierInk = 0xFF04090Fu;
        Shapes.StrokeLine(canvas, deck[0], deck[3], pierInk, 1f);
        Shapes.StrokeLine(canvas, deck[0], deck[1], pierInk, 1f);

        // Ink seams with short crisp lip dashes instead of long smooth lines.
        int dashStep = Math.Max(6, w / 28);
        for (int i = 1; i < PlankSeams.Length - 1; i++)
        {
            int yy = Y(h, PlankSeams[i]);
            int lx = X(w, PierLeft(PlankSeams[i]));
            Shapes.FillRect(canvas, new Rect(lx, yy, w - lx, 1), Blend.WithAlpha(0xFF05090Cu, 235));
            if (yy > yBack)
            {
                for (int x = lx + 3; x < w - 2; x += dashStep)
                {
                    int len = Grain.Noise01(x, i, 0x5EA1u) > 0.5f ? 4 : 2;
                    len = Math.Min(len, w - 1 - x);
                    if (len > 0)
                    {
                        uint lip = Blend.Lerp(pal.DeckPlank, pal.DeckLit, litQ * 0.35f);
                        Shapes.FillRect(canvas, new Rect(x, yy - 1, len, 1), Blend.WithAlpha(lip, 195));
                    }
                }
            }
        }

        // Staggered board joints.
        for (int i = 1; i < 7; i++)
        {
            float yf0 = PlankSeams[i];
            float yf1 = PlankSeams[i + 1];
            float left = PierLeft(yf0);
            float xf = left + 0.18f + (Grain.Noise01(i, 44, 0x6A17u) * 0.30f);
            int jx0 = X(w, xf);
            int jy0 = Y(h, yf0) + 1;
            int jy1 = Y(h, yf1) - 1;
            if (jy1 <= jy0)
            {
                continue;
            }

            Shapes.StrokeLine(canvas, new ShapePoint(jx0, jy0),
                new ShapePoint(jx0 - Math.Max(1, (int)(0.004f * w)), jy1),
                Blend.WithAlpha(0xFF04080Bu, 190), 1f);
        }

        // Chunky warm grain dashes concentrated around the lantern pool.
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
            float warm = (1f - Math.Clamp(MathF.Abs(xf - 0.81f) / 0.22f, 0f, 1f)) * (0.40f + (0.60f * litQ));
            uint gc = na > 0.72f
                ? Blend.WithAlpha(pal.DeckLit, ByteAlpha(0.30f + (0.50f * warm)))
                : na > 0.36f
                    ? Blend.WithAlpha(pal.DeckPlank, ByteAlpha(0.40f + (0.40f * warm)))
                    : Blend.WithAlpha(0xFF15242Bu, 160);
            int gx0 = X(w, xf);
            int gx1 = X(w, xf + len);
            int gy = Y(h, yf);
            if (gx1 > gx0)
            {
                Shapes.FillRect(canvas, new Rect(gx0, gy, gx1 - gx0, 1), gc);
            }
        }

        // Lantern pool on the wet boards: three hard cel ellipses.
        int poolCx = X(w, 0.845f) + (swayG / 2);
        int poolCy = Y(h, 0.878f);
        int poolRx = Math.Max(8, (int)(0.145f * w));
        int poolRy = Math.Max(3, (int)(0.075f * h));
        float poolA = 0.14f + (0.20f * litQ);
        FillCelEllipse(canvas, poolCx, poolCy, poolRx, poolRy, Blend.WithAlpha(pal.LanternHalo, ByteAlpha(poolA)));
        FillCelEllipse(canvas, poolCx, poolCy, (int)(poolRx * 0.66f), (int)(poolRy * 0.70f),
            Blend.WithAlpha(pal.LanternHalo, ByteAlpha(poolA * 1.45f)));
        FillCelEllipse(canvas, X(w, 0.830f) + (swayG / 3), Y(h, 0.872f),
            Math.Max(4, (int)(0.075f * w)), Math.Max(2, (int)(0.038f * h)),
            Blend.WithAlpha(0xFFFFC965u, ByteAlpha(poolA * 1.55f)));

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
                if (stackG.Contains(rx, ry))
                {
                    continue;
                }

                int pulseLevel = reducedMotion
                    ? 3
                    : (int)MathF.Round((0.70f + (0.30f * MathF.Sin((t * 1.4f) + (i * 0.9f)))) * 3f);
                int len = Math.Max(2, (int)((0.010f + (nx * 0.024f)) * w));
                float pulse = 0.45f + (0.18f * pulseLevel);
                float fade = (0.18f + (ny * 0.22f)) * waterI * (0.40f + (0.60f * litQ)) * pulse;
                uint rc = nx > 0.5f ? pal.DeckLit : pal.LanternHalo;
                Shapes.FillRect(canvas, new Rect(rx, ry, len, 1), Blend.WithAlpha(rc, ByteAlpha(fade)));
            }
        }

        int leftBackX = X(w, PierLeft(0.632f));
        int fasciaH = Math.Max(2, (int)(0.020f * h));
        Shapes.FillRect(canvas, new Rect(leftBackX, yBack, w - leftBackX, fasciaH), pal.DeckPlank);
        Shapes.FillRect(canvas, new Rect(leftBackX, yBack, w - leftBackX, 1), Blend.WithAlpha(pal.DeckLit, 200));
        Shapes.FillRect(canvas, new Rect(leftBackX, yBack + fasciaH - 1, w - leftBackX, 1), Blend.WithAlpha(0xFF05080Bu, 225));
        Shapes.StrokeLine(canvas, new ShapePoint(leftBackX, yBack), new ShapePoint(w, yBack), pierInk, 1f);
        int notchX = leftBackX + Math.Max(2, w / 50);
        int notchY = yBack + (fasciaH / 2);
        int notchW = Math.Max(2, w / 120);
        Shapes.FillRect(canvas, new Rect(notchX, notchY, notchW, 1), Blend.WithAlpha(pierInk, 220));

        int ex0 = X(w, PierLeft(0.632f));
        int ex1 = X(w, PierLeft(1f));
        uint rail = Blend.Lerp(pal.DeckWood, pal.DeckPlank, 0.55f);
        float railW = Math.Max(2f, w / 95f);
        int hx = Math.Max(1, (int)MathF.Round(0.003f * w));
        Shapes.StrokeLine(canvas, new ShapePoint(ex0, yBack), new ShapePoint(ex1, h), pierInk, railW + 2f);
        Shapes.StrokeLine(canvas, new ShapePoint(ex0, yBack), new ShapePoint(ex1, h), rail, railW);
        Shapes.StrokeLine(canvas, new ShapePoint(ex0 + hx, yBack), new ShapePoint(ex1 + hx, h),
            Blend.WithAlpha(pal.GunwaleLight, 230), 1f);
        Shapes.StrokeLine(canvas, new ShapePoint(ex0 - hx, yBack), new ShapePoint(ex1 - hx, h),
            Blend.WithAlpha(0xFF04090Du, 235), 1f);
    }

    private static void DrawPostAndLantern(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int w,
        int h,
        float glow,
        int swayG)
    {
        float unit = w / 900f;
        int baseX = X(w, 0.648f);
        int baseY = Y(h, 0.632f);
        int postTopX = X(w, 0.650f);
        int postTopY = Y(h, 0.165f);
        float postW = Math.Max(2f, w / 90f);
        int midX = X(w, 0.646f);
        int midY = Y(h, 0.390f);
        uint body = Blend.Lerp(pal.PostInk, 0xFF2A5E6Au, 0.42f);

        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX, baseY),
            new ShapePoint(midX, midY),
            new ShapePoint(postTopX, postTopY), Ink, postW + 1.5f);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX, baseY),
            new ShapePoint(midX, midY),
            new ShapePoint(postTopX, postTopY), body, postW);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX + (postW * 0.24f), baseY),
            new ShapePoint(midX + (postW * 0.24f), midY),
            new ShapePoint(postTopX + (postW * 0.24f), postTopY),
            Blend.WithAlpha(pal.PostHighlight, 220), Math.Max(1f, postW * 0.22f));
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(baseX - (postW * 0.26f), baseY),
            new ShapePoint(midX - (postW * 0.26f), midY),
            new ShapePoint(postTopX - (postW * 0.26f), postTopY),
            Blend.WithAlpha(0xFF2E6470u, 200), Math.Max(1f, postW * 0.18f));

        int hookX = X(w, 0.718f);
        int hookY = Y(h, 0.152f);
        float hookW = Math.Max(2f, postW * 0.72f);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY),
            new ShapePoint(X(w, 0.652f), Y(h, 0.096f)),
            new ShapePoint(hookX, hookY), Ink, hookW + 1.5f);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY),
            new ShapePoint(X(w, 0.652f), Y(h, 0.096f)),
            new ShapePoint(hookX, hookY), body, hookW);
        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(postTopX, postTopY - (postW * 0.20f)),
            new ShapePoint(X(w, 0.652f), Y(h, 0.096f) - (postW * 0.20f)),
            new ShapePoint(hookX, hookY - (postW * 0.20f)),
            Blend.WithAlpha(pal.PostHighlight, 175), Math.Max(1f, postW * 0.18f));
        int knob = Math.Max(2, (int)(postW * 0.32f));
        Shapes.FillRect(canvas, new Rect(hookX - (knob / 2) - 1, hookY - (knob / 2) - 1, knob + 2, knob + 2), Ink);
        Shapes.FillRect(canvas, new Rect(hookX - (knob / 2), hookY - (knob / 2), knob, knob), body);
        Shapes.FillRect(canvas, new Rect(hookX - (knob / 2), hookY - (knob / 2), 1, 1), Blend.WithAlpha(pal.PostHighlight, 220));

        int lanternCx = hookX + swayG;
        int lanternCy = Y(h, 0.292f);
        int lanternTopY = lanternCy - Math.Max(2, (int)(54f * unit));
        Shapes.StrokeLine(canvas, new ShapePoint(hookX, hookY), new ShapePoint(lanternCx, lanternTopY),
            pal.PostInk, 1f);
        DrawLantern(canvas, pal, lanternCx, lanternCy, unit, glow);
    }

    private static void DrawLantern(
        Canvas canvas,
        BosunNightWatchPalette pal,
        int cx,
        int cy,
        float unit,
        float glow)
    {
        float g = Clamp01(glow);
        int glowLevel = (int)MathF.Round(g * 3f);
        int outerR = Math.Max(7, (int)(48f * unit));
        int innerR = Math.Max(4, (int)(26f * unit));
        byte outerAlpha = (byte)(52 + (glowLevel * 14));
        byte innerAlpha = (byte)(72 + (glowLevel * 18));
        DrawDitherHalo(canvas, cx, cy, Math.Max(3, outerR / 2), outerR, pal.LanternHalo, outerAlpha, 7, 3);
        DrawDitherHalo(canvas, cx, cy, 2, innerR, 0xFFFFC965u, innerAlpha, 10, 4);

        int hw = Math.Max(2, (int)(22f * unit));
        int capY = cy - Math.Max(2, (int)(30f * unit));
        int glassY = cy - Math.Max(2, (int)(20f * unit));
        int glassH = Math.Max(3, (int)(34f * unit));
        int neckTopY = cy - Math.Max(3, (int)(54f * unit));
        Shapes.StrokeLine(canvas, new ShapePoint(cx, neckTopY), new ShapePoint(cx, capY),
            pal.PostInk, Math.Max(1f, 4f * unit));

        int capBotHalf = Math.Max(2, (int)(17f * unit));
        Span<ShapePoint> capPts = stackalloc ShapePoint[4];
        capPts[0] = new ShapePoint(cx - hw, capY);
        capPts[1] = new ShapePoint(cx + hw, capY);
        capPts[2] = new ShapePoint(cx + capBotHalf, glassY);
        capPts[3] = new ShapePoint(cx - capBotHalf, glassY);
        Shapes.FillPolygon(canvas, capPts, 0xFF0B1E28u);
        Span<ShapePoint> capEdge = stackalloc ShapePoint[5];
        capPts.CopyTo(capEdge);
        capEdge[4] = capEdge[0];
        Shapes.StrokePolyline(canvas, capEdge, Ink, 1f);
        int capHiRow = Math.Min(glassY - 1, capY + 1);
        if (capHiRow >= capY)
        {
            Shapes.FillRect(canvas, new Rect(cx - Math.Max(1, hw / 2), capHiRow, Math.Max(2, hw), 1),
                Blend.WithAlpha(pal.PostHighlight, ByteAlpha(0.75f + (0.25f * g))));
        }

        int bodyTopHalf = Math.Max(2, (int)(15f * unit));
        int bodyBotHalf = Math.Max(2, (int)(19f * unit));
        Span<ShapePoint> bodyPts = stackalloc ShapePoint[4];
        bodyPts[0] = new ShapePoint(cx - bodyTopHalf, glassY);
        bodyPts[1] = new ShapePoint(cx + bodyTopHalf, glassY);
        bodyPts[2] = new ShapePoint(cx + bodyBotHalf, glassY + glassH);
        bodyPts[3] = new ShapePoint(cx - bodyBotHalf, glassY + glassH);
        Shapes.FillPolygon(canvas, bodyPts, pal.LanternFrame);
        Span<ShapePoint> edgePts = stackalloc ShapePoint[5];
        bodyPts.CopyTo(edgePts);
        edgePts[4] = edgePts[0];
        Shapes.StrokePolyline(canvas, edgePts, Ink, 1f);
        Shapes.StrokeLine(canvas, new ShapePoint(cx - bodyTopHalf + 1, glassY + 1),
            new ShapePoint(cx - bodyBotHalf + 1, glassY + glassH - 1),
            Blend.WithAlpha(0xFFD08B31u, ByteAlpha(0.65f + (0.30f * g))), 1f);

        int glassW = Math.Max(3, (int)(22f * unit));
        int glassX = cx - (glassW / 2);
        int glassTop = cy - Math.Max(2, (int)(15f * unit));
        int glassHH = Math.Max(3, (int)(25f * unit));
        int glassThird = Math.Max(1, glassHH / 3);
        byte glassAlpha = ByteAlpha(0.82f + (0.18f * g));
        uint glassA = Blend.WithAlpha(pal.LanternGlass, glassAlpha);
        uint glassB = Blend.WithAlpha(0xFFF0A13Au, glassAlpha);
        int g3 = Math.Max(1, glassHH - (glassThird * 2));
        Shapes.FillRect(canvas, new Rect(glassX, glassTop, glassW, glassThird), glassA);
        Shapes.FillRect(canvas, new Rect(glassX, glassTop + glassThird, glassW, glassThird), Blend.Lerp(glassA, glassB, 0.55f));
        Shapes.FillRect(canvas, new Rect(glassX, glassTop + (glassThird * 2), glassW, g3), glassB);
        if (glassW >= 4)
        {
            Shapes.FillRect(canvas, new Rect(glassX + 1, glassTop + 1, Math.Max(1, glassW / 3), 1),
                Blend.WithAlpha(0xFFFBE7A2u, 230));
        }

        Shapes.StrokeRect(canvas, new Rect(glassX, glassTop, glassW, glassHH), Blend.WithAlpha(Ink, 230), 1);
        int coreCy = cy - Math.Max(1, (int)(2f * unit));
        int coreR = Math.Max(1, Math.Min((int)(9f * unit), Math.Max(1, (glassW - 3) / 2)));
        FillPixelDiamond(canvas, cx, coreCy, coreR, Blend.WithAlpha(pal.LanternCore, glassAlpha));
        if (coreR >= 2)
        {
            FillPixelDiamond(canvas, cx, coreCy - 1, coreR / 2, 0xFFFFFBDCu);
        }

        uint bar = Blend.WithAlpha(0xFF9B541Fu, 235);
        Shapes.FillRect(canvas, new Rect(cx, glassTop, 1, glassHH), bar);
        Shapes.FillRect(canvas, new Rect(glassX, coreCy, glassW, 1), bar);

        int baseY = glassY + glassH;
        int baseTopHalf = Math.Max(2, (int)(21f * unit));
        int baseBotHalf = Math.Max(2, (int)(15f * unit));
        int baseLipY = baseY + Math.Max(1, (int)(7f * unit));
        Span<ShapePoint> basePts = stackalloc ShapePoint[4];
        basePts[0] = new ShapePoint(cx - baseTopHalf, baseY);
        basePts[1] = new ShapePoint(cx + baseTopHalf, baseY);
        basePts[2] = new ShapePoint(cx + baseBotHalf, baseLipY);
        basePts[3] = new ShapePoint(cx - baseBotHalf, baseLipY);
        Shapes.FillPolygon(canvas, basePts, 0xFF0B1C25u);
        Span<ShapePoint> baseEdge = stackalloc ShapePoint[5];
        basePts.CopyTo(baseEdge);
        baseEdge[4] = baseEdge[0];
        Shapes.StrokePolyline(canvas, baseEdge, Ink, 1f);
        if (baseBotHalf > 1)
        {
            Shapes.FillRect(canvas, new Rect(cx - (baseBotHalf - 1), baseLipY - 1, (baseBotHalf - 1) * 2, 1),
                Blend.WithAlpha(pal.LanternHalo, ByteAlpha(0.55f + (0.40f * g))));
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
        Rect stackG,
        Rect logoG,
        Rect hintsG,
        Rect mascotG)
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
            if (stackG.Contains(rx, ry) || logoG.Contains(rx, ry) || hintsG.Contains(rx, ry) || mascotG.Contains(rx, ry))
            {
                continue;
            }

            int len = Math.Max(2, (int)(((5f + (nx * 9f)) / 412f) * h));
            int ex = rx - Math.Max(1, (int)(len * 0.28f));
            int ey = ry + len;
            if (stackG.Contains(ex, ey) || logoG.Contains(ex, ey) || hintsG.Contains(ex, ey) || mascotG.Contains(ex, ey))
            {
                continue;
            }

            uint rc = nx > 0.66f ? 0xFFA9CFD0u : nx > 0.33f ? pal.RopeParchment : pal.LanternGlass;
            float alpha = (0.12f + (ny * 0.18f)) * particles;
            Shapes.StrokeLine(canvas, new ShapePoint(rx, ry), new ShapePoint(ex, ey),
                Blend.WithAlpha(rc, ByteAlpha(alpha)), 1f);
        }
    }

    private static void DrawCelPocket(Canvas canvas, Rect core, uint color, byte coreAlpha)
    {
        if (core.Width <= 0 || core.Height <= 0)
        {
            return;
        }

        int cx = core.X + (core.Width / 2);
        int cy = core.Y + (core.Height / 2);
        int halfW = (core.Width / 2) + Math.Max(4, canvas.Width / 26);
        int halfH = (core.Height / 2) + Math.Max(3, canvas.Height / 24);
        int cut = Math.Max(2, Math.Min(halfW, halfH) / 3);
        float baseA = coreAlpha / 255f;
        FillChamferRect(canvas, cx, cy, halfW + 4, halfH + 4, cut + 2,
            Blend.WithAlpha(color, ByteAlpha(baseA * 0.28f)));
        FillChamferRect(canvas, cx, cy, halfW, halfH, cut,
            Blend.WithAlpha(color, ByteAlpha(baseA * 0.55f)));
        FillChamferRect(canvas, cx, cy, Math.Max(1, (int)(halfW * 0.72f)), Math.Max(1, (int)(halfH * 0.72f)),
            Math.Max(1, cut - 1), Blend.WithAlpha(color, coreAlpha));
    }

    private static void FillChamferRect(Canvas canvas, int cx, int cy, int halfW, int halfH, int cut, uint color)
    {
        if (halfW <= 0 || halfH <= 0 || (color >> 24) == 0u)
        {
            return;
        }

        int c = Math.Max(1, Math.Min(cut, Math.Min(halfW, halfH) / 2));
        Span<ShapePoint> pts = stackalloc ShapePoint[8];
        pts[0] = new ShapePoint(cx - halfW + c, cy - halfH);
        pts[1] = new ShapePoint(cx + halfW - c, cy - halfH);
        pts[2] = new ShapePoint(cx + halfW, cy - halfH + c);
        pts[3] = new ShapePoint(cx + halfW, cy + halfH - c);
        pts[4] = new ShapePoint(cx + halfW - c, cy + halfH);
        pts[5] = new ShapePoint(cx - halfW + c, cy + halfH);
        pts[6] = new ShapePoint(cx - halfW, cy + halfH - c);
        pts[7] = new ShapePoint(cx - halfW, cy - halfH + c);
        Shapes.FillPolygon(canvas, pts, color);
    }

    private static void FillPixelDiamond(Canvas canvas, int cx, int cy, int radius, uint color)
    {
        if (radius <= 0 || (color >> 24) == 0u)
        {
            return;
        }

        for (int dy = -radius; dy <= radius; dy++)
        {
            int half = radius - Math.Abs(dy);
            Shapes.FillRect(canvas, new Rect(cx - half, cy + dy, (half * 2) + 1, 1), color);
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
