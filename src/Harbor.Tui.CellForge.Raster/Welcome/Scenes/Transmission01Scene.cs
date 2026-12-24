using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Packed ARGB palette roles for the Transmission 01 cobalt night-harbor root.</summary>
public readonly record struct Transmission01Palette(
    uint SkyTop,
    uint SkyMid,
    uint SkyDeep,
    uint SkyHorizon,
    uint HarborHaze,
    uint HarborSilhouette,
    uint HarborWindow,
    uint SeaSurface,
    uint SeaMid,
    uint SeaDeep,
    uint SeaAbyss,
    uint StackCalm,
    uint WaterRim,
    uint Cobalt,
    uint Ultramarine,
    uint HelmetLight,
    uint HelmetMid,
    uint HelmetDark,
    uint HelmetGlass,
    uint TentacleTeal,
    uint TentacleTealHi,
    uint TentacleGold,
    uint TentacleGoldHi,
    uint TentacleCoral,
    uint TentacleCoralHi,
    uint Sucker,
    uint ShipHull,
    uint ShipCabin,
    uint ShipCabinLight,
    uint ShipTrim,
    uint BulbCore,
    uint BulbAmber,
    uint BulbRim,
    uint BulbHalo,
    uint BulbGlow,
    uint Reflection)
{
    /// <summary>Cobalt night-harbor palette tuned to the high-resolution Portopus mascot.</summary>
    public static Transmission01Palette Default => new(
        0xFF030814u, 0xFF071A33u, 0xFF0B2648u, 0xFF16466Bu, 0xFF2A6384u, 0xFF04101Eu, 0xFFFFD27Au,
        0xFF0C2F4Au, 0xFF07203Au, 0xFF041326u, 0xFF010812u, 0xFF020A14u, 0xFF4FA3B8u,
        0xFF16406Bu, 0xFF1B5C8Au, 0xFF9BE7ECu, 0xFF2A95A8u, 0xFF071B2Bu, 0xFF133A4Du,
        0xFF1F7D8Cu, 0xFF6FD6D9u, 0xFFD99B36u, 0xFFFFE38Fu, 0xFFD95E36u, 0xFFFFA27Cu, 0xFFF4DAA8u,
        0xFF081320u, 0xFF132F45u, 0xFFFFE0A0u, 0xFF4D9BB0u, 0xFFFFF3C8u, 0xFFFFC45Bu, 0xFFE08A2Au,
        0xFFF2A83Cu, 0xFFFFD98Au, 0xFFE8B25Cu);
}

/// <summary>Animated root layers a host may drive independently of the static paint.</summary>
public enum Transmission01AnimatedLayer : byte
{
    /// <summary>Amber signal lamp flicker, halo and beam.</summary>
    Bulb = 0,

    /// <summary>Portopus mascot idle motion and highlight shimmer.</summary>
    Portopus = 1,

    /// <summary>Ship bob, cabin light and smoke puffs.</summary>
    Ship = 2,

    /// <summary>Water highlights, moon path and ship reflection.</summary>
    Water = 3,
}

/// <summary>Timing metadata for one animated layer.</summary>
public readonly record struct Transmission01LayerMotion(
    string Name,
    Transmission01AnimatedLayer Layer,
    int PeriodMs,
    bool ReducedMotionStatic);

/// <summary>
/// Clean cobalt night-harbor illustration. A deep atmospheric sky with a pale
/// moon, subtle clouds and stars sits over low distant warehouses and two
/// crisp dock cranes on the left. A small lit ship floats left of center on
/// calm water; the centered overlay stack stays a dark quiet pocket. On the
/// right, the real Portopus mascot stands large and sharp behind a simple
/// radio console with one warm amber signal lamp and beam. The root bakes in
/// no text, logo, input, glitch, CRT, scanlines or tears. Keep-out rectangles
/// use reference terminal cells (150 by 40); the stack zone is columns 54-95,
/// rows 26-34 and stays readable for the card.
/// </summary>
public sealed class Transmission01Scene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Reference terminal width the cell keep-outs are authored against.</summary>
    public const int ReferenceCols = 150;

    /// <summary>Reference terminal height the cell keep-outs are authored against.</summary>
    public const int ReferenceRows = 40;

    /// <summary>Reference pixel size of the approved clean root.</summary>
    public const int ReferencePixelWidth = 1494;

    /// <summary>Reference pixel size of the approved clean root.</summary>
    public const int ReferencePixelHeight = 824;

    /// <summary>Catalog palette role for this scene.</summary>
    public const string PaletteRole = "noir-amber";

    /// <summary>This scene supports the particle layer (stars, smoke and beam motes).</summary>
    public const bool SupportsParticles = true;

    /// <summary>This scene keeps water as a painted root layer, with optional host motion.</summary>
    public const bool SupportsWater = true;

    /// <summary>Centered input stack zone: columns 54-95, rows 26-34.</summary>
    public static readonly Rect StackCellRect = new(54, 26, 42, 9);

    /// <summary>Centered logo zone above the stack.</summary>
    public static readonly Rect LogoCellRect = new(60, 21, 30, 4);

    /// <summary>Model, mode and hints line below the stack.</summary>
    public static readonly Rect HintsCellRect = new(54, 35, 42, 2);

    /// <summary>Portopus mascot zone on the right, clear of the stack, logo and hints.</summary>
    public static readonly Rect MascotCellRect = new(100, 18, 48, 18);

    /// <summary>Warm amber signal lamp anchor on the console, in reference terminal cells.</summary>
    public static readonly Rect BulbCellRect = new(102, 28, 8, 7);

    /// <summary>Small lit ship anchor in reference terminal cells.</summary>
    public static readonly Rect ShipCellRect = new(27, 21, 24, 9);

    private const float HorizonY = 470f;

    private static readonly Rect[] KeepOutArray = [StackCellRect, LogoCellRect, HintsCellRect];
    private static readonly IReadOnlyList<Rect> KeepOuts = Array.AsReadOnly(KeepOutArray);

    private static readonly string[] RoleArray =
    [
        "noir-amber", "sky-top", "sky-deep", "harbor-haze", "harbor-silhouette",
        "sea-surface", "sea-deep", "stack-calm", "ultramarine", "cobalt",
        "helmet-light", "helmet-glass", "tentacle-teal", "tentacle-gold",
        "tentacle-coral", "ship-cabin-light", "bulb-core", "bulb-amber",
        "bulb-halo", "water-reflection",
    ];
    private static readonly IReadOnlyList<string> Roles = Array.AsReadOnly(RoleArray);

    private static readonly Transmission01LayerMotion[] MotionArray =
    [
        new("bulb", Transmission01AnimatedLayer.Bulb, 900, true),
        new("portopus", Transmission01AnimatedLayer.Portopus, 3200, true),
        new("ship", Transmission01AnimatedLayer.Ship, 4000, true),
        new("water", Transmission01AnimatedLayer.Water, 2600, true),
    ];
    private static readonly IReadOnlyList<Transmission01LayerMotion> Motions = Array.AsReadOnly(MotionArray);

    private readonly MascotLayer _mascot = new();
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(new Rect(100, 18, 48, 18), cols, rows);

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.Transmission01;

    /// <inheritdoc />
    public string Label => "Transmission 01";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => KeepOuts;

    /// <summary>Palette role names this scene paints with.</summary>
    public IReadOnlyList<string> PaletteRoles => Roles;

    /// <summary>Animated layer timing metadata; every layer is static under reduced motion.</summary>
    public IReadOnlyList<Transmission01LayerMotion> AnimatedLayers => Motions;

    /// <summary>Root palette for this scene.</summary>
    public static Transmission01Palette Colors => Transmission01Palette.Default;

    /// <summary>Maps the centered stack cells to reference canvas pixels.</summary>
    public static Rect StackPixelRect(int width, int height) => CellToPixel(StackCellRect, width, height);

    /// <summary>Maps the mascot cells to reference canvas pixels.</summary>
    public static Rect MascotPixelRect(int width, int height) => CellToPixel(MascotCellRect, width, height);

    /// <summary>Maps the logo cells to reference canvas pixels.</summary>
    public static Rect LogoPixelRect(int width, int height) => CellToPixel(LogoCellRect, width, height);

    /// <summary>Maps the hints cells to reference canvas pixels.</summary>
    public static Rect HintsPixelRect(int width, int height) => CellToPixel(HintsCellRect, width, height);

    /// <summary>Returns the normalized 0..1 phase for an animated layer, or zero under reduced motion.</summary>
    public static float Phase(WelcomeSceneFrame frame, int periodMs)
    {
        if (frame.ReducedMotion || periodMs <= 0)
        {
            return 0f;
        }

        long value = frame.TimeMs % periodMs;
        return value < 0 ? 0f : value / (float)periodMs;
    }

    /// <summary>Paints the clean root into <paramref name="canvas"/>.</summary>
    public void Draw(Canvas canvas, WelcomeSceneFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (frame.Width <= 0 || frame.Height <= 0)
        {
            frame = frame with { Width = canvas.Width, Height = canvas.Height };
        }

        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float water = Math.Clamp(frame.Layers.Water, 0f, 1f);
        float particles = Math.Clamp(frame.Layers.Particles, 0f, 1f);
        float post = Math.Clamp(frame.Layers.PostFx, 0f, 0.15f);

        var view = new View(canvas);
        DrawSky(view, frame, light, post);
        DrawStars(view, frame, particles);
        DrawMoonAndClouds(view, frame, light, particles);
        DrawHarbor(view, frame, light, particles);
        DrawSea(view, frame, light, water);
        DrawShip(view, frame, light, water, particles);
        DrawSignalBeam(view, frame, light, particles);
        DrawDock(view, light);
        DrawMascot(view, frame);
        DrawConsole(view, frame, light);
        DrawPost(view, frame, light, post);
    }

    private static Rect CellToPixel(Rect cell, int width, int height)
    {
        int x0 = (int)MathF.Round(cell.X * width / (float)ReferenceCols);
        int y0 = (int)MathF.Round(cell.Y * height / (float)ReferenceRows);
        int x1 = (int)MathF.Round(cell.Right * width / (float)ReferenceCols);
        int y1 = (int)MathF.Round(cell.Bottom * height / (float)ReferenceRows);
        return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    private static byte ToAlpha(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);

    private static void DrawSky(View v, WelcomeSceneFrame frame, float light, float post)
    {
        var p = Transmission01Palette.Default;
        uint top = Blend.Lerp(p.SkyTop, p.Cobalt, post);
        uint mid = Blend.Lerp(p.SkyMid, p.Cobalt, post * 0.5f);

        // Limited tonal bands joined by ordered-dither seams.
        v.FillRect(0f, 0f, 1494f, 132f, top);
        FillDitherVertical(v, 0f, 116f, 1494f, 22f, top, mid);
        v.FillRect(0f, 138f, 1494f, 118f, mid);
        FillDitherVertical(v, 0f, 256f, 1494f, 22f, mid, p.SkyDeep);
        v.FillRect(0f, 278f, 1494f, 96f, p.SkyDeep);
        FillDitherVertical(v, 0f, 374f, 1494f, 22f, p.SkyDeep, p.SkyHorizon);
        v.FillRect(0f, 396f, 1494f, 58f, p.SkyHorizon);
        FillDitherVertical(v, 0f, 454f, 1494f, 20f, p.SkyHorizon, p.HarborHaze);
        v.FillRect(0f, 474f, 1494f, 12f, p.HarborHaze);

        // Slow drifting atmospheric bands, frozen under reduced motion.
        float bandT = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        for (int i = 0; i < 4; i++)
        {
            float bob = frame.ReducedMotion ? 0f : MathF.Sin((bandT / (16f + (i * 5f))) + (i * 1.7f)) * 5f;
            float slide = frame.ReducedMotion ? 0f : MathF.Sin((bandT / 21f) + (i * 2.3f)) * 26f;
            float bx = (i * 317f) - 40f + slide;
            float by = 96f + (i * 72f) + bob;
            uint bandColor = Blend.WithAlpha(i % 2 == 0 ? p.HarborHaze : p.Cobalt, ToAlpha(46f + (24f * light)));
            StippleBand(v, bx, by, 280f + (i * 34f), 6f + ((i % 2) * 2f), bandColor, 0.32f);
        }

        float glow = 0.35f + 0.65f * light;
        FillSkyGlow(v, 192f, 136f, 300f, p.HarborHaze, 0.16f * glow);
        FillSkyGlow(v, 742f, 468f, 760f, p.HarborHaze, 0.24f * (0.55f + 0.45f * light));
        FillSkyGlow(v, 1140f, 500f, 460f, p.BulbHalo, 0.06f * glow);
        FillSkyGlow(v, 1180f, 330f, 420f, p.Ultramarine, 0.12f * glow);

        uint accent = Palette.ArgbOf(frame.Accent, 255);
        if (frame.Layers.Light > 0.01f && Blend.AlphaOf(accent) > 0)
        {
            FillSkyGlow(v, 1494f, 30f, 320f, accent, 0.10f * light);
        }
    }

    private static void DrawStars(View v, WelcomeSceneFrame frame, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        bool animate = !frame.ReducedMotion && particles > 0.01f;
        for (int i = 0; i < 44; i++)
        {
            float x = 24f + ((i * 197 + 37) % 1440);
            float y = 18f + ((i * 113 + 29) % 336);
            float twinkle = animate
                ? 0.55f + 0.35f * MathF.Sin((t * 1.2f) + (i * 1.37f))
                : 0.60f;
            float visibility = 0.50f + 0.50f * particles;
            byte alpha = ToAlpha(55f + (175f * twinkle * visibility));
            uint color = i % 5 == 0 ? p.HarborWindow : p.HelmetLight;
            uint star = Blend.WithAlpha(color, alpha);
            if (i % 7 == 0)
            {
                uint halo = Blend.WithAlpha(color, ToAlpha(alpha * 0.55f));
                v.FillRect(x - 3f, y + 1f, 3f, 1f, halo);
                v.FillRect(x + 3f, y + 1f, 3f, 1f, halo);
                v.FillRect(x + 1f, y - 3f, 1f, 3f, halo);
                v.FillRect(x + 1f, y + 3f, 1f, 3f, halo);
                v.FillRect(x, y, 2.8f, 2.8f, star);
            }
            else if (i % 3 == 0)
            {
                v.FillRect(x, y, 1.8f, 1.8f, star);
            }
            else
            {
                v.Plot(x, y, star);
            }
        }
    }

    private static void DrawMoonAndClouds(View v, WelcomeSceneFrame frame, float light, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float drift = !frame.ReducedMotion && particles > 0.01f ? particles : 0f;
        float glow = 0.35f + 0.65f * light;

        FillSkyGlow(v, 192f, 136f, 196f, p.HarborHaze, 0.22f * glow);
        FillSkyGlow(v, 192f, 136f, 92f, p.HelmetLight, 0.22f * glow);

        // Cel-shaded moon: ink contour, three stepped tones and stippled shadow seam.
        uint ink = v.DarkOutline;
        uint moonLight = Blend.Lerp(p.HelmetLight, p.BulbCore, 0.55f);
        uint moonMid = Blend.Lerp(p.HelmetLight, p.Ultramarine, 0.30f);
        uint moonShade = Blend.Lerp(p.SkyHorizon, p.Ultramarine, 0.45f);
        v.FillCircle(192f, 136f, 45.5f, ink);
        v.FillCircle(192f, 136f, 41.5f, moonShade);
        v.FillCircle(185f, 130f, 33f, moonMid);
        v.FillCircle(181f, 126f, 27f, moonLight);
        StippleEllipse(v, 195f, 140f, 27f, 27f, moonShade, 0.20f);
        v.FillEllipse(164f, 146f, 8f, 5.5f, Blend.Lerp(moonMid, moonShade, 0.35f));
        v.FillEllipse(206f, 120f, 5f, 3.6f, Blend.Lerp(moonMid, moonShade, 0.30f));
        v.FillEllipse(216f, 150f, 6f, 4f, moonShade);
        uint gleam = Blend.Lerp(p.BulbCore, 0xFFFFFFFFu, 0.35f);
        v.Line(158f, 116f, 174f, 103f, Blend.WithAlpha(gleam, 210), 2.6f);
        v.Line(174f, 103f, 192f, 98f, Blend.WithAlpha(gleam, 180), 2.0f);

        DrawCloudBank(v, 300f + (MathF.Sin((t / 13f) + 0.4f) * 10f * drift), 196f, 390f, 46f);
        DrawCloudBank(v, 520f + (MathF.Sin((t / 15f) + 1.9f) * 8f * drift), 106f, 320f, 34f);
        DrawCloudBank(v, 1120f + (MathF.Sin((t / 14f) + 3.1f) * 9f * drift), 88f, 360f, 38f);
        DrawCloudBank(v, 930f + (MathF.Sin((t / 16f) + 4.6f) * 7f * drift), 174f, 260f, 28f);
    }

    private static void DrawCloudBank(View v, float cx, float cy, float width, float height)
    {
        var p = Transmission01Palette.Default;
        uint rim = Blend.Lerp(p.HarborHaze, p.HelmetLight, 0.30f);
        uint body = Blend.Lerp(p.SkyDeep, p.HarborHaze, 0.45f);
        uint shade = Blend.Lerp(p.SkyMid, p.SkyDeep, 0.45f);
        uint deep = Blend.Lerp(p.SkyTop, p.SkyMid, 0.65f);
        uint outline = v.DarkOutline;
        const float pad = 2.3f;
        const float t0 = 0.30f;
        const float t1 = 0.56f;
        const float t2 = 0.80f;
        const float seam = 0.06f;

        Rect bounds = v.R(cx - (width * 0.54f), cy - (height * 0.86f), width * 1.08f, height * 1.78f);
        int xStart = Math.Max(0, bounds.X);
        int xEnd = Math.Min(v.Canvas.Width, bounds.Right);
        int yStart = Math.Max(0, bounds.Y);
        int yEnd = Math.Min(v.Canvas.Height, bounds.Bottom);
        for (int py = yStart; py < yEnd; py++)
        {
            float refY = v.RefY(py + 0.5f);
            float dy = refY - cy;
            float yNorm = (dy + (0.68f * height)) / (1.15f * height);
            uint baseTone;
            bool seam0 = yNorm >= t0 - seam && yNorm < t0 + seam && yNorm >= 0.12f;
            bool seam1 = yNorm >= t1 - seam && yNorm < t1 + seam;
            bool seam2 = yNorm >= t2 - seam && yNorm < t2 + seam;
            if (yNorm < 0.12f)
            {
                baseTone = Blend.Lerp(rim, p.HelmetLight, 0.35f);
            }
            else if (yNorm < t0 - seam)
            {
                baseTone = rim;
            }
            else if (seam0)
            {
                baseTone = 0;
            }
            else if (yNorm < t1 - seam)
            {
                baseTone = body;
            }
            else if (seam1)
            {
                baseTone = 0;
            }
            else if (yNorm < t2 - seam)
            {
                baseTone = shade;
            }
            else if (seam2)
            {
                baseTone = 0;
            }
            else
            {
                baseTone = deep;
            }

            float seamT = 0f;
            uint seamA = 0, seamB = 0;
            if (baseTone == 0 && (seam0 || seam1 || seam2))
            {
                if (seam0) { seamT = (yNorm - (t0 - seam)) / (2f * seam); seamA = rim; seamB = body; }
                else if (seam1) { seamT = (yNorm - (t1 - seam)) / (2f * seam); seamA = body; seamB = shade; }
                else { seamT = (yNorm - (t2 - seam)) / (2f * seam); seamA = shade; seamB = deep; }
            }

            for (int px = xStart; px < xEnd; px++)
            {
                float refX = v.RefX(px + 0.5f);
                float dx = refX - cx;
                if (CloudUnion(dx, dy, pad, width, height) > 1f)
                {
                    continue;
                }

                if (CloudUnion(dx, dy, 0f, width, height) > 1f)
                {
                    v.Canvas.Plot(px, py, outline);
                    continue;
                }

                uint tone = baseTone;
                if (baseTone == 0)
                {
                    float bayer = (Dither.Bayer4(px, py) + 0.5f) / 16f;
                    tone = bayer < seamT ? seamB : seamA;
                }

                v.Canvas.Plot(px, py, tone);
            }
        }

        // Crisp cel highlight strokes along the tallest lobes.
        uint glint = Blend.Lerp(p.HarborHaze, p.HelmetLight, 0.55f);
        float gy = cy - (height * 0.28f);
        v.Line(cx - (width * 0.20f), gy + (height * 0.05f), cx - (width * 0.06f), gy - (height * 0.05f), Blend.WithAlpha(glint, 150), 1.8f);
        v.Line(cx + (width * 0.06f), gy - (height * 0.05f), cx + (width * 0.18f), gy + (height * 0.05f), Blend.WithAlpha(glint, 130), 1.6f);
    }

    private static float CloudUnion(float dx, float dy, float pad, float width, float height)
    {
        float q = LobeQ(dx, dy, -0.30f * width, 0.06f * height, (0.17f * width) + pad, (0.30f * height) + pad);
        q = MathF.Min(q, LobeQ(dx, dy, -0.12f * width, -0.08f * height, (0.20f * width) + pad, (0.46f * height) + pad));
        q = MathF.Min(q, LobeQ(dx, dy, 0.10f * width, -0.14f * height, (0.20f * width) + pad, (0.52f * height) + pad));
        q = MathF.Min(q, LobeQ(dx, dy, 0.30f * width, 0.02f * height, (0.18f * width) + pad, (0.36f * height) + pad));
        q = MathF.Min(q, LobeQ(dx, dy, 0.02f * width, 0.14f * height, (0.34f * width) + pad, (0.30f * height) + pad));
        return q;
    }

    private static float LobeQ(float dx, float dy, float ox, float oy, float rx, float ry)
    {
        float ex = (dx - ox) / rx;
        float ey = (dy - oy) / ry;
        return (ex * ex) + (ey * ey);
    }

    private static void FillSkyGlow(View v, float cx, float cy, float radius, uint color, float strength)
    {
        float clamped = Math.Clamp(strength, 0f, 1f);
        if (clamped <= 0.01f)
        {
            return;
        }

        int prx = Math.Max(1, v.Sx(radius));
        int pry = Math.Max(1, v.Sy(radius));
        int pcx = v.Sx(cx);
        int pcy = v.Sy(cy);
        byte baseAlpha = Blend.AlphaOf(color);
        if (baseAlpha == 0)
        {
            baseAlpha = 255;
        }

        uint dot = Blend.WithAlpha(color, ToAlpha(baseAlpha * (0.35f + (0.65f * clamped))));
        Canvas canvas = v.Canvas;
        int canvasW = canvas.Width;
        int canvasH = canvas.Height;
        Span<uint> pixels = canvas.Pixels;
        int yStart = Math.Max(0, pcy - pry);
        int yEnd = Math.Min(canvasH - 1, pcy + pry);
        int xBaseStart = Math.Max(0, pcx - prx);
        int xBaseEnd = Math.Min(canvasW - 1, pcx + prx);
        bool dotOpaque = (dot >> 24) == 0xFFu;
        float invPrx = 1f / prx;
        float invPry = 1f / pry;
        for (int y = yStart; y <= yEnd; y++)
        {
            float dy = (y - pcy) * invPry;
            float dy2 = dy * dy;
            if (dy2 > 1f)
            {
                continue;
            }

            int span = (int)MathF.Ceiling(MathF.Sqrt(MathF.Max(0f, 1f - dy2)) * prx);
            int xStart = Math.Max(xBaseStart, pcx - span);
            int xEnd = Math.Min(xBaseEnd, pcx + span);
            int row = y * canvasW;
            for (int x = xStart; x <= xEnd; x++)
            {
                float dx = (x - pcx) * invPrx;
                float d2 = (dx * dx) + dy2;
                if (d2 > 1f)
                {
                    continue;
                }

                float density = clamped * (1f - d2);
                if ((Dither.Bayer4(x, y) + 0.5f) * 0.0625f < density)
                {
                    int index = row + x;
                    pixels[index] = dotOpaque ? dot : Blend.Over(pixels[index], dot);
                }
            }
        }
    }

    private static void FillDitherVertical(View v, float x, float y, float width, float height, uint top, uint bottom)
    {
        Rect r = v.R(x, y, width, height);
        Canvas canvas = v.Canvas;
        int h = Math.Max(1, r.Height);
        int xStart = Math.Max(0, r.X);
        int xEnd = Math.Min(canvas.Width, r.Right);
        int yStart = Math.Max(0, r.Y);
        int yEnd = Math.Min(canvas.Height, r.Bottom);
        Span<uint> pixels = canvas.Pixels;
        int canvasW = canvas.Width;
        bool topOpaque = (top >> 24) == 0xFFu && (bottom >> 24) == 0xFFu;
        for (int py = yStart; py < yEnd; py++)
        {
            float t = (py - r.Y + 0.5f) / h;
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (t > (Dither.Bayer4(k, py) + 0.5f) / 16f)
                {
                    mask |= 1 << k;
                }
            }

            int row = py * canvasW;
            for (int px = xStart; px < xEnd; px++)
            {
                uint color = ((mask >> (px & 3)) & 1) != 0 ? bottom : top;
                int index = row + px;
                if (topOpaque)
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

    private static void StippleRect(View v, float x, float y, float width, float height, uint color, float densityTop, float densityBottom)
    {
        Rect r = v.R(x, y, width, height);
        int h = Math.Max(1, r.Height);
        for (int py = r.Y; py < r.Bottom; py++)
        {
            float density = densityTop + ((densityBottom - densityTop) * ((py - r.Y + 0.5f) / h));
            if (density <= 0.001f)
            {
                continue;
            }

            for (int px = r.X; px < r.Right; px++)
            {
                if ((Dither.Bayer4(px, py) + 0.5f) / 16f < density)
                {
                    v.Canvas.Plot(px, py, color);
                }
            }
        }
    }

    private static void StippleBand(View v, float x, float y, float width, float height, uint color, float density)
    {
        Rect r = v.R(x, y, width, height);
        int w = Math.Max(1, r.Width);
        for (int py = r.Y; py < r.Bottom; py++)
        {
            for (int px = r.X; px < r.Right; px++)
            {
                float u = (px - r.X + 0.5f) / w;
                float taper = MathF.Min(1f, MathF.Min(u, 1f - u) * 5f);
                if ((Dither.Bayer4(px, py) + 0.5f) / 16f < density * taper)
                {
                    v.Canvas.Plot(px, py, color);
                }
            }
        }
    }

    private static void StippleEllipse(View v, float cx, float cy, float rx, float ry, uint color, float density)
    {
        if ((color >> 24) == 0)
        {
            return;
        }

        int pcx = v.Sx(cx);
        int pcy = v.Sy(cy);
        int prx = Math.Max(1, v.Sx(rx));
        int pry = Math.Max(1, v.Sy(ry));
        Canvas canvas = v.Canvas;
        int canvasW = canvas.Width;
        int canvasH = canvas.Height;
        Span<uint> pixels = canvas.Pixels;
        int yStart = Math.Max(0, pcy - pry);
        int yEnd = Math.Min(canvasH - 1, pcy + pry);
        int xBaseStart = Math.Max(0, pcx - prx);
        int xBaseEnd = Math.Min(canvasW - 1, pcx + prx);
        bool opaque = (color >> 24) == 0xFFu;
        float invPrx = 1f / prx;
        float invPry = 1f / pry;
        for (int y = yStart; y <= yEnd; y++)
        {
            float dy = (y - pcy) * invPry;
            float dy2 = dy * dy;
            if (dy2 > 1f)
            {
                continue;
            }

            int span = (int)MathF.Ceiling(MathF.Sqrt(MathF.Max(0f, 1f - dy2)) * prx);
            int xStart = Math.Max(xBaseStart, pcx - span);
            int xEnd = Math.Min(xBaseEnd, pcx + span);
            int row = y * canvasW;
            for (int x = xStart; x <= xEnd; x++)
            {
                float dx = (x - pcx) * invPrx;
                if ((dx * dx) + dy2 <= 1f && ((Dither.Bayer4(x, y) + 0.5f) * 0.0625f < density))
                {
                    int index = row + x;
                    pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static void DrawHarbor(View v, WelcomeSceneFrame frame, float light, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        bool animate = !frame.ReducedMotion && particles > 0.01f;
        uint ink = v.DarkOutline;
        uint body = p.HarborSilhouette;
        uint upper = Blend.Lerp(p.HarborSilhouette, p.SkyDeep, 0.45f);
        uint rim = Blend.Lerp(p.HarborHaze, p.HarborSilhouette, 0.20f);

        Span<ShapePoint> shore = stackalloc ShapePoint[10];
        shore[0] = v.Pt(-10f, 472f);
        shore[1] = v.Pt(-10f, 450f);
        shore[2] = v.Pt(80f, 442f);
        shore[3] = v.Pt(240f, 448f);
        shore[4] = v.Pt(430f, 456f);
        shore[5] = v.Pt(600f, 463f);
        shore[6] = v.Pt(1000f, 462f);
        shore[7] = v.Pt(1300f, 464f);
        shore[8] = v.Pt(1504f, 460f);
        shore[9] = v.Pt(1504f, 472f);
        v.Poly(body, shore);
        v.Line(-10f, 450f, 80f, 442f, ink, 3.4f);
        v.Line(80f, 442f, 240f, 448f, ink, 3.4f);
        v.Line(240f, 448f, 430f, 456f, ink, 3.4f);
        v.Line(430f, 456f, 600f, 463f, ink, 3.4f);
        v.Line(600f, 463f, 1000f, 462f, ink, 3.4f);
        v.Line(1000f, 462f, 1300f, 464f, ink, 3.4f);
        v.Line(1300f, 464f, 1504f, 460f, ink, 3.4f);
        v.Line(0f, 449.2f, 80f, 441.2f, Blend.WithAlpha(rim, 120), 1.4f);
        v.Line(80f, 441.2f, 240f, 447.2f, Blend.WithAlpha(rim, 120), 1.4f);
        v.Line(600f, 462.2f, 1000f, 461.2f, Blend.WithAlpha(rim, 110), 1.4f);

        Span<ShapePoint> shed = stackalloc ShapePoint[5];
        shed[0] = v.Pt(18f, 472f);
        shed[1] = v.Pt(18f, 438f);
        shed[2] = v.Pt(74f, 424f);
        shed[3] = v.Pt(132f, 438f);
        shed[4] = v.Pt(132f, 472f);
        v.Poly(body, shed);

        Span<ShapePoint> band = stackalloc ShapePoint[6];
        band[0] = v.Pt(18f, 438f);
        band[1] = v.Pt(74f, 424f);
        band[2] = v.Pt(132f, 438f);
        band[3] = v.Pt(132f, 450f);
        band[4] = v.Pt(74f, 436f);
        band[5] = v.Pt(18f, 450f);
        v.Poly(upper, band);
        v.Line(18f, 438f, 74f, 424f, ink, 3.6f);
        v.Line(74f, 424f, 132f, 438f, ink, 3.6f);
        v.Line(20f, 439f, 72f, 426f, Blend.WithAlpha(rim, 130), 1.6f);

        shed[0] = v.Pt(142f, 472f);
        shed[1] = v.Pt(142f, 444f);
        shed[2] = v.Pt(206f, 428f);
        shed[3] = v.Pt(272f, 444f);
        shed[4] = v.Pt(272f, 472f);
        v.Poly(body, shed);
        band[0] = v.Pt(142f, 444f);
        band[1] = v.Pt(206f, 428f);
        band[2] = v.Pt(272f, 444f);
        band[3] = v.Pt(272f, 456f);
        band[4] = v.Pt(206f, 440f);
        band[5] = v.Pt(142f, 456f);
        v.Poly(upper, band);
        v.Line(142f, 444f, 206f, 428f, ink, 3.6f);
        v.Line(206f, 428f, 272f, 444f, ink, 3.6f);
        v.Line(144f, 445f, 204f, 430f, Blend.WithAlpha(rim, 125), 1.6f);

        v.FillRect(400f, 452f, 142f, 20f, body);
        v.FillRect(400f, 452f, 142f, 7f, upper);
        FillDitherVertical(v, 400f, 458f, 142f, 5f, upper, body);
        v.Line(400f, 452f, 542f, 452f, ink, 3.2f);
        v.Line(400f, 471.5f, 542f, 471.5f, ink, 2.4f);
        v.Line(402f, 453f, 540f, 453f, Blend.WithAlpha(rim, 120), 1.6f);
        v.FillRect(427f, 441f, 18f, 14f, ink);
        v.FillRect(429f, 443f, 14f, 10f, upper);

        uint nearCrane = Blend.Lerp(p.HarborSilhouette, p.SkyTop, 0.15f);
        uint farCrane = Blend.Lerp(p.HarborSilhouette, p.SkyMid, 0.32f);
        DrawCrane(v, 104f, 330f, 318f, 286f, nearCrane, p.HarborHaze);
        DrawCrane(v, 224f, 366f, 388f, 336f, farCrane, p.HarborHaze);

        for (int i = 0; i < 7; i++)
        {
            float wx = 38f + ((i * 53) % 230);
            float wy = 444f + ((i * 17) % 16);
            float twinkle = animate
                ? 0.50f + 0.35f * MathF.Sin((t * 2.7f) + (i * 1.1f))
                : 0.62f;
            byte alpha = ToAlpha(70f + (130f * twinkle * (0.55f + 0.45f * light)));
            uint color = i % 3 == 0 ? p.BulbCore : p.HarborWindow;
            v.FillRect(wx - 1.2f, wy - 1.2f, 6f, 6.8f, Blend.WithAlpha(ink, 190));
            v.FillRect(wx, wy, 3.6f, 4.4f, Blend.WithAlpha(color, alpha));
            v.FillRect(wx, wy, 1.6f, 1.8f, Blend.WithAlpha(p.BulbCore, ToAlpha(alpha * 0.85f)));
        }

        StippleRect(v, 0f, 438f, 1494f, 38f, Blend.WithAlpha(p.HarborHaze, ToAlpha(52f + (32f * light))), 0.42f, 0.10f);
    }

    private static void DrawCrane(View v, float x, float topY, float boomX, float boomY, uint color, uint haze)
    {
        uint mid = Blend.Lerp(color, haze, 0.30f);
        uint hi = Blend.Lerp(color, haze, 0.55f);

        // Base tower, A-frame braces and cab.
        CraneLine(v, x, HorizonY + 2f, x, topY, color, 7f);
        CraneLine(v, x - 13f, HorizonY + 2f, x, topY + 40f, color, 3.4f);
        CraneLine(v, x + 13f, HorizonY + 2f, x, topY + 40f, color, 3.4f);
        CraneLine(v, x - 5f, topY + 58f, x + 5f, topY + 92f, color, 2.4f);
        CraneLine(v, x + 5f, topY + 58f, x - 5f, topY + 92f, color, 2.4f);
        v.FillRect(x - 10f, topY + 8f, 30f, 20f, v.DarkOutline);
        v.FillRect(x - 8f, topY + 10f, 26f, 16f, color);
        v.FillRect(x - 8f, topY + 10f, 26f, 5f, mid);
        v.Line(x - 7f, topY + 11f, x + 16f, topY + 11f, Blend.WithAlpha(hi, 150), 1.5f);

        // Counter-jib, main boom and counterweight.
        CraneLine(v, x - 4f, topY + 12f, x - 50f, topY + 26f, color, 5f);
        CraneLine(v, x + 4f, topY + 10f, boomX, boomY, color, 6f);
        v.Line(x + 4f, topY + 8.6f, boomX - 2f, boomY - 1.4f, Blend.WithAlpha(hi, 140), 1.6f);
        v.FillRect(x - 62f, topY + 20f, 24f, 19f, v.DarkOutline);
        v.FillRect(x - 60f, topY + 22f, 20f, 15f, color);
        v.FillRect(x - 60f, topY + 22f, 20f, 4f, mid);
        CraneLine(v, x, topY - 8f, boomX - 24f, boomY + 2f, color, 2.2f);
        v.Line(x + 4f, topY + 10f, boomX, boomY - 1.5f, Blend.WithAlpha(haze, 75), 1.8f);

        // Hoist cable and hook block.
        float hookX = boomX - 26f;
        float hookY = boomY + 8f;
        CraneLine(v, hookX, hookY, hookX, hookY + 54f, color, 2.2f);
        v.FillRect(hookX - 7f, hookY + 52f, 14f, 13f, v.DarkOutline);
        v.FillRect(hookX - 5f, hookY + 54f, 10f, 9f, color);
        v.FillRect(hookX - 5f, hookY + 54f, 10f, 3f, mid);
    }

    private static void CraneLine(View v, float x0, float y0, float x1, float y1, uint color, float width)
    {
        v.Line(x0, y0, x1, y1, v.DarkOutline, width + 2.8f);
        v.Line(x0, y0, x1, y1, color, width);
    }

    private static void DrawSea(View v, WelcomeSceneFrame frame, float light, float water)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float waterFactor = 0.35f + 0.65f * water;

        // Layered cel water bands with ordered-dither seams.
        v.FillRect(0f, HorizonY, 1494f, 50f, p.SeaSurface);
        FillDitherVertical(v, 0f, 520f, 1494f, 20f, p.SeaSurface, p.SeaMid);
        v.FillRect(0f, 540f, 1494f, 50f, p.SeaMid);
        FillDitherVertical(v, 0f, 590f, 1494f, 22f, p.SeaMid, p.SeaDeep);
        v.FillRect(0f, 612f, 1494f, 78f, p.SeaDeep);
        FillDitherVertical(v, 0f, 690f, 1494f, 22f, p.SeaDeep, p.SeaAbyss);
        v.FillRect(0f, 712f, 1494f, 112f, p.SeaAbyss);

        // Quiet calm pocket under the centered overlay stack.
        uint calm = Blend.WithAlpha(p.StackCalm, ToAlpha(88f + (24f * water)));
        StippleEllipse(v, 742f, 632f, 470f, 260f, calm, 0.42f);

        // Ink horizon contour with crisp broken rim glints.
        v.FillRect(0f, HorizonY - 1.5f, 1494f, 2.8f, v.DarkOutline);
        for (int i = 0; i < 24; i++)
        {
            float shimmer = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * 1.4f) + (i * 0.9f)) * 3f * water;
            float dashLen = 22f + ((i * 31) % 64);
            float dashX = ((i * 67) % 1494) + shimmer;
            uint glint = i % 3 == 0 ? p.HelmetLight : p.WaterRim;
            v.FillRect(
                dashX,
                HorizonY + 1.5f,
                dashLen,
                1.8f,
                Blend.WithAlpha(glint, ToAlpha((90f + ((i % 4) * 18f)) * waterFactor * (0.5f + (0.5f * light)))));
        }

        // Cool moon path broken into crisp dashes with dark troughs.
        for (int i = 0; i < 16; i++)
        {
            float u = i / 15f;
            float y = 478f + (u * u * 180f);
            float w = 14f + (u * 74f);
            float sway = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * 1.1f) + (i * 0.9f)) * 5f * water;
            float x = 205f - (w * 0.5f) + sway + ((i % 2 == 0) ? -3f : 3f);
            byte alpha = ToAlpha((100f - (u * 52f)) * waterFactor);
            v.FillRect(x + 3f, y + 2.4f, w * 0.72f, 1.8f, Blend.WithAlpha(p.SeaAbyss, ToAlpha(alpha * 0.75f)));
            uint dashColor = i % 4 == 0 ? p.BulbCore : p.HelmetLight;
            v.FillRect(x, y, w, 2.2f + (u * 1.6f), Blend.WithAlpha(dashColor, alpha));
            v.FillRect(x + (w * 0.18f), y + 3.7f, w * 0.40f, 1.5f, Blend.WithAlpha(p.WaterRim, ToAlpha(alpha * 0.6f)));
        }

        // Layered wave crests and dark trough bands, kept quiet across the stack pocket.
        for (int i = 0; i < 44; i++)
        {
            float y = 482f + ((i * 53) % 332);
            float x = -24f + ((i * 211) % 1520);
            float len = 44f + ((i * 83) % 150);
            if (y > 512f && y < 768f && x + len > 500f && x < 990f)
            {
                continue;
            }

            if (y > 720f && x + len > 880f)
            {
                continue;
            }

            float scale = 0.60f + (0.40f * water);
            float sway = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * (0.8f + ((i % 4) * 0.15f))) + (i * 0.7f)) * (3.2f + ((i % 3) * 1.6f)) * water;
            float yy = y + (frame.ReducedMotion || water <= 0.01f ? 0f : MathF.Sin((t * 0.6f) + i) * 1.2f * water);
            v.FillRect(x + sway + 4f, yy + 2.6f, len, 1.8f + ((i % 3) * 0.5f), Blend.WithAlpha(p.SeaAbyss, ToAlpha(140f * scale)));
            uint color = i % 5 == 0 ? p.HelmetLight : i % 3 == 0 ? p.BulbHalo : p.WaterRim;
            byte alpha = ToAlpha((118f + ((i % 4) * 22f)) * (0.5f + (0.5f * light)) * scale);
            v.FillRect(x + sway, yy, len * 0.72f, 1.6f + ((i % 2) * 0.6f), Blend.WithAlpha(color, alpha));
            v.FillRect(x + sway + (len * 0.78f), yy + 0.8f, len * 0.22f, 1.2f, Blend.WithAlpha(color, ToAlpha(alpha * 0.55f)));
        }
    }

    private static void DrawShip(View v, WelcomeSceneFrame frame, float light, float water, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float phase = Phase(frame, 4000) * MathF.Tau;
        float bob = frame.ReducedMotion ? 0f : MathF.Sin(phase) * 2.6f;
        float pitch = frame.ReducedMotion ? 0f : MathF.Sin(phase + 0.85f) * 1.1f;
        float flicker = frame.ReducedMotion ? 1f : 0.90f + (0.10f * MathF.Sin(t * 5.8f));
        float glow = (0.35f + 0.65f * light) * flicker;
        float waterFactor = 0.35f + 0.65f * water;

        // Warm cabin glow behind the lit boat.
        FillSkyGlow(v, 386f, 508f + bob, 128f, p.BulbHalo, 0.16f * glow);
        FillSkyGlow(v, 386f, 508f + bob, 58f, p.BulbAmber, 0.18f * glow);

        // Ship reflection on the open water, broken into crisp dashes.
        float reflectScale = waterFactor * (0.40f + 0.60f * light) * flicker;
        v.FillRect(304f, 566f + bob, 168f, 9f, Blend.WithAlpha(p.SkyTop, ToAlpha(92f * reflectScale)));
        for (int i = 0; i < 11; i++)
        {
            float y = 572f + (i * 8f);
            float w = 22f + (i * 5f);
            float sway = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * 1.0f) + (i * 0.8f)) * 4f * water;
            float x = 388f - (w * 0.5f) + ((i % 2 == 0) ? -3f : 4f) + sway;
            byte alpha = ToAlpha(MathF.Max(8f, (78f - (i * 5f)) * reflectScale));
            uint color = i < 5 ? p.Reflection : i < 8 ? p.BulbAmber : p.ShipTrim;
            v.FillRect(x + 3f, y + 2.6f, w * 0.86f, 1.8f, Blend.WithAlpha(p.SeaAbyss, ToAlpha(alpha * 0.7f)));
            v.FillRect(x, y, w, 2.6f, Blend.WithAlpha(color, alpha));
            v.FillRect(x + (w * 0.58f), y + 1.4f, w * 0.34f, 1.2f, Blend.WithAlpha(color, ToAlpha(alpha * 0.55f)));
        }

        // Wake and waterline foam as scalloped dashes.
        float wakeSway = frame.ReducedMotion || water <= 0.01f ? 0f : MathF.Sin((t * 1.1f) + 0.7f) * 4f * water;
        v.FillRect(246f + wakeSway, 565f + bob, 52f, 1.8f, Blend.WithAlpha(p.SeaAbyss, ToAlpha(135f * waterFactor)));
        v.FillRect(486f + wakeSway, 568f + bob, 46f, 1.8f, Blend.WithAlpha(p.SeaAbyss, ToAlpha(125f * waterFactor)));
        for (int k = 0; k < 4; k++)
        {
            float fw = 9f - (k * 1.0f);
            v.FillRect(242f + (k * 11f) + wakeSway, 562f + bob + ((k % 2) * 1.5f), fw, 2f, Blend.WithAlpha(p.HelmetLight, ToAlpha((92f - (k * 14f)) * waterFactor)));
            v.FillRect(486f + (k * 9.5f) + wakeSway, 565f + bob + ((k % 2) * 1.4f), fw, 1.8f, Blend.WithAlpha(p.WaterRim, ToAlpha((85f - (k * 14f)) * waterFactor)));
        }

        // Hull silhouette with clean dark outline.
        float lY = bob + Dip(pitch, 282f);
        float rY = bob + Dip(pitch, 496f);
        Span<ShapePoint> hull = stackalloc ShapePoint[7];
        hull[0] = v.Pt(280f, 528f + lY);
        hull[1] = v.Pt(474f, 531f + bob + Dip(pitch, 474f));
        hull[2] = v.Pt(502f, 540f + rY);
        hull[3] = v.Pt(484f, 566f + rY);
        hull[4] = v.Pt(296f, 566f + lY);
        hull[5] = v.Pt(276f, 548f + lY);
        hull[6] = v.Pt(278f, 536f + lY);
        v.Poly(v.DarkOutline, hull);

        hull[0] = v.Pt(288f, 534f + bob + Dip(pitch, 288f));
        hull[1] = v.Pt(470f, 536f + bob + Dip(pitch, 470f));
        hull[2] = v.Pt(492f, 542f + rY);
        hull[3] = v.Pt(478f, 560f + rY);
        hull[4] = v.Pt(300f, 560f + lY);
        hull[5] = v.Pt(284f, 546f + lY);
        hull[6] = v.Pt(286f, 539f + lY);
        v.Poly(p.ShipHull, hull);

        // Cel highlight band under the gunwale and lower hull shadow.
        Span<ShapePoint> band = stackalloc ShapePoint[4];
        band[0] = v.Pt(288f, 535f + bob + Dip(pitch, 288f));
        band[1] = v.Pt(470f, 537f + bob + Dip(pitch, 470f));
        band[2] = v.Pt(472f, 544f + bob + Dip(pitch, 472f));
        band[3] = v.Pt(290f, 542f + bob + Dip(pitch, 290f));
        v.Poly(Blend.Lerp(p.ShipHull, p.ShipCabin, 0.65f), band);
        Span<ShapePoint> lower = stackalloc ShapePoint[4];
        lower[0] = v.Pt(302f, 552f + lY);
        lower[1] = v.Pt(478f, 552f + rY);
        lower[2] = v.Pt(476f, 559f + rY);
        lower[3] = v.Pt(302f, 559f + lY);
        v.Poly(Blend.WithAlpha(p.SkyTop, 170), lower);
        FillDitherVertical(v, 304f, 545f + bob, 158f, 7f, Blend.Lerp(p.ShipHull, p.ShipCabin, 0.55f), Blend.Lerp(p.ShipHull, p.SkyTop, 0.55f));
        v.Line(292f, 536f + bob + Dip(pitch, 292f), 488f, 542f + bob + Dip(pitch, 488f), p.ShipTrim, 3.4f);
        uint hullHi = Blend.Lerp(p.ShipTrim, p.HelmetLight, 0.35f);
        v.Line(308f, 538.5f + bob + Dip(pitch, 308f), 352f, 539.5f + bob + Dip(pitch, 352f), Blend.WithAlpha(hullHi, 200), 1.6f);
        v.Line(404f, 541f + bob + Dip(pitch, 404f), 438f, 542f + bob + Dip(pitch, 438f), Blend.WithAlpha(hullHi, 170), 1.6f);

        // Cabin block with roof lip and glowing windows.
        v.FillRounded(344f, 486f + bob, 92f, 48f, 4f, v.DarkOutline);
        v.FillRounded(348f, 490f + bob, 84f, 42f, 3f, p.ShipCabin);
        v.FillRounded(351f, 492f + bob, 78f, 5f, 2f, Blend.Lerp(p.ShipCabin, p.Ultramarine, 0.55f));
        FillDitherVertical(v, 352f, 522f + bob, 76f, 7f, p.ShipCabin, Blend.Lerp(p.ShipCabin, p.SkyTop, 0.55f));
        v.FillRect(352f, 528f + bob, 76f, 4f, Blend.Lerp(p.ShipCabin, p.SkyTop, 0.60f));
        v.Line(342f, 490f + bob, 438f, 490f + bob, v.DarkOutline, 3.6f);
        v.Line(352f, 492.6f + bob, 428f, 492.6f + bob, Blend.WithAlpha(p.HelmetMid, 130), 1.5f);

        v.FillRounded(357f, 501f + bob, 30f, 23f, 3f, v.DarkOutline);
        v.FillRounded(360f, 504f + bob, 24f, 17f, 2f, Blend.Lerp(p.BulbAmber, p.ShipCabinLight, 0.35f + (0.25f * glow)));
        v.FillRect(370f, 504f + bob, 2.4f, 17f, Blend.WithAlpha(v.DarkOutline, 210));
        v.FillRect(362f, 507f + bob, 10f, 11f, Blend.WithAlpha(p.BulbCore, ToAlpha(150f + (90f * glow))));
        v.Line(362f, 506f + bob, 368f, 506f + bob, Blend.WithAlpha(0xFFFFFFFFu, 150), 1.4f);

        v.FillRounded(394f, 505f + bob, 26f, 17f, 3f, v.DarkOutline);
        v.FillRounded(397f, 508f + bob, 20f, 11f, 2f, Blend.Lerp(p.BulbAmber, p.BulbCore, 0.35f + (0.25f * glow)));

        // Funnel with a coral band.
        v.FillRounded(373f, 467f + bob, 24f, 27f, 3f, v.DarkOutline);
        v.FillRounded(378f, 471f + bob, 14f, 21f, 2f, p.ShipCabin);
        FillDitherVertical(v, 378f, 471f + bob, 6f, 21f, Blend.Lerp(p.ShipCabin, p.Ultramarine, 0.35f), p.ShipCabin);
        v.FillRect(377f, 478f + bob, 16f, 6f, Blend.WithAlpha(p.TentacleCoral, 235));
        v.FillRect(377f, 478f + bob, 16f, 1.8f, Blend.WithAlpha(p.TentacleCoralHi, 200));
        v.FillRect(376f, 470f + bob, 18f, 4f, p.SkyTop);

        // Mast, crossbar, stay, pennant and masthead lamp.
        v.Line(440f, 532f + bob, 440f, 452f + bob, v.DarkOutline, 5f);
        v.Line(440f, 530f + bob, 440f, 456f + bob, Blend.Lerp(p.ShipHull, p.ShipTrim, 0.50f), 2.4f);
        v.Line(422f, 478f + bob, 458f, 478f + bob, v.DarkOutline, 3.2f);
        v.Line(440f, 486f + bob, 488f, 538f + bob + Dip(pitch, 488f), Blend.WithAlpha(v.DarkOutline, 220), 2f);
        Span<ShapePoint> pennant = stackalloc ShapePoint[3];
        pennant[0] = v.Pt(440f, 452f + bob);
        pennant[1] = v.Pt(420f, 458f + bob);
        pennant[2] = v.Pt(440f, 465f + bob);
        v.Poly(p.ShipTrim, pennant);
        v.Line(438f, 455f + bob, 424f, 458f + bob, Blend.WithAlpha(p.HelmetLight, 170), 1.4f);
        v.FillCircle(440f, 449f + bob, 6f, v.DarkOutline);
        v.FillCircle(440f, 449f + bob, 4.2f, p.BulbAmber);
        v.FillCircle(439f, 448f + bob, 2.2f, p.BulbCore);

        // Restrained coal smoke puffs with cel rim and contour.
        float smokeBase = frame.ReducedMotion ? 0f : Phase(frame, 5200);
        for (int i = 0; i < 3; i++)
        {
            float u = frame.ReducedMotion || particles <= 0.01f
                ? 0.18f + (i * 0.24f)
                : (smokeBase + (i * 0.33f)) % 1f;
            float sx = 386f + (i * 15f) + (u * 34f);
            float sy = 458f - (u * 58f) + bob;
            float rx = 9f + (u * 16f);
            float fade = 1f - (u * 0.55f);
            byte alpha = ToAlpha(55f * fade * (0.45f + (0.55f * particles)));
            v.FillEllipse(sx, sy, rx + 1.6f, (rx * 0.62f) + 1.6f, Blend.WithAlpha(v.DarkOutline, ToAlpha(alpha * 0.65f)));
            v.FillEllipse(sx, sy, rx, rx * 0.62f, Blend.WithAlpha(p.HarborHaze, alpha));
            v.FillEllipse(sx - (rx * 0.24f), sy - (rx * 0.18f), rx * 0.46f, rx * 0.26f, Blend.WithAlpha(p.HelmetMid, ToAlpha(alpha * 0.65f)));
        }
    }

    private static float Dip(float pitch, float x) => pitch * ((x - 388f) / 100f);

    private static void DrawSignalBeam(View v, WelcomeSceneFrame frame, float light, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float flicker = frame.ReducedMotion ? 1f : 0.90f + (0.10f * MathF.Sin(t * 6.98f));
        float strength = (0.35f + 0.65f * light) * flicker;
        float sway = frame.ReducedMotion ? 0f : MathF.Sin(t * 2.6f) * 7f;

        FillSkyGlow(v, 1044f, 632f, 250f, p.BulbHalo, 0.20f * strength);
        FillSkyGlow(v, 1044f, 632f, 92f, p.BulbAmber, 0.32f * strength);
        FillSkyGlow(v, 1085f, 560f, 420f, p.BulbGlow, 0.055f * strength);

        const float ax = 1044f;
        const float ay = 632f;
        float fx1 = 762f + sway;
        float fy1 = 102f - (sway * 0.15f);
        float fx2 = 943f + (sway * 0.5f);
        const float fy2 = 40f;

        FillBeamTriangle(v, ax, ay, fx1, fy1, fx2, fy2, Blend.WithAlpha(p.BulbHalo, 72), 0.24f * strength);
        FillBeamTriangle(
            v,
            ax,
            ay,
            ax + ((fx1 - ax) * 0.78f),
            ay + ((fy1 - ay) * 0.78f),
            ax + ((fx2 - ax) * 0.78f),
            ay + ((fy2 - ay) * 0.78f),
            Blend.WithAlpha(p.BulbAmber, 94),
            0.34f * strength);
        FillBeamTriangle(
            v,
            ax,
            ay,
            ax + ((fx1 - ax) * 0.52f),
            ay + ((fy1 - ay) * 0.52f),
            ax + ((fx2 - ax) * 0.52f),
            ay + ((fy2 - ay) * 0.52f),
            Blend.WithAlpha(p.BulbCore, 112),
            0.46f * strength);

        if (!frame.ReducedMotion && particles > 0.01f)
        {
            float cx = (fx1 + fx2) * 0.5f;
            float cy = (fy1 + fy2) * 0.5f;
            for (int i = 0; i < 8; i++)
            {
                float along = 0.14f + (i * 0.095f);
                float jitter = MathF.Sin((i * 2.1f) + (t * 0.7f)) * (8f + (along * 34f));
                float bx = ax + ((cx - ax) * along) + jitter;
                float by = ay + ((cy - ay) * along) + (MathF.Cos((i * 1.7f) + (t * 0.5f)) * 6f);
                byte alpha = ToAlpha(34f * particles * strength);
                v.FillRect(bx, by, 2.6f, 2.6f, Blend.WithAlpha(p.BulbCore, alpha));
            }
        }
    }

    private static void FillBeamTriangle(View v, float ax, float ay, float x1, float y1, float x2, float y2, uint color, float density)
    {
        float clamped = Math.Clamp(density, 0f, 1f);
        if (clamped <= 0.001f)
        {
            return;
        }

        float minX = MathF.Min(ax, MathF.Min(x1, x2));
        float maxX = MathF.Max(ax, MathF.Max(x1, x2));
        float minY = MathF.Min(ay, MathF.Min(y1, y2));
        float maxY = MathF.Max(ay, MathF.Max(y1, y2));
        Rect bounds = v.R(minX, minY, maxX - minX, maxY - minY);
        int xStart = Math.Max(0, bounds.X);
        int xEnd = Math.Min(v.Canvas.Width, bounds.Right);
        int yStart = Math.Max(0, bounds.Y);
        int yEnd = Math.Min(v.Canvas.Height, bounds.Bottom);
        Span<uint> pixels = v.Canvas.Pixels;
        int canvasW = v.Canvas.Width;
        bool opaque = (color >> 24) == 0xFFu;
        for (int py = yStart; py < yEnd; py++)
        {
            float ry = v.RefY(py + 0.5f);
            int row = py * canvasW;
            for (int px = xStart; px < xEnd; px++)
            {
                if (!((Dither.Bayer4(px, py) + 0.5f) * 0.0625f < clamped))
                {
                    continue;
                }

                float rx = v.RefX(px + 0.5f);
                if (PointInTriangle(rx, ry, ax, ay, x1, y1, x2, y2))
                {
                    int index = row + px;
                    pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static bool PointInTriangle(float px, float py, float ax, float ay, float bx, float by, float cx, float cy)
    {
        float d1 = ((px - bx) * (ay - by)) - ((ax - bx) * (py - by));
        float d2 = ((px - cx) * (by - cy)) - ((bx - cx) * (py - cy));
        float d3 = ((px - ax) * (cy - ay)) - ((cx - ax) * (py - ay));
        bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
        bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(hasNeg && hasPos);
    }

    private static void DrawDock(View v, float light)
    {
        var p = Transmission01Palette.Default;
        uint ink = v.DarkOutline;
        uint quayBody = p.HarborSilhouette;
        uint quayHi = Blend.Lerp(p.HarborSilhouette, p.Cobalt, 0.35f);
        uint deckColor = Blend.Lerp(p.HarborSilhouette, p.Cobalt, 0.55f);

        Span<ShapePoint> quay = stackalloc ShapePoint[4];
        quay[0] = v.Pt(896f, 824f);
        quay[1] = v.Pt(962f, 744f);
        quay[2] = v.Pt(1494f, 732f);
        quay[3] = v.Pt(1494f, 824f);
        v.Poly(quayBody, quay);
        FillDitherVertical(v, 990f, 772f, 504f, 22f, quayHi, quayBody);
        v.FillRect(980f, 794f, 514f, 30f, quayBody);

        Span<ShapePoint> deck = stackalloc ShapePoint[4];
        deck[0] = v.Pt(962f, 744f);
        deck[1] = v.Pt(1494f, 732f);
        deck[2] = v.Pt(1494f, 748f);
        deck[3] = v.Pt(952f, 763f);
        v.Poly(deckColor, deck);
        v.Line(896f, 824f, 962f, 744f, ink, 3.6f);
        v.Line(962f, 744f, 1494f, 732f, ink, 3.4f);
        v.Line(962f, 747f, 1494f, 735f, Blend.WithAlpha(p.WaterRim, ToAlpha(120f + (52f * light))), 2.2f);
        v.Line(952f, 763f, 1494f, 748f, Blend.WithAlpha(ink, 225), 2.4f);

        for (int i = 0; i < 3; i++)
        {
            float yy = 792f + (i * 18f);
            v.Line(922f + (i * 28f), yy, 1494f, yy - 10f, Blend.WithAlpha(ink, 220), 3.2f);
            v.Line(922f + (i * 28f), yy - 1.6f, 1494f, yy - 11.6f, Blend.WithAlpha(p.Cobalt, 95), 1.6f);
        }

        for (int i = 0; i < 5; i++)
        {
            float xx = 1032f + (i * 102f);
            float top = 756f - (i * 2.2f);
            v.Line(xx, top, xx, 824f, Blend.WithAlpha(ink, 220), 3.0f);
            v.Line(xx + 1.8f, top, xx + 1.8f, 824f, Blend.WithAlpha(p.Cobalt, 105), 1.6f);
        }

        float spill = 0.35f + 0.65f * light;
        StippleRect(v, 978f, 746f, 160f, 6f, Blend.WithAlpha(p.BulbAmber, ToAlpha(64f * spill)), 0.36f, 0.14f);
        for (int i = 0; i < 5; i++)
        {
            float sw = 20f - (i * 2f);
            v.FillRect(978f + (i * 21f), 748f + (i % 2), sw, 2.2f, Blend.WithAlpha(p.BulbAmber, ToAlpha((110f - (i * 12f)) * spill)));
        }

        v.FillRect(1008f, 756f, 56f, 1.8f, Blend.WithAlpha(p.BulbHalo, ToAlpha(70f * spill)));
    }

    private void DrawMascot(View v, WelcomeSceneFrame frame)
    {
        float mascot = Math.Clamp(frame.Layers.Mascot, 0f, 1f);
        if (mascot <= 0.01f)
        {
            return;
        }

        Rect destination = v.R(740f, 102f, 960f, 640f);
        Rect keepOut = StackPixelRect(v.Canvas.Width, v.Canvas.Height);
        var scene = new MascotHiResScene(
            frame.MascotCandidate,
            frame.MascotState,
            frame.ReducedMotion ? 0f : frame.TimeMs / 1000f,
            LookX: -0.42f,
            LookY: 0.10f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        _mascot.Render(v.Canvas, scene, destination, keepOut);
    }

    private static void DrawConsole(View v, WelcomeSceneFrame frame, float light)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float flicker = frame.ReducedMotion ? 1f : 0.90f + (0.10f * MathF.Sin(t * 6.98f));
        float glow = (0.35f + 0.65f * light) * flicker;

        uint outline = v.DarkOutline;
        uint body = Blend.Lerp(p.SkyMid, p.Cobalt, 0.55f);
        uint bodyHi = Blend.Lerp(p.Cobalt, p.HelmetMid, 0.38f);
        uint bodyLo = Blend.Lerp(body, p.SeaAbyss, 0.50f);
        uint slot = Blend.Lerp(p.HelmetDark, p.HelmetMid, 0.42f);

        v.FillEllipse(1230f, 792f, 196f, 18f, Blend.WithAlpha(p.SeaAbyss, 170));

        // Console casing and warm rim.
        v.FillRounded(1052f, 682f, 356f, 112f, 16f, outline);
        v.FillRounded(1058f, 688f, 344f, 100f, 12f, body);
        v.FillRounded(1064f, 691f, 332f, 12f, 6f, bodyHi);
        FillDitherVertical(v, 1070f, 772f, 320f, 12f, body, bodyLo);
        v.FillRounded(1062f, 778f, 336f, 8f, 4f, Blend.WithAlpha(p.SeaAbyss, 130));
        v.Line(1070f, 692f, 1388f, 692f, Blend.WithAlpha(p.HelmetLight, 90), 2f);
        v.Line(1080f, 694.5f, 1168f, 694.5f, Blend.WithAlpha(p.HelmetLight, 140), 1.6f);

        // Inset panel face.
        v.FillRounded(1074f, 706f, 312f, 66f, 8f, p.HelmetDark);
        v.Line(1082f, 708f, 1378f, 708f, Blend.WithAlpha(p.Ultramarine, 190), 2f);

        // Speaker grille slots.
        for (int i = 0; i < 5; i++)
        {
            v.FillRounded(1090f, 714f + (i * 10.5f), 78f, 5.5f, 2.5f, slot);
        }

        // Warm backlit radio dial with ticks and needle.
        v.FillRounded(1186f, 711f, 122f, 50f, 7f, outline);
        v.FillRounded(1190f, 715f, 114f, 42f, 5f, p.HelmetGlass);
        uint dial = Blend.Lerp(p.HelmetGlass, p.BulbAmber, 0.50f);
        v.FillRounded(1196f, 720f, 102f, 32f, 5f, Blend.WithAlpha(dial, ToAlpha(150f + (90f * glow))));
        uint dialCore = Blend.Lerp(p.BulbAmber, p.BulbCore, 0.50f + (0.30f * glow));
        v.FillRounded(1206f, 726f, 74f, 18f, 4f, Blend.WithAlpha(dialCore, ToAlpha(160f + (90f * glow))));
        for (int i = 0; i < 6; i++)
        {
            float tx = 1204f + (i * 16f);
            v.FillRect(tx, 720f, 2f, 4.5f, Blend.WithAlpha(p.HelmetDark, 190));
            v.FillRect(tx, 747f, 2f, 4.5f, Blend.WithAlpha(p.HelmetDark, 190));
        }

        v.FillRect(1268f, 718f, 3f, 36f, p.TentacleCoral);
        v.FillRect(1266.5f, 716f, 6f, 5f, p.BulbCore);

        DrawKnob(v, 1348f, 728f, 14f, p, -1.57f);
        DrawKnob(v, 1348f, 760f, 10f, p, 0.3f);

        // Signal lamp bracket.
        v.Line(1086f, 688f, 1066f, 662f, outline, 11f);
        v.Line(1066f, 662f, 1056f, 646f, outline, 11f);
        v.Line(1086f, 688f, 1066f, 662f, p.Ultramarine, 5f);
        v.Line(1066f, 662f, 1056f, 646f, p.Ultramarine, 5f);
        v.FillCircle(1066f, 662f, 7f, outline);
        v.FillCircle(1066f, 662f, 4f, bodyHi);

        // Round warm signal lamp.
        float lampX = 1044f;
        float lampY = 632f;
        v.FillCircle(lampX, lampY, 26f, outline);
        v.FillCircle(lampX, lampY, 22f, p.SkyMid);
        v.FillCircle(lampX, lampY, 19f, p.Ultramarine);
        v.FillCircle(lampX, lampY, 15f, p.BulbRim);
        v.FillCircle(lampX, lampY, 12f, p.BulbAmber);
        v.FillCircle(lampX - 2f, lampY - 2f, 8f, p.BulbCore);
        v.FillEllipse(lampX - 5f, lampY - 5f, 3.2f, 2.4f, Blend.WithAlpha(0xFFFFFFFFu, 220));
    }

    private static void DrawKnob(View v, float cx, float cy, float radius, in Transmission01Palette p, float angle)
    {
        v.FillCircle(cx, cy, radius + 3f, v.DarkOutline);
        v.FillCircle(cx, cy, radius, Blend.Lerp(p.SkyDeep, p.Ultramarine, 0.55f));
        v.FillCircle(cx - (radius * 0.28f), cy - (radius * 0.30f), radius * 0.35f, Blend.WithAlpha(p.HelmetMid, 140));
        float dx = MathF.Cos(angle) * radius * 0.72f;
        float dy = MathF.Sin(angle) * radius * 0.72f;
        v.Line(cx, cy, cx + dx, cy + dy, p.TentacleGoldHi, MathF.Max(1.5f, radius * 0.18f));
    }

    private void DrawPost(View v, WelcomeSceneFrame frame, float light, float post)
    {
        Canvas canvas = v.Canvas;
        float bloomStrength = (0.30f + (post * 0.6f)) * MathF.Max(0.18f, light);
        if (_bloomScratch is null || _bloomScratch.Width != canvas.Width || _bloomScratch.Height != canvas.Height)
        {
            _bloomScratch = new Canvas(canvas.Width, canvas.Height);
        }

        int requiredRows = Math.Max(canvas.Width, canvas.Height);
        if (_bloomRows is null || _bloomRows.Length < requiredRows)
        {
            _bloomRows = new uint[requiredRows];
        }

        int radius = Math.Max(1, v.Sx(4f));
        Glow.Bloom(canvas, _bloomScratch, radius, 190, bloomStrength, _bloomRows);
        Grain.Apply(canvas, 0x54524E31u, 0.010f);
    }

    private readonly struct View
    {
        private readonly float _sx;
        private readonly float _sy;

        public View(Canvas canvas)
        {
            Canvas = canvas;
            _sx = canvas.Width / (float)ReferencePixelWidth;
            _sy = canvas.Height / (float)ReferencePixelHeight;
        }

        public Canvas Canvas { get; }

        public uint DarkOutline => 0xFF030B14u;

        public int Sx(float x) => (int)MathF.Round(x * _sx);

        public int Sy(float y) => (int)MathF.Round(y * _sy);

        public float RefX(float px) => px / _sx;

        public float RefY(float py) => py / _sy;

        public float ScaleWidth(float width) => MathF.Max(1f, width * ((_sx + _sy) * 0.5f));

        public ShapePoint Pt(float x, float y) => new(Sx(x), Sy(y));

        public Rect R(float x, float y, float width, float height)
        {
            int x0 = Sx(x);
            int y0 = Sy(y);
            int x1 = Sx(x + width);
            int y1 = Sy(y + height);
            return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        }

        public void FillRect(float x, float y, float width, float height, uint color) =>
            Shapes.FillRect(Canvas, R(x, y, width, height), color);

        public void FillRounded(float x, float y, float width, float height, float radius, uint color) =>
            Shapes.FillRoundedRect(
                Canvas,
                R(x, y, width, height),
                Math.Max(1, (int)MathF.Round(radius * ((_sx + _sy) * 0.5f))),
                color);

        public void Plot(float x, float y, uint color) => Canvas.Plot(Sx(x), Sy(y), color);

        public void Line(float x0, float y0, float x1, float y1, uint color, float width) =>
            Shapes.StrokeLine(Canvas, Pt(x0, y0), Pt(x1, y1), color, ScaleWidth(width));

        public void Poly(uint color, ReadOnlySpan<ShapePoint> points) =>
            Shapes.FillPolygon(Canvas, points, color);

        public void FillEllipse(float cx, float cy, float rx, float ry, uint color)
        {
            int pcx = Sx(cx);
            int pcy = Sy(cy);
            int prx = Math.Max(1, (int)MathF.Round(rx * _sx));
            int pry = Math.Max(1, (int)MathF.Round(ry * _sy));
            float invX = 1f / prx;
            float invY = 1f / pry;
            for (int y = pcy - pry; y <= pcy + pry; y++)
            {
                float dy = (y - pcy) * invY;
                float dy2 = dy * dy;
                if (dy2 > 1f)
                {
                    continue;
                }

                for (int x = pcx - prx; x <= pcx + prx; x++)
                {
                    float dx = (x - pcx) * invX;
                    if ((dx * dx) + dy2 <= 1f)
                    {
                        Canvas.Plot(x, y, color);
                    }
                }
            }
        }

        public void FillCircle(float cx, float cy, float radius, uint color) =>
            FillEllipse(cx, cy, radius, radius, color);
    }

    private static Rect ScaleCellRect(Rect reference, int cols, int rows) =>
        new(
            Math.Max(0, reference.X * cols / ReferenceCols),
            Math.Max(0, reference.Y * rows / ReferenceRows),
            Math.Max(1, reference.Width * cols / ReferenceCols),
            Math.Max(1, reference.Height * rows / ReferenceRows));
}
