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

        // Hard block-aligned cel bands joined by chunky ordered-dither seams.
        v.FillRect(0f, 0f, 1494f, 128f, top);
        FillBandSeam(v, 0f, 128f, 1494f, 12f, top, mid);
        v.FillRect(0f, 140f, 1494f, 116f, mid);
        FillBandSeam(v, 0f, 256f, 1494f, 12f, mid, p.SkyDeep);
        v.FillRect(0f, 268f, 1494f, 112f, p.SkyDeep);
        FillBandSeam(v, 0f, 380f, 1494f, 12f, p.SkyDeep, p.SkyHorizon);
        v.FillRect(0f, 392f, 1494f, 64f, p.SkyHorizon);
        FillBandSeam(v, 0f, 456f, 1494f, 12f, p.SkyHorizon, p.HarborHaze);
        v.FillRect(0f, 468f, 1494f, 16f, p.HarborHaze);

        // Slow drifting atmospheric bands, stepped on the pixel grid and frozen under reduced motion.
        float bandT = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        uint bandA = Blend.WithAlpha(p.HarborHaze, ToAlpha(56f + (28f * light)));
        uint bandB = Blend.WithAlpha(p.Cobalt, ToAlpha(56f + (28f * light)));
        for (int i = 0; i < 4; i++)
        {
            float bob = frame.ReducedMotion ? 0f : MathF.Sin((bandT / (16f + (i * 5f))) + (i * 1.7f)) * 5f;
            float slide = frame.ReducedMotion ? 0f : MathF.Sin((bandT / 21f) + (i * 2.3f)) * 26f;
            float bx = v.QuantizeX((i * 317f) - 40f + slide);
            float by = v.QuantizeY(96f + (i * 72f) + bob);
            float bh = i % 2 == 0 ? 8f : 12f;
            FillBlockDitherRect(v, bx, by, 280f + (i * 34f), bh, i % 2 == 0 ? bandA : bandB, 0.34f);
        }

        // Stepped halo pixels around the moon and the amber lamp, sparse on the block grid.
        float glow = 0.35f + 0.65f * light;
        FillBlockDitherEllipse(v, 192f, 136f, 96f, 96f, Blend.Lerp(p.SkyDeep, p.HarborHaze, 0.55f), 0.24f * glow);
        FillBlockDitherEllipse(v, 1140f, 500f, 170f, 150f, p.BulbHalo, 0.11f * glow);

        uint accent = Palette.ArgbOf(frame.Accent, 255);
        if (frame.Layers.Light > 0.01f && Blend.AlphaOf(accent) > 0)
        {
            FillBlockDitherRect(v, 1370f, 0f, 124f, 96f, accent, 0.16f * light);
        }
    }

    private static void DrawStars(View v, WelcomeSceneFrame frame, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        bool animate = !frame.ReducedMotion && particles > 0.01f;
        float visibility = 0.50f + 0.50f * particles;
        for (int i = 0; i < 44; i++)
        {
            float x = 24f + ((i * 197 + 37) % 1440);
            float y = 18f + ((i * 113 + 29) % 336);
            float twinkle = animate
                ? 0.50f + (0.50f * MathF.Sin((t * 1.2f) + (i * 1.37f)))
                : 0.60f;
            float level = twinkle * visibility;
            byte alpha = level > 0.72f ? (byte)240 : level > 0.38f ? (byte)168 : (byte)96;
            uint color = i % 5 == 0 ? p.HarborWindow : p.HelmetLight;
            uint star = Blend.WithAlpha(color, alpha);
            int col = v.BlockCol(x);
            int row = v.BlockRow(y);
            if (i % 7 == 0)
            {
                uint halo = Blend.WithAlpha(color, ToAlpha(alpha * 0.55f));
                v.FillBlockCell(col - 1, row, halo);
                v.FillBlockCell(col + 1, row, halo);
                v.FillBlockCell(col, row - 1, halo);
                v.FillBlockCell(col, row + 1, halo);
                v.FillBlockCell(col, row, star);
            }
            else
            {
                v.FillBlockCell(col, row, star);
            }
        }
    }

    private static void DrawMoonAndClouds(View v, WelcomeSceneFrame frame, float light, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float drift = !frame.ReducedMotion && particles > 0.01f ? particles : 0f;

        // Chunky cel moon: thick ink contour, offset shadow steps and block highlight dashes.
        uint ink = v.DarkOutline;
        uint moonLight = Blend.Lerp(p.HelmetLight, p.BulbCore, 0.45f + (0.15f * light));
        uint moonMid = Blend.Lerp(p.HelmetLight, p.Ultramarine, 0.30f);
        uint moonShade = Blend.Lerp(p.SkyHorizon, p.Ultramarine, 0.45f);
        uint moonCrater = Blend.Lerp(p.SkyHorizon, p.SkyDeep, 0.35f);
        v.FillCircle(192f, 136f, 50f, ink);
        v.FillCircle(192f, 136f, 44f, moonShade);
        v.FillCircle(186f, 130f, 35f, moonMid);
        v.FillCircle(181f, 126f, 27f, moonLight);
        v.FillEllipse(164f, 146f, 8f, 6f, moonCrater);
        v.FillEllipse(206f, 120f, 5f, 4f, moonCrater);
        v.FillEllipse(216f, 150f, 6f, 4f, moonShade);
        uint gleam = Blend.Lerp(p.BulbCore, 0xFFFFFFFFu, 0.30f);
        v.Line(160f, 116f, 176f, 103f, gleam, v.BlockRef);
        v.Line(178f, 102f, 194f, 98f, Blend.WithAlpha(gleam, 210), v.BlockRef);

        float c1 = v.QuantizeX(300f + (MathF.Sin((t / 13f) + 0.4f) * 10f * drift));
        float c2 = v.QuantizeX(520f + (MathF.Sin((t / 15f) + 1.9f) * 8f * drift));
        float c3 = v.QuantizeX(1120f + (MathF.Sin((t / 14f) + 3.1f) * 9f * drift));
        float c4 = v.QuantizeX(930f + (MathF.Sin((t / 16f) + 4.6f) * 7f * drift));
        DrawCloudBank(v, c1, 196f, 390f, 46f);
        DrawCloudBank(v, c2, 106f, 320f, 34f);
        DrawCloudBank(v, c3, 88f, 360f, 38f);
        DrawCloudBank(v, c4, 174f, 260f, 28f);
    }

    private static void DrawCloudBank(View v, float cx, float cy, float width, float height)
    {
        var p = Transmission01Palette.Default;
        uint rim = Blend.Lerp(p.HarborHaze, p.HelmetLight, 0.32f);
        uint body = Blend.Lerp(p.SkyDeep, p.HarborHaze, 0.52f);
        uint shade = Blend.Lerp(p.SkyMid, p.SkyDeep, 0.40f);
        uint deep = Blend.Lerp(p.SkyTop, p.SkyMid, 0.55f);
        uint outline = v.DarkOutline;
        float pad = v.BlockRef;
        int col0 = v.BlockCol(cx - (width * 0.54f)) - 1;
        int col1 = v.BlockColEnd(cx + (width * 0.54f)) + 1;
        int row0 = v.BlockRow(cy - (height * 0.86f)) - 1;
        int row1 = v.BlockRowEnd(cy + (height * 0.92f)) + 1;
        for (int row = row0; row <= row1; row++)
        {
            float refY = v.BlockCenterRefY(row);
            float dy = refY - cy;
            float yNorm = (dy + (0.68f * height)) / (1.15f * height);
            for (int col = col0; col <= col1; col++)
            {
                float refX = v.BlockCenterRefX(col);
                float dx = refX - cx;
                if (CloudUnion(dx, dy, pad, width, height) > 1f)
                {
                    continue;
                }

                if (CloudUnion(dx, dy, 0f, width, height) > 1f)
                {
                    v.FillBlockCell(col, row, outline);
                    continue;
                }

                float bayer = (Dither.Bayer4(col, row) + 0.5f) * 0.0625f;
                uint tone;
                if (yNorm < 0.12f)
                {
                    tone = Blend.Lerp(rim, p.HelmetLight, 0.40f);
                }
                else if (yNorm < 0.30f)
                {
                    tone = rim;
                }
                else if (yNorm < 0.36f)
                {
                    tone = (yNorm - 0.30f) / 0.06f > bayer ? body : rim;
                }
                else if (yNorm < 0.56f)
                {
                    tone = body;
                }
                else if (yNorm < 0.62f)
                {
                    tone = (yNorm - 0.56f) / 0.06f > bayer ? shade : body;
                }
                else if (yNorm < 0.80f)
                {
                    tone = shade;
                }
                else if (yNorm < 0.86f)
                {
                    tone = (yNorm - 0.80f) / 0.06f > bayer ? deep : shade;
                }
                else
                {
                    tone = deep;
                }

                v.FillBlockCell(col, row, tone);
            }
        }

        // Crisp chunky highlight dashes along the tallest lobes.
        uint glint = Blend.Lerp(p.HarborHaze, p.HelmetLight, 0.65f);
        float gy = cy - (height * 0.28f);
        v.Line(cx - (width * 0.18f), gy + (height * 0.04f), cx - (width * 0.06f), gy - (height * 0.04f), glint, v.BlockRef);
        v.Line(cx + (width * 0.08f), gy - (height * 0.04f), cx + (width * 0.18f), gy + (height * 0.04f), glint, v.BlockRef);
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

    private static void FillBandSeam(View v, float x, float y, float width, float height, uint top, uint bottom)
    {
        int col0 = v.BlockCol(x);
        int col1 = v.BlockColEnd(x + width);
        int row0 = v.BlockRow(y);
        int row1 = v.BlockRowEnd(y + height);
        int rows = Math.Max(1, row1 - row0);
        for (int row = row0; row < row1; row++)
        {
            float t = (row - row0 + 0.5f) / rows;
            for (int col = col0; col < col1; col++)
            {
                float threshold = (Dither.Bayer4(col, row) + 0.5f) * 0.0625f;
                v.FillBlockCell(col, row, t > threshold ? bottom : top);
            }
        }
    }

    private static void FillBlockDitherRect(View v, float x, float y, float width, float height, uint color, float density)
    {
        float clamped = Math.Clamp(density, 0f, 1f);
        if (clamped <= 0.001f || (color >> 24) == 0u)
        {
            return;
        }

        int col0 = v.BlockCol(x);
        int col1 = v.BlockColEnd(x + width);
        int row0 = v.BlockRow(y);
        int row1 = v.BlockRowEnd(y + height);
        int cols = Math.Max(1, col1 - col0);
        for (int row = row0; row < row1; row++)
        {
            for (int col = col0; col < col1; col++)
            {
                float u = (col - col0 + 0.5f) / cols;
                float taper = MathF.Min(1f, MathF.Min(u, 1f - u) * 5f);
                if ((Dither.Bayer4(col, row) + 0.5f) * 0.0625f < clamped * taper)
                {
                    v.FillBlockCell(col, row, color);
                }
            }
        }
    }

    private static void FillBlockDitherGradientRect(
        View v,
        float x,
        float y,
        float width,
        float height,
        uint color,
        float densityTop,
        float densityBottom)
    {
        if ((color >> 24) == 0u)
        {
            return;
        }

        int col0 = v.BlockCol(x);
        int col1 = v.BlockColEnd(x + width);
        int row0 = v.BlockRow(y);
        int row1 = v.BlockRowEnd(y + height);
        int rows = Math.Max(1, row1 - row0);
        for (int row = row0; row < row1; row++)
        {
            float t = (row - row0 + 0.5f) / rows;
            float density = Math.Clamp(densityTop + ((densityBottom - densityTop) * t), 0f, 1f);
            if (density <= 0.001f)
            {
                continue;
            }

            for (int col = col0; col < col1; col++)
            {
                if ((Dither.Bayer4(col, row) + 0.5f) * 0.0625f < density)
                {
                    v.FillBlockCell(col, row, color);
                }
            }
        }
    }

    private static void FillBlockDitherEllipse(View v, float cx, float cy, float rx, float ry, uint color, float density)
    {
        float clamped = Math.Clamp(density, 0f, 1f);
        if (clamped <= 0.001f || (color >> 24) == 0u || rx <= 0f || ry <= 0f)
        {
            return;
        }

        int col0 = v.BlockCol(cx - rx);
        int col1 = v.BlockCol(cx + rx);
        int row0 = v.BlockRow(cy - ry);
        int row1 = v.BlockRow(cy + ry);
        float invX = 1f / rx;
        float invY = 1f / ry;
        for (int row = row0; row <= row1; row++)
        {
            float dy = (v.BlockCenterRefY(row) - cy) * invY;
            float dy2 = dy * dy;
            if (dy2 > 1f)
            {
                continue;
            }

            for (int col = col0; col <= col1; col++)
            {
                float dx = (v.BlockCenterRefX(col) - cx) * invX;
                float d2 = (dx * dx) + dy2;
                if (d2 > 1f)
                {
                    continue;
                }

                float radial = 0.35f + (0.65f * (1f - d2));
                if ((Dither.Bayer4(col, row) + 0.5f) * 0.0625f < clamped * radial)
                {
                    v.FillBlockCell(col, row, color);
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
        uint rim = Blend.Lerp(p.HarborHaze, p.SkyMid, 0.25f);
        float qb = v.BlockRef;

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
        v.Line(4f, 449f, 76f, 441.5f, rim, qb);
        v.Line(84f, 442f, 236f, 448f, rim, qb);
        v.Line(604f, 462f, 996f, 461f, Blend.WithAlpha(rim, 200), qb);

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
        v.Line(28f, 436f, 70f, 425.5f, rim, qb);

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
        v.Line(152f, 442f, 202f, 429.5f, rim, qb);

        v.FillRect(400f, 452f, 142f, 20f, body);
        v.FillRect(400f, 452f, 142f, 8f, upper);
        FillBandSeam(v, 400f, 460f, 142f, 8f, upper, body);
        v.Line(400f, 452f, 542f, 452f, ink, 3.2f);
        v.Line(400f, 468f, 542f, 468f, ink, 3.2f);
        v.Line(408f, 456f, 470f, 456f, rim, qb);
        v.FillFramedRect(426f, 440f, 20f, 20f, upper, ink);

        uint nearCrane = Blend.Lerp(p.HarborSilhouette, p.SkyTop, 0.15f);
        uint farCrane = Blend.Lerp(p.HarborSilhouette, p.SkyMid, 0.32f);
        DrawCrane(v, 104f, 330f, 318f, 286f, nearCrane, p.HarborHaze);
        DrawCrane(v, 224f, 366f, 388f, 336f, farCrane, p.HarborHaze);

        FillBlockDitherGradientRect(
            v,
            0f,
            436f,
            1494f,
            40f,
            Blend.WithAlpha(p.HarborHaze, ToAlpha(74f + (40f * light))),
            0.42f,
            0.08f);

        for (int i = 0; i < 7; i++)
        {
            float wx = 38f + ((i * 53) % 230);
            float wy = 444f + ((i * 17) % 16);
            float twinkle = animate
                ? 0.50f + (0.50f * MathF.Sin((t * 2.7f) + (i * 1.1f)))
                : 0.62f;
            byte alpha = twinkle > 0.70f ? (byte)230 : twinkle > 0.45f ? (byte)175 : (byte)120;
            uint color = i % 3 == 0 ? p.BulbCore : p.HarborWindow;
            int col = v.BlockCol(wx);
            int row = v.BlockRow(wy);
            v.FillBlockCell(col, row, ink);
            v.FillBlockCell(col, row - 1, Blend.WithAlpha(color, alpha));
            if (i % 4 == 0)
            {
                v.FillBlockCell(col + 1, row - 1, Blend.WithAlpha(color, alpha));
            }
        }
    }

    private static void DrawCrane(View v, float x, float topY, float boomX, float boomY, uint color, uint haze)
    {
        uint ink = v.DarkOutline;
        uint mid = Blend.Lerp(color, haze, 0.35f);
        uint hi = Blend.Lerp(color, haze, 0.65f);
        float qb = v.BlockRef;

        // Base tower, A-frame braces and cab, stamped as chunky ink-rimmed blocks.
        CraneLine(v, x, HorizonY + 2f, x, topY, color, 7f);
        CraneLine(v, x - 13f, HorizonY + 2f, x, topY + 40f, color, 3.4f);
        CraneLine(v, x + 13f, HorizonY + 2f, x, topY + 40f, color, 3.4f);
        CraneLine(v, x - 5f, topY + 58f, x + 5f, topY + 92f, color, 2.4f);
        CraneLine(v, x + 5f, topY + 58f, x - 5f, topY + 92f, color, 2.4f);

        v.FillFramedRect(x - 10f, topY + 8f, 30f, 20f, color, ink);
        int cabCol = v.BlockCol(x - 10f);
        int cabRow = v.BlockRow(topY + 8f);
        int cabCols = v.BlockColEnd(x + 20f) - cabCol;
        int cabRows = v.BlockRowEnd(topY + 28f) - cabRow;
        if (cabCols > 2 && cabRows > 2)
        {
            v.FillBlockSpan(cabCol + 1, cabRow + 1, cabCols - 2, 1, mid);
            v.FillBlockSpan(cabCol + 1, cabRow + 2, Math.Min(2, Math.Max(1, cabCols - 2)), 1, hi);
        }

        // Counter-jib, main boom, stay and counterweight.
        CraneLine(v, x - 4f, topY + 12f, x - 50f, topY + 26f, color, 5f);
        CraneLine(v, x + 4f, topY + 10f, boomX, boomY, color, 6f);
        v.Line(x + 4f, topY + 8.6f, boomX - 2f, boomY - 1.4f, hi, qb);
        v.FillFramedRect(x - 62f, topY + 20f, 24f, 19f, color, ink);
        int cwCol = v.BlockCol(x - 62f);
        int cwRow = v.BlockRow(topY + 20f);
        int cwCols = v.BlockColEnd(x - 38f) - cwCol;
        int cwRows = v.BlockRowEnd(topY + 39f) - cwRow;
        if (cwCols > 2 && cwRows > 2)
        {
            v.FillBlockSpan(cwCol + 1, cwRow + 1, cwCols - 2, 1, mid);
        }

        CraneLine(v, x, topY - 8f, boomX - 24f, boomY + 2f, color, 2.2f);
        v.Line(x + 4f, topY + 10f, boomX, boomY - 1.5f, Blend.WithAlpha(haze, 130), qb);

        // Hoist cable and hook block.
        float hookX = boomX - 26f;
        float hookY = boomY + 8f;
        CraneLine(v, hookX, hookY, hookX, hookY + 54f, color, 2.2f);
        v.FillFramedRect(hookX - 7f, hookY + 52f, 14f, 13f, color, ink);
        int hookCol = v.BlockCol(hookX - 7f);
        int hookRow = v.BlockRow(hookY + 52f);
        int hookCols = v.BlockColEnd(hookX + 7f) - hookCol;
        int hookRows = v.BlockRowEnd(hookY + 65f) - hookRow;
        if (hookCols > 2 && hookRows > 2)
        {
            v.FillBlockSpan(hookCol + 1, hookRow + 1, hookCols - 2, 1, mid);
        }
    }

    private static void CraneLine(View v, float x0, float y0, float x1, float y1, uint color, float width)
    {
        v.Line(x0, y0, x1, y1, v.DarkOutline, width + (v.BlockRef * 2.4f));
        v.Line(x0, y0, x1, y1, color, width);
    }

    private static void DrawSea(View v, WelcomeSceneFrame frame, float light, float water)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float waterFactor = 0.35f + 0.65f * water;
        float qb = v.BlockRef;

        // Hard block-aligned cel water bands with ordered-dither seams.
        v.FillRect(0f, 468f, 1494f, 52f, p.SeaSurface);
        FillBandSeam(v, 0f, 520f, 1494f, 12f, p.SeaSurface, p.SeaMid);
        v.FillRect(0f, 532f, 1494f, 60f, p.SeaMid);
        FillBandSeam(v, 0f, 592f, 1494f, 12f, p.SeaMid, p.SeaDeep);
        v.FillRect(0f, 604f, 1494f, 92f, p.SeaDeep);
        FillBandSeam(v, 0f, 696f, 1494f, 12f, p.SeaDeep, p.SeaAbyss);
        v.FillRect(0f, 708f, 1494f, 116f, p.SeaAbyss);

        // Quiet calm pocket under the centered overlay stack, chunky ordered-dither blocks.
        uint calm = Blend.WithAlpha(p.StackCalm, ToAlpha(88f + (24f * water)));
        FillBlockDitherEllipse(v, 742f, 632f, 470f, 260f, calm, 0.34f);

        // Ink horizon contour with crisp block rim glints.
        uint ink = v.DarkOutline;
        v.FillRect(0f, 468f, 1494f, 4f, ink);
        for (int i = 0; i < 24; i++)
        {
            float shimmer = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * 1.4f) + (i * 0.9f)) * 3f * water;
            float dashLen = 22f + ((i * 31) % 64);
            float dashX = v.QuantizeX(((i * 67) % 1494) + shimmer);
            byte alpha = ToAlpha((105f + ((i % 4) * 20f)) * waterFactor * (0.5f + (0.5f * light)));
            uint glint = i % 3 == 0 ? p.HelmetLight : p.WaterRim;
            v.FillRect(dashX, 472f, dashLen, qb, Blend.WithAlpha(glint, alpha));
        }

        // Cool moon path broken into chunky block dashes with dark troughs.
        for (int i = 0; i < 16; i++)
        {
            float u = i / 15f;
            float y = 478f + (u * u * 180f);
            float w = 14f + (u * 74f);
            float sway = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * 1.1f) + (i * 0.9f)) * 5f * water;
            float x = v.QuantizeX(205f - (w * 0.5f) + sway + ((i % 2 == 0) ? -3f : 3f));
            float yy = v.QuantizeY(y);
            byte alpha = ToAlpha((118f - (u * 58f)) * waterFactor);
            v.FillRect(x + 4f, yy + qb, w * 0.72f, qb, Blend.WithAlpha(p.SeaAbyss, ToAlpha(MathF.Max(50f, alpha * 0.8f))));
            uint dashColor = i % 4 == 0 ? p.BulbCore : p.HelmetLight;
            v.FillRect(x, yy, w, qb, Blend.WithAlpha(dashColor, alpha));
            v.FillRect(x + (w * 0.18f), yy + qb, w * 0.40f, qb, Blend.WithAlpha(p.WaterRim, ToAlpha(alpha * 0.65f)));
        }

        // Layered block wave crests and dark trough rows, kept quiet across the stack pocket.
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
            float bobY = frame.ReducedMotion || water <= 0.01f ? 0f : MathF.Sin((t * 0.6f) + i) * 1.2f * water;
            float sx = v.QuantizeX(x + sway);
            float yy = v.QuantizeY(y + bobY);
            v.FillRect(sx + 4f, yy + qb, len, qb, Blend.WithAlpha(p.SeaAbyss, ToAlpha(170f * scale)));
            uint color = i % 5 == 0 ? p.HelmetLight : i % 3 == 0 ? p.BulbHalo : p.WaterRim;
            byte alpha = ToAlpha((155f + ((i % 4) * 25f)) * (0.5f + (0.5f * light)) * scale);
            v.FillRect(sx, yy, len * 0.72f, qb, Blend.WithAlpha(color, alpha));
            v.FillRect(sx + (len * 0.78f), yy, len * 0.22f, qb, Blend.WithAlpha(color, ToAlpha(alpha * 0.6f)));
            if (i % 6 == 0)
            {
                v.FillRect(sx + (len * 0.18f), yy - qb, len * 0.34f, qb, Blend.WithAlpha(p.HelmetLight, alpha));
            }
        }
    }

    private static void DrawShip(View v, WelcomeSceneFrame frame, float light, float water, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float phase = Phase(frame, 4000) * MathF.Tau;
        float bob = frame.ReducedMotion ? 0f : v.QuantizeY(MathF.Sin(phase) * 2.6f);
        float pitch = frame.ReducedMotion ? 0f : MathF.Sin(phase + 0.85f) * 1.1f;
        float flickerWave = frame.ReducedMotion ? 0f : MathF.Sin(t * 5.8f);
        float flicker = frame.ReducedMotion ? 1f : flickerWave > 0.33f ? 1f : flickerWave > -0.33f ? 0.96f : 0.90f;
        float glow = (0.35f + 0.65f * light) * flicker;
        float glowStep = glow > 0.78f ? 1f : glow > 0.52f ? 0.75f : 0.5f;
        float waterFactor = 0.35f + 0.65f * water;
        float qb = v.BlockRef;
        uint ink = v.DarkOutline;

        // Warm stepped halo behind the lit boat, ordered-dithered on the block grid.
        FillBlockDitherEllipse(v, 386f, 508f + bob, 132f, 92f, Blend.WithAlpha(p.BulbAmber, ToAlpha(94f * glow)), 0.26f);
        FillBlockDitherEllipse(v, 386f, 508f + bob, 62f, 46f, Blend.WithAlpha(p.BulbCore, ToAlpha(110f * glow)), 0.34f);

        // Ship reflection on the open water, broken into chunky block dashes.
        float reflectScale = waterFactor * (0.40f + 0.60f * light) * flicker;
        v.FillRect(304f, 564f + bob, 168f, qb, Blend.WithAlpha(p.SkyTop, ToAlpha(100f * reflectScale)));
        for (int i = 0; i < 11; i++)
        {
            float y = 572f + (i * 8f);
            float w = 22f + (i * 5f);
            float sway = frame.ReducedMotion || water <= 0.01f
                ? 0f
                : MathF.Sin((t * 1.0f) + (i * 0.8f)) * 4f * water;
            float x = v.QuantizeX(388f - (w * 0.5f) + ((i % 2 == 0) ? -3f : 4f) + sway);
            float yy = v.QuantizeY(y);
            byte alpha = ToAlpha(MathF.Max(14f, (96f - (i * 6f)) * reflectScale));
            uint color = i < 5 ? p.Reflection : i < 8 ? p.BulbAmber : p.ShipTrim;
            v.FillRect(x + 4f, yy + qb, w * 0.86f, qb, Blend.WithAlpha(p.SeaAbyss, ToAlpha(alpha * 0.75f)));
            v.FillRect(x, yy, w, qb, Blend.WithAlpha(color, alpha));
            v.FillRect(x + (w * 0.58f), yy, w * 0.34f, qb, Blend.WithAlpha(color, ToAlpha(alpha * 0.65f)));
        }

        // Wake and waterline foam as chunky scalloped block dashes.
        float wakeSway = frame.ReducedMotion || water <= 0.01f ? 0f : v.QuantizeX(MathF.Sin((t * 1.1f) + 0.7f) * 4f * water);
        v.FillRect(246f + wakeSway, v.QuantizeY(565f + bob), 52f, qb, Blend.WithAlpha(p.SeaAbyss, ToAlpha(150f * waterFactor)));
        v.FillRect(486f + wakeSway, v.QuantizeY(568f + bob), 46f, qb, Blend.WithAlpha(p.SeaAbyss, ToAlpha(140f * waterFactor)));
        for (int k = 0; k < 4; k++)
        {
            float fw = 9f - k;
            float fy = v.QuantizeY(562f + bob + ((k % 2) * qb));
            v.FillRect(242f + (k * 11f) + wakeSway, fy, fw, qb, Blend.WithAlpha(p.HelmetLight, ToAlpha((115f - (k * 16f)) * waterFactor)));
            v.FillRect(486f + (k * 9.5f) + wakeSway, fy + qb, fw, qb, Blend.WithAlpha(p.WaterRim, ToAlpha((105f - (k * 16f)) * waterFactor)));
        }

        // Hull silhouette with thick dark ink contour.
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
        v.Poly(ink, hull);

        hull[0] = v.Pt(288f, 534f + bob + Dip(pitch, 288f));
        hull[1] = v.Pt(470f, 536f + bob + Dip(pitch, 470f));
        hull[2] = v.Pt(492f, 542f + rY);
        hull[3] = v.Pt(478f, 560f + rY);
        hull[4] = v.Pt(300f, 560f + lY);
        hull[5] = v.Pt(284f, 546f + lY);
        hull[6] = v.Pt(286f, 539f + lY);
        v.Poly(p.ShipHull, hull);

        // Cel highlight band under the gunwale and hard lower hull shadow.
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
        v.Poly(Blend.Lerp(p.ShipHull, p.SkyTop, 0.55f), lower);
        v.Line(292f, 536f + bob + Dip(pitch, 292f), 488f, 542f + bob + Dip(pitch, 488f), p.ShipTrim, 3.4f);
        uint hullHi = Blend.Lerp(p.ShipTrim, p.HelmetLight, 0.35f);
        v.Line(308f, 538.5f + bob + Dip(pitch, 308f), 352f, 539.5f + bob + Dip(pitch, 352f), hullHi, qb);
        v.Line(404f, 541f + bob + Dip(pitch, 404f), 438f, 542f + bob + Dip(pitch, 438f), hullHi, qb);

        // Cabin block with thick ink frame, hard bands and glowing block windows.
        v.FillFramedRounded(344f, 486f + bob, 92f, 48f, 4f, p.ShipCabin, ink);
        int cabinCol = v.BlockCol(344f);
        int cabinRow = v.BlockRow(486f + bob);
        int cabinCols = v.BlockColEnd(436f) - cabinCol;
        int cabinRows = v.BlockRowEnd(534f + bob) - cabinRow;
        if (cabinCols > 4 && cabinRows > 4)
        {
            v.FillBlockSpan(cabinCol + 1, cabinRow + 1, cabinCols - 2, 1, Blend.Lerp(p.ShipCabin, p.Ultramarine, 0.55f));
            v.FillBlockSpan(cabinCol + 1, cabinRow + 1, Math.Min(4, cabinCols - 2), 1, Blend.Lerp(p.ShipCabinLight, p.Ultramarine, 0.35f));
            v.FillBlockSpan(cabinCol + 1, cabinRow + cabinRows - 2, cabinCols - 2, 1, Blend.Lerp(p.ShipCabin, p.SkyTop, 0.60f));
        }

        uint windowFill = Blend.Lerp(p.BulbAmber, p.ShipCabinLight, 0.35f + (0.30f * glowStep));
        v.FillFramedRounded(357f, 501f + bob, 30f, 23f, 3f, windowFill, ink);
        int winCol = v.BlockCol(357f);
        int winRow = v.BlockRow(501f + bob);
        int winCols = v.BlockColEnd(387f) - winCol;
        int winRows = v.BlockRowEnd(524f + bob) - winRow;
        if (winCols > 4 && winRows > 4)
        {
            v.FillBlockSpan(winCol + (winCols / 2), winRow + 1, 1, winRows - 2, ink);
            v.FillBlockSpan(winCol + 1, winRow + 1, 2, 2, Blend.Lerp(p.BulbCore, 0xFFFFFFFFu, 0.25f));
        }

        uint secondFill = Blend.Lerp(p.BulbAmber, p.BulbCore, 0.35f + (0.30f * glowStep));
        v.FillFramedRounded(394f, 505f + bob, 26f, 17f, 3f, secondFill, ink);

        // Funnel block with a coral band.
        v.FillFramedRounded(373f, 467f + bob, 24f, 27f, 3f, p.ShipCabin, ink);
        int funnelCol = v.BlockCol(373f);
        int funnelRow = v.BlockRow(467f + bob);
        int funnelCols = v.BlockColEnd(397f) - funnelCol;
        int funnelRows = v.BlockRowEnd(494f + bob) - funnelRow;
        if (funnelCols > 2 && funnelRows > 4)
        {
            v.FillBlockSpan(funnelCol + 1, funnelRow + 1, funnelCols - 2, 1, p.SkyTop);
            int coralRow = funnelRow + (funnelRows / 2);
            int coralRows = Math.Min(2, funnelRows - (coralRow - funnelRow) - 1);
            if (coralRows > 0)
            {
                v.FillBlockSpan(funnelCol + 1, coralRow, funnelCols - 2, coralRows, Blend.WithAlpha(p.TentacleCoral, 235));
                v.FillBlockSpan(funnelCol + 1, coralRow, funnelCols - 2, 1, Blend.WithAlpha(p.TentacleCoralHi, 220));
            }
        }

        // Mast, crossbar, stay, pennant and masthead lamp.
        v.Line(440f, 532f + bob, 440f, 452f + bob, ink, 5f + (2f * qb));
        v.Line(440f, 530f + bob, 440f, 456f + bob, Blend.Lerp(p.ShipHull, p.ShipTrim, 0.50f), 2.4f);
        v.Line(422f, 478f + bob, 458f, 478f + bob, ink, 3.2f);
        v.Line(440f, 486f + bob, 488f, 538f + bob + Dip(pitch, 488f), Blend.WithAlpha(ink, 220), 2f);
        Span<ShapePoint> pennant = stackalloc ShapePoint[3];
        pennant[0] = v.Pt(440f, 452f + bob);
        pennant[1] = v.Pt(420f, 458f + bob);
        pennant[2] = v.Pt(440f, 465f + bob);
        v.Poly(p.ShipTrim, pennant);
        v.Line(438f, 455f + bob, 424f, 458f + bob, Blend.WithAlpha(p.HelmetLight, 180), qb);
        v.FillCircle(440f, 449f + bob, 8f, ink);
        v.FillCircle(440f, 449f + bob, 4.5f, p.BulbAmber);
        v.FillBlockCell(v.BlockCol(438f), v.BlockRow(446f + bob), p.BulbCore);

        // Restrained coal smoke puffs as stepped translucent block clouds.
        float smokeBase = frame.ReducedMotion ? 0f : Phase(frame, 5200);
        for (int i = 0; i < 3; i++)
        {
            float u = frame.ReducedMotion || particles <= 0.01f
                ? 0.18f + (i * 0.24f)
                : (smokeBase + (i * 0.33f)) % 1f;
            float sx = v.QuantizeX(386f + (i * 15f) + (u * 34f));
            float sy = v.QuantizeY(458f - (u * 58f) + bob);
            float rx = 9f + (u * 16f);
            byte fade = u < 0.45f ? (byte)170 : u < 0.72f ? (byte)120 : (byte)78;
            byte alpha = ToAlpha(fade * (0.45f + (0.55f * particles)));
            v.FillCircle(sx, sy, rx + qb, Blend.WithAlpha(ink, ToAlpha(alpha * 0.75f)));
            v.FillCircle(sx, sy, rx, Blend.WithAlpha(p.HarborHaze, alpha));
            v.FillCircle(sx - (rx * 0.24f), sy - (rx * 0.18f), rx * 0.46f, Blend.WithAlpha(p.HelmetMid, ToAlpha(alpha * 0.75f)));
        }
    }

    private static float Dip(float pitch, float x) => pitch * ((x - 388f) / 100f);

    private static void DrawSignalBeam(View v, WelcomeSceneFrame frame, float light, float particles)
    {
        var p = Transmission01Palette.Default;
        float t = frame.ReducedMotion ? 0f : frame.TimeMs / 1000f;
        float flickerWave = frame.ReducedMotion ? 0f : MathF.Sin(t * 6.98f);
        float flicker = frame.ReducedMotion ? 1f : flickerWave > 0.33f ? 1f : flickerWave > -0.33f ? 0.95f : 0.90f;
        float strength = (0.35f + 0.65f * light) * flicker;
        float sway = frame.ReducedMotion ? 0f : v.QuantizeX(MathF.Sin(t * 2.6f) * 7f);

        // Stepped ordered-dither halo blocks around the signal lamp.
        FillBlockDitherEllipse(v, 1085f, 560f, 210f, 200f, Blend.WithAlpha(p.BulbGlow, ToAlpha(70f * strength)), 0.10f);
        FillBlockDitherEllipse(v, 1044f, 632f, 92f, 90f, Blend.WithAlpha(p.BulbAmber, ToAlpha(95f * strength)), 0.24f);
        FillBlockDitherEllipse(v, 1044f, 632f, 46f, 44f, Blend.WithAlpha(p.BulbCore, ToAlpha(120f * strength)), 0.30f);

        const float ax = 1044f;
        const float ay = 632f;
        float fx1 = 762f + sway;
        float fy1 = 102f - (sway * 0.15f);
        float fx2 = 943f + (sway * 0.5f);
        const float fy2 = 40f;

        byte outerA = ToAlpha(64f + (56f * strength));
        byte midA = ToAlpha(96f + (64f * strength));
        byte coreA = ToAlpha(130f + (70f * strength));
        FillBeamTriangle(
            v,
            ax,
            ay,
            fx1,
            fy1,
            fx2,
            fy2,
            Blend.WithAlpha(p.BulbHalo, outerA),
            0.45f + (0.35f * strength));
        FillBeamTriangle(
            v,
            ax,
            ay,
            ax + ((fx1 - ax) * 0.78f),
            ay + ((fy1 - ay) * 0.78f),
            ax + ((fx2 - ax) * 0.78f),
            ay + ((fy2 - ay) * 0.78f),
            Blend.WithAlpha(p.BulbAmber, midA),
            0.65f + (0.28f * strength));
        FillBeamTriangle(
            v,
            ax,
            ay,
            ax + ((fx1 - ax) * 0.52f),
            ay + ((fy1 - ay) * 0.52f),
            ax + ((fx2 - ax) * 0.52f),
            ay + ((fy2 - ay) * 0.52f),
            Blend.WithAlpha(p.BulbCore, coreA),
            0.80f + (0.20f * strength));

        if (!frame.ReducedMotion && particles > 0.01f)
        {
            float cx = (fx1 + fx2) * 0.5f;
            float cy = (fy1 + fy2) * 0.5f;
            for (int i = 0; i < 8; i++)
            {
                float along = 0.14f + (i * 0.095f);
                float jitter = MathF.Sin((i * 2.1f) + (t * 0.7f)) * (8f + (along * 34f));
                float bx = v.QuantizeX(ax + ((cx - ax) * along) + jitter);
                float by = v.QuantizeY(ay + ((cy - ay) * along) + (MathF.Cos((i * 1.7f) + (t * 0.5f)) * 6f));
                byte alpha = ToAlpha(78f * particles * strength);
                v.FillBlockCell(v.BlockCol(bx), v.BlockRow(by), Blend.WithAlpha(p.BulbCore, alpha));
            }
        }
    }

    private static void FillBeamTriangle(View v, float ax, float ay, float x1, float y1, float x2, float y2, uint color, float density)
    {
        float clamped = Math.Clamp(density, 0f, 1f);
        if (clamped <= 0.001f || (color >> 24) == 0u)
        {
            return;
        }

        float minX = MathF.Min(ax, MathF.Min(x1, x2));
        float maxX = MathF.Max(ax, MathF.Max(x1, x2));
        float minY = MathF.Min(ay, MathF.Min(y1, y2));
        float maxY = MathF.Max(ay, MathF.Max(y1, y2));
        int col0 = v.BlockCol(minX);
        int col1 = v.BlockCol(maxX);
        int row0 = v.BlockRow(minY);
        int row1 = v.BlockRow(maxY);
        for (int row = row0; row <= row1; row++)
        {
            float ry = v.BlockCenterRefY(row);
            for (int col = col0; col <= col1; col++)
            {
                float threshold = (Dither.Bayer4(col, row) + 0.5f) * 0.0625f;
                if (threshold >= clamped)
                {
                    continue;
                }

                float rx = v.BlockCenterRefX(col);
                if (PointInTriangle(rx, ry, ax, ay, x1, y1, x2, y2))
                {
                    v.FillBlockCell(col, row, color);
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
        uint quayHi = Blend.Lerp(p.HarborSilhouette, p.Cobalt, 0.45f);
        uint deckColor = Blend.Lerp(p.HarborSilhouette, p.Cobalt, 0.65f);
        float qb = v.BlockRef;

        Span<ShapePoint> quay = stackalloc ShapePoint[4];
        quay[0] = v.Pt(896f, 824f);
        quay[1] = v.Pt(962f, 744f);
        quay[2] = v.Pt(1494f, 732f);
        quay[3] = v.Pt(1494f, 824f);
        v.Poly(quayBody, quay);
        v.FillRect(992f, 768f, 502f, 24f, quayHi);
        FillBandSeam(v, 992f, 792f, 502f, 8f, quayHi, quayBody);
        v.FillRect(992f, 800f, 502f, 24f, quayBody);

        Span<ShapePoint> deck = stackalloc ShapePoint[4];
        deck[0] = v.Pt(962f, 744f);
        deck[1] = v.Pt(1494f, 732f);
        deck[2] = v.Pt(1494f, 748f);
        deck[3] = v.Pt(952f, 763f);
        v.Poly(deckColor, deck);
        v.Line(896f, 824f, 962f, 744f, ink, 3.6f);
        v.Line(962f, 744f, 1494f, 732f, ink, 3.4f);
        v.Line(968f, 750f, 1494f, 738f, Blend.Lerp(p.WaterRim, p.HelmetLight, 0.20f), qb);
        v.Line(952f, 763f, 1494f, 748f, Blend.WithAlpha(ink, 235), 2.4f);

        for (int i = 0; i < 3; i++)
        {
            float yy = 792f + (i * 14f);
            v.Line(922f + (i * 28f), yy, 1494f, yy - 10f, Blend.WithAlpha(ink, 230), 3.2f);
            v.Line(976f + (i * 36f), yy - 3f, 1096f + (i * 44f), yy - 7f, Blend.WithAlpha(p.Cobalt, 180), qb);
        }

        for (int i = 0; i < 5; i++)
        {
            float xx = 1032f + (i * 102f);
            float top = 756f - (i * 2.2f);
            v.Line(xx, top, xx, 824f, Blend.WithAlpha(ink, 235), 3f);
            v.Line(xx + qb, top + qb, xx + qb, 824f, Blend.WithAlpha(p.Cobalt, 150), qb);
        }

        float spill = 0.35f + 0.65f * light;
        FillBlockDitherGradientRect(
            v,
            978f,
            744f,
            160f,
            12f,
            Blend.WithAlpha(p.BulbAmber, ToAlpha(96f * spill)),
            0.45f,
            0.12f);
        for (int i = 0; i < 5; i++)
        {
            float sw = 20f - (i * 2f);
            float dy = v.QuantizeY(748f + ((i % 2) * qb));
            v.FillRect(978f + (i * 21f), dy, sw, qb, Blend.WithAlpha(p.BulbAmber, ToAlpha((140f - (i * 14f)) * spill)));
        }

        v.FillRect(1008f, v.QuantizeY(756f), 56f, qb, Blend.WithAlpha(p.BulbHalo, ToAlpha(100f * spill)));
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
        float flickerWave = frame.ReducedMotion ? 0f : MathF.Sin(t * 6.98f);
        float flicker = frame.ReducedMotion ? 1f : flickerWave > 0.33f ? 1f : flickerWave > -0.33f ? 0.95f : 0.90f;
        float glow = (0.35f + 0.65f * light) * flicker;
        float glowStep = frame.ReducedMotion ? 1f : glow > 0.78f ? 1f : glow > 0.52f ? 0.75f : 0.5f;
        uint outline = v.DarkOutline;
        uint body = Blend.Lerp(p.SkyMid, p.Cobalt, 0.55f);
        uint bodyHi = Blend.Lerp(p.Cobalt, p.HelmetMid, 0.38f);
        uint bodyLo = Blend.Lerp(body, p.SeaAbyss, 0.50f);
        uint slot = Blend.Lerp(p.HelmetDark, p.HelmetMid, 0.42f);

        v.FillEllipse(1230f, 792f, 196f, 18f, Blend.WithAlpha(p.SeaAbyss, 180));

        // Console casing: block-rounded ink contour with hard top band and lower shade.
        v.FillFramedRounded(1052f, 682f, 356f, 112f, 16f, body, outline);
        v.FillRect(1064f, 690f, 332f, 12f, bodyHi);
        v.FillRect(1076f, 690f, 96f, 4f, Blend.Lerp(p.HelmetLight, p.Cobalt, 0.45f));
        v.FillRect(1064f, 774f, 332f, 8f, bodyLo);
        v.FillRect(1062f, 780f, 336f, 8f, Blend.WithAlpha(p.SeaAbyss, 140));

        // Inset panel face with a block top highlight.
        v.FillFramedRounded(1074f, 706f, 312f, 66f, 8f, p.HelmetDark, outline);
        v.FillRect(1084f, 712f, 88f, 4f, Blend.Lerp(p.Ultramarine, p.HelmetMid, 0.35f));

        // Recessed speaker grille slots, one block row each.
        int slotCol = v.BlockCol(1090f);
        int slotCols = v.BlockColEnd(1166f) - slotCol;
        for (int i = 0; i < 5; i++)
        {
            int slotRow = v.BlockRow(716f + (i * 11f));
            v.FillBlockSpan(slotCol, slotRow, slotCols, 1, slot);
        }

        // Warm backlit radio dial with block ticks and a chunky needle.
        v.FillFramedRounded(1186f, 711f, 122f, 50f, 7f, p.HelmetGlass, outline);
        uint dial = Blend.Lerp(p.HelmetGlass, p.BulbAmber, 0.40f + (0.25f * glowStep));
        v.FillRounded(1196f, 720f, 102f, 32f, 5f, dial);
        uint dialCore = Blend.Lerp(p.BulbAmber, p.BulbCore, 0.45f + (0.30f * glowStep));
        v.FillRounded(1206f, 726f, 74f, 18f, 4f, dialCore);
        int tickTop = v.BlockRow(720f);
        int tickBottom = v.BlockRow(748f);
        for (int i = 0; i < 6; i++)
        {
            int tx = v.BlockCol(1204f + (i * 16f));
            v.FillBlockCell(tx, tickTop, Blend.WithAlpha(p.HelmetDark, 220));
            v.FillBlockCell(tx, tickBottom, Blend.WithAlpha(p.HelmetDark, 220));
        }

        int needleCol = v.BlockCol(1268f);
        v.FillBlockSpan(needleCol, v.BlockRow(718f), 1, 9, p.TentacleCoral);
        v.FillBlockSpan(needleCol - 1, v.BlockRow(718f), 2, 1, p.BulbCore);

        DrawKnob(v, 1348f, 728f, 14f, p, -1.57f);
        DrawKnob(v, 1348f, 760f, 10f, p, 0.3f);

        // Signal lamp bracket, block-stamped with ink rim.
        v.Line(1086f, 688f, 1066f, 662f, outline, 11f);
        v.Line(1066f, 662f, 1056f, 646f, outline, 11f);
        v.Line(1086f, 688f, 1066f, 662f, p.Ultramarine, 5f);
        v.Line(1066f, 662f, 1056f, 646f, p.Ultramarine, 5f);
        v.FillCircle(1066f, 662f, 8f, outline);
        v.FillCircle(1066f, 662f, 4.5f, bodyHi);

        // Round warm signal lamp with stepped cel rings and pixel glint.
        float lampX = 1044f;
        float lampY = 632f;
        v.FillCircle(lampX, lampY, 27f, outline);
        v.FillCircle(lampX, lampY, 22f, p.Ultramarine);
        v.FillCircle(lampX, lampY, 17f, p.BulbRim);
        v.FillCircle(lampX, lampY, 12f, p.BulbAmber);
        v.FillCircle(lampX, lampY, 7f, Blend.Lerp(p.BulbCore, 0xFFFFFFFFu, 0.25f * glowStep));
        v.FillBlockSpan(v.BlockCol(lampX - 4f), v.BlockRow(lampY - 6f), 2, 1, 0xFFFFF6DCu);
    }

    private static void DrawKnob(View v, float cx, float cy, float radius, in Transmission01Palette p, float angle)
    {
        v.FillCircle(cx, cy, radius + (v.BlockRef * 1.5f), v.DarkOutline);
        v.FillCircle(cx, cy, radius, Blend.Lerp(p.SkyDeep, p.Ultramarine, 0.55f));
        v.FillCircle(cx - (radius * 0.28f), cy - (radius * 0.30f), radius * 0.35f, Blend.WithAlpha(p.HelmetMid, 190));
        float dx = MathF.Cos(angle) * radius * 0.72f;
        float dy = MathF.Sin(angle) * radius * 0.72f;
        v.Line(cx, cy, cx + dx, cy + dy, p.TentacleGoldHi, MathF.Max(2f, radius * 0.22f));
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
        private readonly int _block;

        public View(Canvas canvas)
        {
            Canvas = canvas;
            _sx = canvas.Width / (float)ReferencePixelWidth;
            _sy = canvas.Height / (float)ReferencePixelHeight;
            _block = Math.Max(2, (int)MathF.Round(4f * MathF.Min(_sx, _sy)));
        }

        public Canvas Canvas { get; }

        public uint DarkOutline => 0xFF030B14u;

        public float BlockRef => _block / ((_sx + _sy) * 0.5f);

        public int Sx(float x) => (int)MathF.Round(x * _sx);

        public int Sy(float y) => (int)MathF.Round(y * _sy);

        public float RefX(float px) => px / _sx;

        public float RefY(float py) => py / _sy;

        public float QuantizeX(float refX)
        {
            float width = _block / _sx;
            return MathF.Round(refX / width) * width;
        }

        public float QuantizeY(float refY)
        {
            float height = _block / _sy;
            return MathF.Round(refY / height) * height;
        }

        public int BlockCol(float refX) => FloorDiv(Sx(refX), _block);

        public int BlockRow(float refY) => FloorDiv(Sy(refY), _block);

        public int BlockColEnd(float refX) => CeilDiv(Sx(refX), _block);

        public int BlockRowEnd(float refY) => CeilDiv(Sy(refY), _block);

        public float BlockCenterRefX(int col) => RefX((col * _block) + (_block * 0.5f));

        public float BlockCenterRefY(int row) => RefY((row * _block) + (_block * 0.5f));

        public ShapePoint Pt(float x, float y) => new(Sx(x), Sy(y));

        public Rect R(float x, float y, float width, float height)
        {
            int x0 = Sx(x);
            int y0 = Sy(y);
            int x1 = Sx(x + width);
            int y1 = Sy(y + height);
            return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        }

        public void FillBlockCell(int col, int row, uint color) => FillBlockSpan(col, row, 1, 1, color);

        public void FillBlockSpan(int col, int row, int cols, int rows, uint color)
        {
            if ((color >> 24) == 0u || cols <= 0 || rows <= 0)
            {
                return;
            }

            int x0 = Math.Max(0, col * _block);
            int y0 = Math.Max(0, row * _block);
            int x1 = Math.Min(Canvas.Width, (col + cols) * _block);
            int y1 = Math.Min(Canvas.Height, (row + rows) * _block);
            int width = x1 - x0;
            int height = y1 - y0;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            if ((color >> 24) == 0xFFu)
            {
                Shapes.FillRect(Canvas, new Rect(x0, y0, width, height), color);
                return;
            }

            Span<uint> pixels = Canvas.Pixels;
            int canvasWidth = Canvas.Width;
            for (int y = y0; y < y1; y++)
            {
                int offset = (y * canvasWidth) + x0;
                for (int x = 0; x < width; x++)
                {
                    pixels[offset + x] = Blend.Over(pixels[offset + x], color);
                }
            }
        }

        public void FillRect(float x, float y, float width, float height, uint color)
        {
            int col0 = BlockCol(x);
            int col1 = CeilDiv(Sx(x + width), _block);
            int row0 = BlockRow(y);
            int row1 = CeilDiv(Sy(y + height), _block);
            FillBlockSpan(col0, row0, Math.Max(1, col1 - col0), Math.Max(1, row1 - row0), color);
        }

        public void FillFramedRect(float x, float y, float width, float height, uint fill, uint ink)
        {
            int col0 = BlockCol(x);
            int col1 = CeilDiv(Sx(x + width), _block);
            int row0 = BlockRow(y);
            int row1 = CeilDiv(Sy(y + height), _block);
            int cols = col1 - col0;
            int rows = row1 - row0;
            if (cols <= 0 || rows <= 0)
            {
                return;
            }

            FillBlockSpan(col0, row0, cols, rows, ink);
            if (cols > 2 && rows > 2)
            {
                FillBlockSpan(col0 + 1, row0 + 1, cols - 2, rows - 2, fill);
            }
        }

        public void FillRounded(float x, float y, float width, float height, float radius, uint color)
        {
            if ((color >> 24) == 0u)
            {
                return;
            }

            int x0 = Sx(x);
            int y0 = Sy(y);
            int x1 = Sx(x + width);
            int y1 = Sy(y + height);
            if (x1 <= x0 || y1 <= y0)
            {
                return;
            }

            int radiusPx = Math.Max(1, (int)MathF.Round(radius * ((_sx + _sy) * 0.5f)));
            int col0 = FloorDiv(x0, _block);
            int col1 = CeilDiv(x1, _block);
            int row0 = FloorDiv(y0, _block);
            int row1 = CeilDiv(y1, _block);
            for (int row = row0; row < row1; row++)
            {
                float fy = (row * _block) + (_block * 0.5f);
                for (int col = col0; col < col1; col++)
                {
                    float fx = (col * _block) + (_block * 0.5f);
                    if (RoundedContains(fx, fy, x0, y0, x1, y1, radiusPx))
                    {
                        FillBlockCell(col, row, color);
                    }
                }
            }
        }

        public void FillFramedRounded(float x, float y, float width, float height, float radius, uint fill, uint ink)
        {
            int x0 = Sx(x);
            int y0 = Sy(y);
            int x1 = Sx(x + width);
            int y1 = Sy(y + height);
            if (x1 <= x0 || y1 <= y0)
            {
                return;
            }

            int radiusPx = Math.Max(1, (int)MathF.Round(radius * ((_sx + _sy) * 0.5f)));
            int ix0 = x0 + _block;
            int iy0 = y0 + _block;
            int ix1 = x1 - _block;
            int iy1 = y1 - _block;
            int innerRadius = Math.Max(1, radiusPx - _block);
            bool hasInner = (ix1 - ix0) >= _block && (iy1 - iy0) >= _block;
            int col0 = FloorDiv(x0, _block);
            int col1 = CeilDiv(x1, _block);
            int row0 = FloorDiv(y0, _block);
            int row1 = CeilDiv(y1, _block);
            for (int row = row0; row < row1; row++)
            {
                float fy = (row * _block) + (_block * 0.5f);
                for (int col = col0; col < col1; col++)
                {
                    float fx = (col * _block) + (_block * 0.5f);
                    if (!RoundedContains(fx, fy, x0, y0, x1, y1, radiusPx))
                    {
                        continue;
                    }

                    if (hasInner && RoundedContains(fx, fy, ix0, iy0, ix1, iy1, innerRadius))
                    {
                        FillBlockCell(col, row, fill);
                    }
                    else
                    {
                        FillBlockCell(col, row, ink);
                    }
                }
            }
        }

        public void Plot(float x, float y, uint color) => FillBlockCell(BlockCol(x), BlockRow(y), color);

        public void Line(float x0, float y0, float x1, float y1, uint color, float width)
        {
            if ((color >> 24) == 0u)
            {
                return;
            }

            int thickness = Math.Max(1, (int)MathF.Round(width * ((_sx + _sy) * 0.5f) / _block));
            int ax = Sx(x0);
            int ay = Sy(y0);
            int bx = Sx(x1);
            int by = Sy(y1);
            int dx = bx - ax;
            int dy = by - ay;
            int steps = Math.Max(1, (int)MathF.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / (float)_block));
            int half = thickness / 2;
            int lastCol = int.MinValue;
            int lastRow = int.MinValue;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                int px = ax + (int)MathF.Round(dx * t);
                int py = ay + (int)MathF.Round(dy * t);
                int col = FloorDiv(px, _block);
                int row = FloorDiv(py, _block);
                if (col == lastCol && row == lastRow)
                {
                    continue;
                }

                lastCol = col;
                lastRow = row;
                FillBlockSpan(col - half, row - half, thickness, thickness, color);
            }
        }

        public void Poly(uint color, ReadOnlySpan<ShapePoint> points)
        {
            if (points.Length < 3 || (color >> 24) == 0u)
            {
                return;
            }

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (ShapePoint point in points)
            {
                minX = Math.Min(minX, point.X);
                minY = Math.Min(minY, point.Y);
                maxX = Math.Max(maxX, point.X);
                maxY = Math.Max(maxY, point.Y);
            }

            int col0 = FloorDiv((int)MathF.Floor(minX), _block);
            int col1 = CeilDiv((int)MathF.Ceiling(maxX), _block);
            int row0 = FloorDiv((int)MathF.Floor(minY), _block);
            int row1 = CeilDiv((int)MathF.Ceiling(maxY), _block);
            for (int row = row0; row < row1; row++)
            {
                float cy = (row * _block) + (_block * 0.5f);
                for (int col = col0; col < col1; col++)
                {
                    float cx = (col * _block) + (_block * 0.5f);
                    if (PointInPolygon(cx, cy, points))
                    {
                        FillBlockCell(col, row, color);
                    }
                }
            }
        }

        public void FillEllipse(float cx, float cy, float rx, float ry, uint color)
        {
            if ((color >> 24) == 0u || rx <= 0f || ry <= 0f)
            {
                return;
            }

            int pcx = Sx(cx);
            int pcy = Sy(cy);
            int prx = Math.Max(1, (int)MathF.Round(rx * _sx));
            int pry = Math.Max(1, (int)MathF.Round(ry * _sy));
            if ((prx * 2) <= _block && (pry * 2) <= _block)
            {
                FillBlockCell(FloorDiv(pcx, _block), FloorDiv(pcy, _block), color);
                return;
            }

            int col0 = FloorDiv(pcx - prx, _block);
            int col1 = CeilDiv(pcx + prx, _block);
            int row0 = FloorDiv(pcy - pry, _block);
            int row1 = CeilDiv(pcy + pry, _block);
            float invX = 1f / prx;
            float invY = 1f / pry;
            for (int row = row0; row < row1; row++)
            {
                float dy = (((row * _block) + (_block * 0.5f)) - pcy) * invY;
                float dy2 = dy * dy;
                if (dy2 > 1f)
                {
                    continue;
                }

                for (int col = col0; col < col1; col++)
                {
                    float dx = (((col * _block) + (_block * 0.5f)) - pcx) * invX;
                    if ((dx * dx) + dy2 <= 1f)
                    {
                        FillBlockCell(col, row, color);
                    }
                }
            }
        }

        public void FillCircle(float cx, float cy, float radius, uint color) =>
            FillEllipse(cx, cy, radius, radius, color);

        private static int FloorDiv(int value, int divisor) =>
            value >= 0 ? value / divisor : ((value - divisor + 1) / divisor);

        private static int CeilDiv(int value, int divisor) =>
            value >= 0 ? (value + divisor - 1) / divisor : value / divisor;

        private static bool RoundedContains(float fx, float fy, int x0, int y0, int x1, int y1, int radius)
        {
            float left = x0 + radius;
            float right = x1 - radius;
            float top = y0 + radius;
            float bottom = y1 - radius;
            float cx = fx < left ? left : fx > right ? right : fx;
            float cy = fy < top ? top : fy > bottom ? bottom : fy;
            float dx = fx - cx;
            float dy = fy - cy;
            return ((dx * dx) + (dy * dy)) <= (float)radius * radius;
        }

        private static bool PointInPolygon(float x, float y, ReadOnlySpan<ShapePoint> points)
        {
            bool inside = false;
            for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
            {
                ShapePoint a = points[i];
                ShapePoint b = points[j];
                if ((a.Y > y) != (b.Y > y))
                {
                    float edgeX = a.X + (((y - a.Y) / (b.Y - a.Y)) * (b.X - a.X));
                    if (x < edgeX)
                    {
                        inside = !inside;
                    }
                }
            }

            return inside;
        }
    }

    private static Rect ScaleCellRect(Rect reference, int cols, int rows) =>
        new(
            Math.Max(0, reference.X * cols / ReferenceCols),
            Math.Max(0, reference.Y * rows / ReferenceRows),
            Math.Max(1, reference.Width * cols / ReferenceCols),
            Math.Max(1, reference.Height * rows / ReferenceRows));
}
