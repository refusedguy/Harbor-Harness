using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Packed ARGB palette roles for the Transmission 01 pixel-noir harbor root.</summary>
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
    /// <summary>Cobalt and ultramarine pixel-noir palette sampled from the approved clean root.</summary>
    public static Transmission01Palette Default => new(
        0xFF02050Du, 0xFF061126u, 0xFF0A1E3Cu, 0xFF132E52u, 0xFF1A4A80u, 0xFF030B16u, 0xFF9BC7CDu,
        0xFF081A30u, 0xFF061326u, 0xFF04101Eu, 0xFF01050Bu, 0xFF04101Eu, 0xFF2C6785u,
        0xFF0E3047u, 0xFF13507Au, 0xFF8BDADDu, 0xFF155D75u, 0xFF04131Fu, 0xFF061A29u,
        0xFF2B8797u, 0xFF77CFD4u, 0xFFD49735u, 0xFFFFE08Au, 0xFFDD6036u, 0xFFFF9C72u, 0xFFEFC58Fu,
        0xFF091623u, 0xFF0B1E30u, 0xFFF0C274u, 0xFF43839Au, 0xFFFFF7D6u, 0xFFFFC55Bu, 0xFFDE8124u,
        0xFFE79A35u, 0xFFE79A35u, 0xFFB9782Au);
}

/// <summary>Animated root layers a host may drive independently of the static paint.</summary>
public enum Transmission01AnimatedLayer : byte
{
    /// <summary>Amber bulb flicker, halo and held-arm glow.</summary>
    Bulb = 0,

    /// <summary>Portopus helmet glint and tentacle drift.</summary>
    Portopus = 1,

    /// <summary>Ship bob, cabin light and smoke puffs.</summary>
    Ship = 2,

    /// <summary>Water highlights, bulb reflection and ship reflection.</summary>
    Water = 3,
}

/// <summary>Timing metadata for one animated layer.</summary>
public readonly record struct Transmission01LayerMotion(
    string Name,
    Transmission01AnimatedLayer Layer,
    int PeriodMs,
    bool ReducedMotionStatic);

/// <summary>
/// Clean pixel-noir cobalt harbor. Portopus sits at a signal console on the
/// right holding the single warm amber bulb, a small lit ship floats in the
/// middle-right water, and the lower-center stack zone stays calm dark water.
/// The root bakes in no text, logo, input, glitch, CRT, scanlines or tears.
/// Keep-out rectangles use reference terminal cells (150 by 40); the centered
/// stack zone is columns 54-95, rows 26-34 and stays readable for the card.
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

    /// <summary>This scene supports the particle layer (harbor haze and smoke motes).</summary>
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
    public static readonly Rect MascotCellRect = new(104, 9, 38, 21);

    /// <summary>Warm amber bulb anchor in reference terminal cells.</summary>
    public static readonly Rect BulbCellRect = new(95, 15, 7, 7);

    /// <summary>Small lit ship anchor in reference terminal cells.</summary>
    public static readonly Rect ShipCellRect = new(97, 20, 16, 8);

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
    public Rect GetMascotCellRect(int cols, int rows) => ScaleCellRect(new Rect(100, 6, 46, 26), cols, rows);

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

        var view = new View(canvas);
        DrawSky(view, frame);
        DrawHarbor(view, frame);
        DrawSea(view, frame);
        DrawShip(view, frame);
        DrawPortopus(view, frame);
        DrawBulb(view, frame);
        DrawMascot(view, frame);
        DrawPost(view, frame);
    }

    private static Rect CellToPixel(Rect cell, int width, int height)
    {
        int x0 = (int)MathF.Round(cell.X * width / (float)ReferenceCols);
        int y0 = (int)MathF.Round(cell.Y * height / (float)ReferenceRows);
        int x1 = (int)MathF.Round(cell.Right * width / (float)ReferenceCols);
        int y1 = (int)MathF.Round(cell.Bottom * height / (float)ReferenceRows);
        return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    private static void DrawSky(View v, WelcomeSceneFrame frame)
    {
        var p = Transmission01Palette.Default;
        uint accent = frame.Layers.Light > 0.01f ? Palette.ArgbOf(frame.Accent, 26) : 0u;
        uint top = Blend.Lerp(p.SkyTop, p.Cobalt, Math.Clamp(frame.Layers.PostFx, 0f, 0.15f));
        int midY = v.Sy(300);
        int lowY = v.Sy(470);
        Gradients.FillVertical(v.Canvas, new Rect(0, 0, v.Canvas.Width, midY), top, p.SkyDeep);
        Gradients.FillVertical(v.Canvas, new Rect(0, midY, v.Canvas.Width, Math.Max(1, lowY - midY)), p.SkyDeep, p.SkyHorizon);
        FillSkyGlow(v, 1230, 300, 560, p.HarborHaze, 0.34f * frame.Layers.Light);
        FillSkyGlow(v, 1210, 270, 300, p.WaterRim, 0.18f * frame.Layers.Light);
        FillSkyGlow(v, 1180, 450, 410, p.Ultramarine, 0.20f * frame.Layers.Light);
        if (accent != 0u)
        {
            FillSkyGlow(v, 1494, 100, 360, accent, 0.5f);
        }

        // Sparse cold stars over the left sky, kept away from the stack.
        for (int i = 0; i < 18; i++)
        {
            float x = 40 + ((i * 173) % 760);
            float y = 28 + ((i * 97) % 300);
            float twinkle = frame.ReducedMotion || frame.Layers.Particles <= 0f
                ? 0.5f
                : 0.45f + 0.25f * MathF.Sin((frame.TimeMs / 1700f) + i);
            if (twinkle > 0.46f)
            {
                v.Plot(x, y, Blend.WithAlpha(p.HarborWindow, (byte)(40 + 70 * twinkle * frame.Layers.Particles)));
            }
        }
    }

    private static void FillSkyGlow(View v, float cx, float cy, float radius, uint color, float strength)
    {
        float clamped = Math.Clamp(strength, 0f, 1f);
        if (clamped <= 0.01f)
        {
            return;
        }

        int r = v.Sx(radius);
        int x = v.Sx(cx);
        int y = v.Sy(cy);
        byte edge = 0;
        byte center = (byte)MathF.Round(Math.Clamp(Blend.AlphaOf(color) * clamped, 0f, 255f));
        if (center == 0)
        {
            center = (byte)MathF.Round(255f * clamped);
        }

        Gradients.FillRadial(
            v.Canvas,
            x,
            y,
            Math.Max(1, r),
            Blend.WithAlpha(color, center),
            Blend.WithAlpha(color, edge));
    }

    private static void DrawHarbor(View v, WelcomeSceneFrame frame)
    {
        var p = Transmission01Palette.Default;
        int hz = v.Sy(470);

        // Far harbor silhouette low on the left horizon.
        v.Poly(
            p.HarborSilhouette,
            [
                v.Pt(-20, 470), v.Pt(140, 462), v.Pt(360, 466), v.Pt(610, 458),
                v.Pt(880, 465), v.Pt(1514, 467), v.Pt(1514, 482), v.Pt(-20, 482),
            ]);

        ReadOnlySpan<(float X, float W, float H)> blocks =
        [
            (-20f, 170f, 28f), (160f, 130f, 16f), (310f, 160f, 32f), (490f, 120f, 18f), (680f, 160f, 24f),
        ];
        foreach ((float bx, float bw, float bh) in blocks)
        {
            v.FillRect(bx, 470f - bh, bw, bh + 3f, p.HarborSilhouette);
        }

        // Cranes and mast lines on the left harbor edge.
        DrawCrane(v, 230f, 470f, 324f, 138f, p.SkyTop);
        DrawCrane(v, 430f, 470f, 350f, 122f, p.SkyTop);

        // Distant harbor windows and a low haze band.
        for (int i = 0; i < 24; i++)
        {
            float lx = 20f + ((i * 91) % 740);
            float ly = 444f + ((i * 37) % 32);
            float pulse = frame.ReducedMotion || frame.Layers.Particles <= 0f
                ? 0.45f
                : 0.32f + 0.2f * MathF.Sin((frame.TimeMs / 2300f) + i * 0.7f);
            v.Plot(lx, ly, Blend.WithAlpha(p.HarborWindow, (byte)(255f * pulse * frame.Layers.Particles)));
        }

        v.FillRect(0f, 470f, 1494f, 16f, Blend.WithAlpha(p.HarborHaze, (byte)(90 * frame.Layers.Light)));
    }

    private static void DrawCrane(View v, float bx, float hz, float top, float reach, uint color)
    {
        v.Line(bx, hz, bx, top, color, 5f);
        v.Line(bx + 22f, hz, bx + 22f, top + 20f, color, 4f);
        v.Line(bx, top + 8f, bx + reach, top - 24f, color, 4f);
        v.Line(bx, top + 24f, bx + reach * 0.72f, top - 6f, color, 2.5f);
        v.Line(bx + reach, top - 24f, bx + reach, top + 34f, color, 2f);
        v.Line(bx + reach, top + 34f, bx + reach - 12f, top + 46f, color, 1.5f);
    }

    private static void DrawSea(View v, WelcomeSceneFrame frame)
    {
        var p = Transmission01Palette.Default;
        int hz = v.Sy(474);
        int seaHeight = Math.Max(1, v.Canvas.Height - hz);
        int midY = hz + (int)(seaHeight * 0.36f);
        Gradients.FillVertical(v.Canvas, new Rect(0, hz, v.Canvas.Width, Math.Max(1, midY - hz)), p.SeaSurface, p.SeaMid);
        Gradients.FillVertical(v.Canvas, new Rect(0, midY, v.Canvas.Width, Math.Max(1, v.Canvas.Height - midY)), p.SeaMid, p.SeaAbyss);

        byte bandAlpha = (byte)Math.Clamp(255f * frame.Layers.Water, 0f, 255f);
        v.FillRect(0f, 478f, 1494f, 16f, Blend.WithAlpha(p.WaterRim, (byte)(bandAlpha * 0.07f)));
        v.FillRect(0f, 524f, 1494f, 22f, Blend.WithAlpha(p.SeaMid, (byte)(bandAlpha * 0.12f)));
        v.FillRect(0f, 600f, 1494f, 28f, Blend.WithAlpha(p.SeaDeep, (byte)(bandAlpha * 0.16f)));

        // Soft calm pocket under the centered stack; no hard edges.
        Gradients.FillRadial(
            v.Canvas,
            v.Sx(735f),
            v.Sy(640f),
            Math.Max(1, v.Sx(430f)),
            Blend.WithAlpha(p.StackCalm, (byte)(96f * frame.Layers.Water)),
            Blend.WithAlpha(p.StackCalm, 0));

        // Long water lines across the harbor.
        for (int i = 0; i < 40; i++)
        {
            float y = 486f + ((i * 53) % 326);
            float x = -30f + ((i * 149) % 1520);
            float len = 40f + ((i * 61) % 150);
            float sway = frame.ReducedMotion ? 0f : MathF.Sin((frame.TimeMs / 2400f) + i * 0.55f);
            float alpha = (float)(0.08 + ((i * 17) % 15) * 0.01);
            if (y > 528f && y < 700f && x + len > 510f && x < 960f)
            {
                continue;
            }

            v.Line(x + sway * 4f, y, x + len + sway * 4f, y + sway, Blend.WithAlpha(p.WaterRim, (byte)(255f * alpha * frame.Layers.Water)), 1.5f);
        }

        // A few vertical depth strokes near the right edge.
        for (int i = 0; i < 5; i++)
        {
            v.FillRect(1300f + i * 34f, 520f + i * 44f, 22f, 120f, Blend.WithAlpha(p.Ultramarine, (byte)(16 * frame.Layers.Water)));
        }

    }

    private static void DrawShip(View v, WelcomeSceneFrame frame)
    {
        var p = Transmission01Palette.Default;
        const float dx = -392f;
        float shipPhase = Phase(frame, 4000) * MathF.PI * 2f;
        float bob = frame.ReducedMotion ? 0f : MathF.Sin(shipPhase) * 2f;
        float tilt = frame.ReducedMotion ? 0f : MathF.Sin(shipPhase + 0.7f) * 1.2f;
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float water = Math.Clamp(frame.Layers.Water, 0f, 1f);
        float flicker = frame.ReducedMotion ? 1f : 0.92f + 0.08f * MathF.Sin((frame.TimeMs / 420f) * MathF.PI * 2f);

        // Warm cabin glow on the water and hull.
        if (light > 0.01f)
        {
            FillSkyGlow(v, 1061f + dx, 466f - bob, 86f, p.BulbHalo, 0.20f * light * flicker);
        }

        // Hull, lower strip and cyan trim. The ship sits left of the octopus
        // where the attacking tentacles and the whole silhouette are visible.
        v.Poly(p.ShipHull, [
            v.Pt(978f + dx, 484f - bob), v.Pt(1128f + dx, 484f - bob + tilt),
            v.Pt(1108f + dx, 512f - bob * 0.4f), v.Pt(996f + dx, 512f - bob * 0.4f),
        ]);
        v.Poly(p.SkyTop, [
            v.Pt(994f + dx, 511f - bob * 0.4f), v.Pt(1109f + dx, 511f - bob * 0.4f),
            v.Pt(1104f + dx, 518f - bob * 0.4f), v.Pt(1002f + dx, 518f - bob * 0.4f),
        ]);
        v.Line(982f + dx, 486f - bob, 1124f + dx, 486f - bob + tilt, p.ShipTrim, 2.5f);

        // Cabin block, roof line and warm lit windows.
        v.FillRect(1030f + dx, 452f - bob, 58f, 33f, p.ShipCabin);
        v.FillRect(1034f + dx, 456f - bob, 50f, 5f, Blend.WithAlpha(p.Ultramarine, 220));
        byte cabinAlpha = (byte)Math.Clamp(255f * light * flicker, 0f, 255f);
        v.FillRect(1045f + dx, 462f - bob, 17f, 13f, Blend.WithAlpha(p.BulbAmber, cabinAlpha));
        v.FillRect(1068f + dx, 463f - bob, 8f, 8f, Blend.WithAlpha(p.ShipCabinLight, (byte)(cabinAlpha * 0.8f)));
        if (light > 0.05f)
        {
            v.FillRect(1048f + dx, 465f - bob, 11f, 7f, Blend.WithAlpha(p.BulbCore, (byte)(cabinAlpha * 0.8f)));
        }

        // Mast, rigging line and stack.
        v.Line(1060f + dx, 452f - bob, 1060f + dx, 420f - bob, p.SkyTop, 2f);
        v.Line(1060f + dx, 425f - bob, 1090f + dx, 446f - bob, p.SkyTop, 1.5f);
        v.FillRect(1080f + dx, 450f - bob, 5f, 20f, p.ShipCabin);

        // Clean restrained coal smoke puffs.
        float smoke = 1f - (frame.ReducedMotion ? 0f : Phase(frame, 4000));
        for (int i = 0; i < 3; i++)
        {
            float puffPhase = frame.ReducedMotion ? 0f : Phase(frame, 4000 + i * 300);
            float sx = 1068f + dx + i * 13f + puffPhase * 8f;
            float sy = 412f - i * 10f - puffPhase * 12f - bob;
            float rx = 11f + i * 3f;
            v.FillEllipse(sx, sy, rx, rx * 0.62f, Blend.WithAlpha(p.HarborSilhouette, (byte)(28 * frame.Layers.Particles * smoke)));
        }

        // Ship reflection broken into cool-warm dashes.
        if (water > 0.01f)
        {
            for (int i = 0; i < 10; i++)
            {
                float y = 520f + i * 6f;
                float w = 22f + i * 4f;
                float x = 1061f + dx - w * 0.5f + ((i % 3) - 1) * 4f;
                byte alpha = (byte)Math.Clamp(255f * Math.Max(0.05f, 0.26f - i * 0.018f) * water, 0f, 255f);
                v.FillRect(x, y, w, 3f, Blend.WithAlpha(p.Reflection, alpha));
            }
        }
    }

    private static void DrawPortopus(View v, WelcomeSceneFrame frame)
    {
        var p = Transmission01Palette.Default;
        float phase = Phase(frame, 3200) * MathF.PI * 2f;
        float drift = frame.ReducedMotion ? 0f : MathF.Sin(phase) * 8f;
        float drift2 = frame.ReducedMotion ? 0f : MathF.Cos(phase * 0.8f) * 10f;
        float mascot = Math.Clamp(frame.Layers.Mascot, 0f, 1f);
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);

        // Trailing tentacles behind the mantle, kept on the right side.
        StrokeTentacle(v, 1244f, 410f, 1330f, 458f, 1410f, 504f, 1372f + drift2, 584f, 54f, 10f, p.TentacleTeal);
        StrokeTentacle(v, 1372f + drift2, 584f, 1348f, 640f, 1420f, 654f, 1458f + drift, 620f, 10f, 4f, p.TentacleTeal);
        StrokeTentacle(v, 1256f, 394f, 1334f, 372f, 1370f, 300f, 1424f + drift, 258f, 44f, 9f, p.TentacleGold);
        StrokeTentacle(v, 1424f + drift, 258f, 1450f, 234f, 1472f, 234f, 1484f, 256f, 9f, 4f, p.TentacleGold);
        StrokeTentacle(v, 1130f, 420f, 1090f, 500f, 1034f, 534f, 1022f + drift2, 584f, 46f, 9f, p.TentacleCoral);
        StrokeTentacle(v, 1022f + drift2, 584f, 1016f, 610f, 992f, 612f, 984f, 588f, 9f, 4f, p.TentacleCoral);
        StrokeTentacle(v, 1158f, 430f, 1130f, 524f, 1064f, 566f, 1034f + drift, 622f, 52f, 11f, p.TentacleCoral);
        StrokeTentacle(v, 1238f, 420f, 1208f, 492f, 1166f, 516f, 1144f + drift2, 570f, 36f, 8f, p.TentacleGold);

        // Sucker dots along the near tentacles.
        for (int i = 0; i < 6; i++)
        {
            float t = 0.35f + i * 0.09f;
            v.FillCircle(1338f + t * 68f, 450f + t * 70f + drift2 * t, 4f, p.Sucker);
            v.FillCircle(1132f - t * 40f, 480f + t * 55f, 4f, p.Sucker);
        }

        // Long reaching tentacle coils toward the ship on the left.
        StrokeTentacle(v, 1130f, 420f, 1010f, 438f, 900f, 505f, 770f, 492f, 46f, 9f, p.TentacleCoral);
        StrokeTentacle(v, 770f, 492f, 742f, 488f, 722f, 474f, 704f, 470f, 9f, 4f, p.TentacleCoral);

        // Mantle body and cool rim.
        v.FillEllipse(1200f, 416f, 152f, 100f, p.SkyTop);
        v.FillEllipse(1200f, 416f, 145f, 94f, Blend.WithAlpha(p.Ultramarine, 170));
        v.FillEllipse(1186f, 398f, 104f, 54f, p.Cobalt);

        // Operator backing and signal halo; MascotLayer supplies the Portopus figure.
        uint backing = Blend.Lerp(p.SkyTop, p.Cobalt, 0.42f);
        v.FillCircle(1210f, 284f, 112f, backing);
        v.StrokeCircle(1210f, 284f, 104f, Blend.WithAlpha(p.HelmetLight, (byte)(110 * mascot)), 4f);
        if (light > 0.02f)
        {
            v.StrokeCircle(1210f, 284f, 98f, Blend.WithAlpha(p.BulbRim, (byte)(130 * light * mascot)), 3f);
        }

        // Antenna mast and amber signal blip above the console.
        v.FillRect(1192f, 164f, 36f, 16f, p.HelmetDark);
        v.FillRect(1200f, 148f, 20f, 16f, p.Cobalt);
        v.Line(1210f, 148f, 1210f, 132f, p.TentacleTealHi, 4f);
        float pulse = frame.ReducedMotion ? 1f : 0.7f + 0.3f * MathF.Sin((frame.TimeMs / 900f) * MathF.PI * 2f);
        v.FillCircle(1210f, 128f, 6f, Blend.WithAlpha(p.BulbRim, (byte)Math.Clamp(255f * pulse, 0f, 255f)));

        // Arm holding the bulb reaches left from the mantle.
        StrokeTentacle(v, 1124f, 398f, 1070f, 348f, 1024f, 406f, 994f, 386f, 46f, 11f, p.TentacleCoral);
        StrokeTentacle(v, 994f, 386f, 976f, 376f, 972f, 398f, 992f, 405f, 11f, 5f, p.TentacleCoral);
    }

    private static void StrokeTentacle(
        View v,
        float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3,
        float startWidth, float endWidth, uint color)
    {
        float midWidth = (startWidth + endWidth) * 0.5f;
        Shapes.StrokeCubicBezier(
            v.Canvas,
            v.Pt(x0, y0),
            v.Pt(x1, y1),
            v.Pt(x2, y2),
            v.Pt(x3, y3),
            Blend.Lerp(color, v.DarkOutline, 0.72f),
            v.ScaleWidth(midWidth + 5f),
            28);
        Shapes.StrokeCubicBezier(
            v.Canvas,
            v.Pt(x0, y0),
            v.Pt(x1, y1),
            v.Pt(x2, y2),
            v.Pt(x3, y3),
            color,
            v.ScaleWidth(midWidth),
            28);
        Shapes.StrokeCubicBezier(
            v.Canvas,
            v.Pt(x0, y0 - startWidth * 0.08f),
            v.Pt(x1, y1 - startWidth * 0.08f),
            v.Pt(x2, y2 - endWidth * 0.08f),
            v.Pt(x3, y3 - endWidth * 0.08f),
            Blend.Lerp(color, 0xFFFFFFFFu, 0.35f),
            v.ScaleWidth(MathF.Max(1.5f, endWidth * 0.45f)),
            24);
    }

    private static void DrawBulb(View v, WelcomeSceneFrame frame)
    {
        var p = Transmission01Palette.Default;
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float flicker = frame.ReducedMotion ? 1f : 0.9f + 0.1f * MathF.Sin((frame.TimeMs / 450f) * MathF.PI * 2f);
        float beacon = light * flicker;

        if (beacon > 0.01f)
        {
            FillSkyGlow(v, 972f, 380f, 190f, p.BulbHalo, 0.22f * beacon);
            FillSkyGlow(v, 972f, 380f, 78f, p.BulbAmber, 0.36f * beacon);
        }

        // Socket and glass globe.
        v.FillRect(962f, 401f, 20f, 8f, p.SkyTop);
        v.FillRect(965f, 402f, 14f, 2f, Blend.WithAlpha(p.TentacleGold, 190));
        v.StrokeCircle(972f, 378f, 26f, p.Ultramarine, 4f);
        v.FillCircle(972f, 378f, 24f, p.BulbRim);
        v.FillCircle(972f, 376f, 20f, p.BulbAmber);
        v.FillCircle(969f, 371f, 13f, p.BulbCore);

        // Filaments and cross cage.
        v.Line(957f, 355f, 957f, 401f, p.BulbRim, 2.2f);
        v.Line(972f, 354f, 972f, 402f, p.BulbRim, 2.2f);
        v.Line(987f, 355f, 987f, 401f, p.BulbRim, 2.2f);
        v.Line(949f, 378f, 995f, 378f, p.BulbRim, 2.2f);

        // Warm reflection on the water below the bulb.
        if (frame.Layers.Water > 0.01f)
        {
            for (int i = 0; i < 13; i++)
            {
                float y = 506f + i * 6f;
                float w = 16f + i * 2f;
                float x = 972f - w * 0.5f + ((i % 3) - 1) * 4f;
                byte alpha = (byte)Math.Clamp(255f * Math.Max(0.05f, 0.20f - i * 0.012f) * frame.Layers.Water * beacon, 0f, 255f);
                v.FillRect(x, y, w, 3f, Blend.WithAlpha(p.BulbAmber, alpha));
            }
        }
    }

    private void DrawMascot(View v, WelcomeSceneFrame frame)
    {
        float mascot = Math.Clamp(frame.Layers.Mascot, 0f, 1f);
        if (mascot <= 0.01f)
        {
            return;
        }

        Rect bounds = MascotPixelRect(v.Canvas.Width, v.Canvas.Height);
        int destHeight = bounds.Height;
        int destWidth = (destHeight * 3) / 2;
        if (destWidth > bounds.Width)
        {
            destWidth = bounds.Width;
            destHeight = (destWidth * 2) / 3;
        }

        int destX = bounds.X + ((bounds.Width - destWidth) / 2);
        int destY = bounds.Y + ((bounds.Height - destHeight) / 2);
        var scene = new MascotHiResScene(
            frame.MascotCandidate,
            frame.MascotState,
            (float)(frame.TimeMs / 1000.0),
            LookX: -0.42f,
            LookY: 0.12f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        Rect stack = StackPixelRect(v.Canvas.Width, v.Canvas.Height);
        _mascot.Render(v.Canvas, scene, new Rect(destX, destY, destWidth, destHeight), stack);
    }

    private void DrawPost(View v, WelcomeSceneFrame frame)
    {
        Canvas canvas = v.Canvas;
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float bloomStrength = 0.32f * MathF.Max(0.15f, light);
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
        Grain.Apply(canvas, 0x54524E31u, 0.016f);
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

        public void StrokeCircle(float cx, float cy, float radius, uint color, float width) =>
            Shapes.StrokeCircle(
                Canvas,
                Sx(cx),
                Sy(cy),
                Math.Max(1, (int)MathF.Round(radius * _sx)),
                color,
                Math.Max(1, (int)MathF.Round(ScaleWidth(width))));
    }

    private static Rect ScaleCellRect(Rect reference, int cols, int rows) =>
        new(
            Math.Max(0, reference.X * cols / ReferenceCols),
            Math.Max(0, reference.Y * rows / ReferenceRows),
            Math.Max(1, reference.Width * cols / ReferenceCols),
            Math.Max(1, reference.Height * rows / ReferenceRows));
}
