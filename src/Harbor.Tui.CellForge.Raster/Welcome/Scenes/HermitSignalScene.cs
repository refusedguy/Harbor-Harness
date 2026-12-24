using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Per-frame phase values for the animated Hermit Signal layers.</summary>
public readonly record struct HermitSignalMotion(
    float SonarPhase,
    float SubmarineBob,
    float KelpSway,
    float RadioFlicker,
    float CausticPhase,
    float WaterPhase = 0f,
    float SubmarineTravel = 0.3f,
    float FishPhase = 0f);

/// <summary>Metadata for one animatable scene layer.</summary>
public readonly record struct HermitSignalLayer(string Id, string Hook, bool Animated, bool ReducedMotionStatic);

/// <summary>
/// Clean cel-shaded underwater night cutaway: layered animated surface waves,
/// moonlit light shafts and caustics, a small attached-tower submarine crossing
/// the upper water, animated fish and kelp, and a right tidepool shelf carrying
/// a simple radio and the Hermit-Shell mascot as the hero. The centered stack
/// zone stays a calm dark water pocket.
/// </summary>
public sealed class HermitSignalScene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Design-space width for keep-out and placement rectangles.</summary>
    public const int BaseWidth = 747;

    /// <summary>Design-space height for keep-out and placement rectangles.</summary>
    public const int BaseHeight = 412;

    /// <summary>Centered overlay stack zone (cols 54 to 95, rows 26 to 34).</summary>
    public static readonly Rect StackKeepOut = new(268, 264, 210, 96);

    /// <summary>Logo cut zone above the input card.</summary>
    public static readonly Rect LogoKeepOut = new(334, 278, 84, 32);

    /// <summary>Input card pocket across rows 31 to 34.</summary>
    public static readonly Rect InputCardKeepOut = new(268, 322, 210, 38);

    /// <summary>Bottom-right shelf placement for the Hermit-Shell mascot.</summary>
    public static readonly Rect MascotPlacement = new(582, 246, 140, 94);

    private static readonly Rect HeroPlacement = new(528, 200, 216, 144);

    private static readonly Rect[] Keeps = [StackKeepOut, LogoKeepOut, InputCardKeepOut];

    private static readonly HermitSignalLayer[] Layers =
    [
        new("sonar", nameof(ResolveMotion), true, true),
        new("submarine", nameof(ResolveMotion), true, true),
        new("kelp", nameof(ResolveMotion), true, true),
        new("radio", nameof(ResolveMotion), true, true),
        new("surface", nameof(ResolveMotion), true, true),
        new("fish", nameof(ResolveMotion), true, true),
        new("caustics", nameof(ResolveMotion), true, true),
    ];

    private static readonly (string Name, uint Color)[] RoleEntries =
    [
        ("ink", 0xFF090B18u),
        ("night", 0xFF11152Du),
        ("indigo", 0xFF1D2350u),
        ("teal", 0xFF0F4556u),
        ("tealDeep", 0xFF1B6C75u),
        ("phosphor", 0xFFB7E36Au),
        ("phosDeep", 0xFF66B889u),
        ("cyan", 0xFF56D5C6u),
        ("cream", 0xFFF2E4C5u),
        ("sand", 0xFFD1B58Du),
        ("coral", 0xFFE75A3Fu),
        ("orange", 0xFFEF8C3Fu),
        ("rust", 0xFF9C3F2Du),
        ("magenta", 0xFFBD3D69u),
        ("wood", 0xFF5A352Du),
        ("waterPocket", 0xFF090D1Eu),
    ];

    private static readonly Dictionary<string, uint> RoleMap = BuildRoleMap();

    private static readonly (float BaseY, float Amp, float Freq, float Thickness, float Offset, uint Fill, uint Crest, float CrestWidth, float CrestAlpha)[] WaveBands =
    [
        (46f, 2.2f, 0.030f, 13f, 0.4f, 0xFF0B2E48u, 0xFF8FD8D2u, 2.2f, 0.90f),
        (53f, 3.2f, 0.026f, 16f, 1.8f, 0xFF124A66u, 0xFFC7EEE4u, 2.6f, 0.95f),
        (61f, 4.0f, 0.022f, 14f, 3.1f, 0xFF1A6178u, 0xFFF2E4C5u, 3.0f, 1.00f),
    ];

    private static readonly (float Y, float Height, uint Color)[] BackdropBands =
    [
        (0f, 26f, 0xFF050A17u),
        (26f, 22f, 0xFF081326u),
        (48f, 20f, 0xFF0D1E38u),
        (68f, 60f, 0xFF164F68u),
        (128f, 54f, 0xFF113F59u),
        (182f, 52f, 0xFF0D314Bu),
        (234f, 52f, 0xFF0A253Du),
        (286f, 50f, 0xFF071C30u),
        (336f, 42f, 0xFF051224u),
        (378f, 34f, 0xFF040B18u),
    ];

    private static readonly (float X, float Y, float Width, float Height, float Drift, uint Body, uint Rim)[] Clouds =
    [
        (92f, 22f, 104f, 18f, 7f, 0xFF132840u, 0xFF34566Du),
        (286f, 13f, 124f, 20f, 9f, 0xFF0F2139u, 0xFF2C4D64u),
        (474f, 33f, 106f, 17f, 6f, 0xFF152C46u, 0xFF395E73u),
        (696f, 19f, 88f, 15f, 5f, 0xFF10243Cu, 0xFF2E5067u),
    ];

    private static readonly (float X, float Width, float Phase)[] FoamGlints =
    [
        (86f, 18f, 0.4f),
        (206f, 12f, 1.8f),
        (334f, 22f, 3.0f),
        (468f, 14f, 4.1f),
        (582f, 20f, 5.2f),
        (692f, 14f, 2.3f),
    ];

    private static readonly (float X, float Width, float Alpha, float Lean)[] Shafts =
    [
        (64f, 54f, 0.15f, 46f),
        (168f, 72f, 0.10f, 58f),
        (300f, 42f, 0.055f, 30f),
        (548f, 72f, 0.12f, 60f),
        (650f, 38f, 0.085f, 30f),
    ];

    private static readonly (float Phase, float Y, float Scale, uint Body, uint Highlight, uint Tail)[] FishDefs =
    [
        (0.06f, 118f, 1.30f, 0xFF1B4A6Bu, 0xFF6FD0D0u, 0xFF12334Eu),
        (0.43f, 154f, 0.96f, 0xFF1E5670u, 0xFF9FE6DEu, 0xFF143A52u),
        (0.74f, 186f, 1.14f, 0xFFD96B3Au, 0xFFF6C77Au, 0xFFA9452Au),
    ];

    private static readonly (float BaseX, float BaseY, float Height, float Bend, float Width, float Phase)[] KelpStrands =
    [
        (24f, 396f, 116f, 22f, 12f, 0.0f),
        (54f, 392f, 86f, -16f, 10f, 1.4f),
        (84f, 398f, 128f, 16f, 11f, 2.6f),
    ];

    private static readonly (float X, float Y, float Radius, float Phase)[] Bubbles =
    [
        (108f, 318f, 2.6f, 0.2f),
        (98f, 288f, 1.8f, 1.5f),
        (238f, 112f, 2.4f, 2.4f),
        (454f, 144f, 2.0f, 0.8f),
        (566f, 112f, 2.8f, 3.0f),
        (682f, 184f, 1.8f, 4.1f),
        (612f, 352f, 2.2f, 2.0f),
        (690f, 348f, 1.6f, 3.2f),
        (164f, 336f, 2.0f, 1.0f),
    ];

    private static readonly (float Offset, uint Color)[] Portholes =
    [
        (-30f, 0xFF7CD7CDu),
        (2f, 0xFFF8D98Au),
        (34f, 0xFF7CD7CDu),
    ];

    private static readonly uint[] RadioLampColors = [0xFFE75A3Fu, 0xFFB7E36Au];

    private readonly MascotLayer _mascot = new(256, 170);
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) =>
        new(Math.Max(0, (cols * 74) / 100), Math.Max(0, (rows * 55) / 100), Math.Max(1, (cols * 26) / 100), Math.Max(1, (rows * 33) / 100));

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.HermitSignal;

    /// <inheritdoc />
    public string Label => "Hermit Signal";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => Keeps;

    /// <summary>Roles keyed by name inside the scene palette.</summary>
    public IReadOnlyDictionary<string, uint> PaletteRoles => RoleMap;

    /// <summary>Animated layer metadata. Every layer freezes to time zero under reduced motion.</summary>
    public IReadOnlyList<HermitSignalLayer> AnimatedLayers => Layers;

    /// <summary>Mascot placement in design-space coordinates.</summary>
    public Rect MascotRect => MascotPlacement;

    /// <summary>Resolves deterministic layer phases; reduced motion returns all zeros.</summary>
    public static HermitSignalMotion ResolveMotion(long timeMs, bool reducedMotion)
    {
        if (reducedMotion)
        {
            return new HermitSignalMotion(0f, 0f, 0f, 0f, 0f, WaterPhase: 0f, SubmarineTravel: 0.22f, FishPhase: 0f);
        }

        float t = timeMs / 1000f;
        return new HermitSignalMotion(
            SonarPhase: (t % 3.6f) / 3.6f,
            SubmarineBob: MathF.Sin(t * 0.9f),
            KelpSway: MathF.Sin(t * 0.7f),
            RadioFlicker: 0.5f + (0.5f * MathF.Sin(t * 3.1f)),
            CausticPhase: (t % 12f) / 12f,
            WaterPhase: (t % 6.0f) / 6.0f,
            SubmarineTravel: (((t % 20f) + 20f) % 20f) / 20f,
            FishPhase: (t % 17.0f) / 17.0f);
    }

    /// <summary>Scales a design-space rect to a canvas of the given size.</summary>
    public static Rect ScaleRect(Rect rect, int width, int height)
    {
        float sx = width / (float)BaseWidth;
        float sy = height / (float)BaseHeight;
        return new Rect(
            (int)MathF.Round(rect.X * sx),
            (int)MathF.Round(rect.Y * sy),
            Math.Max(1, (int)MathF.Round(rect.Width * sx)),
            Math.Max(1, (int)MathF.Round(rect.Height * sy)));
    }

    /// <inheritdoc />
    public void Draw(Canvas canvas, WelcomeSceneFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var view = new View(canvas);
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float water = Math.Clamp(frame.Layers.Water, 0f, 1f);
        float particles = Math.Clamp(frame.Layers.Particles, 0f, 1f);
        float mascot = Math.Clamp(frame.Layers.Mascot, 0f, 1f);
        HermitSignalMotion motion = ResolveMotion(frame.TimeMs, frame.ReducedMotion);

        canvas.Clear(0xFF040812u);
        DrawWaterBackdrop(canvas, view, light, motion);
        DrawShafts(canvas, view, light, motion);
        DrawSurfaceWaves(canvas, view, water, light, motion);
        DrawCaustics(canvas, view, light, motion);
        DrawPocket(canvas, view);
        DrawFish(canvas, view, motion);
        DrawReefs(canvas, view);
        DrawShelf(canvas, view, water, light, motion);
        DrawSubmarine(canvas, view, light, motion);
        DrawRadio(canvas, view, light, motion);

        if (light > 0.01f)
        {
            ApplyBloom(canvas, view, light);
        }

        DrawKelp(canvas, view, motion);
        DrawDetails(canvas, view, particles, motion);
        Grain.Apply(canvas, 0x3C1Du, 0.006f);

        if (mascot > 0.01f)
        {
            DrawMascot(canvas, view, frame, motion);
        }
    }

    private void ApplyBloom(Canvas canvas, in View view, float intensity)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        if (_bloomScratch is null || _bloomScratch.Width != w || _bloomScratch.Height != h)
        {
            _bloomScratch = new Canvas(w, h);
        }

        if (_bloomRows is null || _bloomRows.Length < Math.Max(w, h))
        {
            _bloomRows = new uint[Math.Max(w, h)];
        }

        int radius = Math.Clamp((int)MathF.Round(3.2f * view.Scale), 2, 8);
        Glow.Bloom(canvas, _bloomScratch!, radius, 150, 0.22f * intensity, _bloomRows!);
    }

    private void DrawMascot(Canvas canvas, in View view, WelcomeSceneFrame frame, HermitSignalMotion motion)
    {
        float bobDesign = motion.SubmarineBob * 1.1f;
        Rect dest = ScaleRect(HeroPlacement, canvas.Width, canvas.Height);
        dest = new Rect(dest.X, dest.Y + (int)MathF.Round(bobDesign * view.Sy), dest.Width, dest.Height);

        Gradients.FillRadial(canvas, view.X(640f), view.Y(274f), view.Rad(128f), A(0xFF56D5C6u, 0.12f), A(0xFF56D5C6u, 0f));
        FillEllipse(canvas, view, 640f, 342f + bobDesign, 80f, 7.5f, A(0xFF030812u, 0.55f));

        var scene = new MascotHiResScene(
            MascotCandidateId.HermitShell,
            frame.MascotState,
            frame.ReducedMotion ? 0f : frame.TimeMs / 1000f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        Rect keepOut = ScaleRect(StackKeepOut, canvas.Width, canvas.Height);
        _mascot.Render(canvas, scene, dest, keepOut);
    }

    private static void DrawWaterBackdrop(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        for (int i = 0; i < BackdropBands.Length; i++)
        {
            (float y, float height, uint color) = BackdropBands[i];
            Shapes.FillRect(canvas, v.R(0, y, BaseWidth, height + 1f), color);
            if (i > 0)
            {
                DitherStrip(canvas, v, y, 12f, BackdropBands[i - 1].Color, color);
            }
        }

        float skyPhase = motion.WaterPhase * MathF.Tau;
        for (int i = 0; i < 34; i++)
        {
            float sx = 16f + (Grain.Noise01(i, 5, 0x57A2u) * 714f);
            float sy = 5f + (Grain.Noise01(i, 7, 0x57A2u) * 48f);
            float size = 1.1f + (Grain.Noise01(i, 11, 0x57A2u) * 1.2f);
            float twinkle = 0.48f + (0.42f * MathF.Sin((skyPhase * 2f) + (i * 1.7f)));
            uint tint = (i % 5) == 0 ? 0xFFBFE8E2u : 0xFFF2E4C5u;
            Shapes.FillRect(canvas, v.R(sx, sy, size, size), A(tint, Math.Clamp(twinkle, 0.18f, 0.95f)));
        }

        for (int i = 0; i < Clouds.Length; i++)
        {
            (float cx, float cy, float width, float height, float drift, uint body, uint rim) = Clouds[i];
            float shift = MathF.Sin((skyPhase * 0.55f) + (i * 1.3f)) * drift;
            DrawCelCloud(canvas, v, cx + shift, cy, width, height, body, rim);
        }

        const float MoonX = 614f;
        const float MoonY = 28f;
        Shapes.FillCircle(canvas, v.X(MoonX), v.Y(MoonY), v.Rad(17.6f), Ink);
        Shapes.FillCircle(canvas, v.X(MoonX), v.Y(MoonY), v.Rad(15.2f), 0xFFF2E4C5u);
        Shapes.FillCircle(canvas, v.X(MoonX + 4.4f), v.Y(MoonY + 3.4f), v.Rad(12.4f), 0xFFD2BE98u);
        Shapes.FillCircle(canvas, v.X(MoonX - 2.2f), v.Y(MoonY - 2.0f), v.Rad(11.6f), 0xFFEFE1BFu);
        StrokeArc(canvas, v, MoonX, MoonY, 11.2f, -2.55f, -1.15f, A(0xFFFBF0D8u, 0.90f), v.W(2.0f), 14);
        StrokeArc(canvas, v, MoonX, MoonY, 8.6f, 0.25f, 1.35f, A(0xFFB09C79u, 0.75f), v.W(1.6f), 12);
        Shapes.FillRect(canvas, v.R(MoonX + 5.4f, MoonY - 2.4f, 2.4f, 2.4f), A(0xFFC4B38Eu, 0.75f + (0.08f * light)));
        Shapes.FillRect(canvas, v.R(MoonX + 9.0f, MoonY + 3.8f, 2.0f, 2.0f), A(0xFFC4B38Eu, 0.65f));

        for (int i = 0; i < 6; i++)
        {
            float y = 82f + (i * 46f);
            float drift = MathF.Sin((skyPhase * 0.7f) + (i * 0.8f)) * 18f;
            uint streak = (i % 2) == 0 ? 0xFF3E8C9Au : 0xFF2F7588u;
            Shapes.FillCapsule(canvas, v.R(48f + drift + (i * 112f), y, 46f - (i * 3f), 1.8f), A(streak, 0.20f + (0.05f * light)));
        }
    }

    private static void DrawCelCloud(
        Canvas canvas, in View v, float cx, float cy, float width, float height, uint body, uint rim)
    {
        const int LobeCount = 4;
        float halfW = width * 0.5f;
        float halfH = height * 0.5f;
        float bottom = cy + (halfH * 0.52f);
        Span<ShapePoint> pts = stackalloc ShapePoint[24];
        int count = 0;
        pts[count++] = v.P(cx - halfW, bottom);
        for (int i = 0; i < LobeCount; i++)
        {
            float left = cx - halfW + (width * i / LobeCount);
            float span = width / LobeCount;
            float lift = halfH * ((i % 2) == 0 ? 0.92f : 1.22f);
            pts[count++] = v.P(left, cy - (halfH * 0.02f));
            pts[count++] = v.P(left + (span * 0.28f), cy - (lift * 0.74f));
            pts[count++] = v.P(left + (span * 0.50f), cy - lift);
            pts[count++] = v.P(left + (span * 0.72f), cy - (lift * 0.74f));
        }

        pts[count++] = v.P(cx + halfW, bottom);
        pts[count] = pts[0];
        int pathCount = count + 1;
        Shapes.FillPolygon(canvas, pts[..count], body);

        Span<ShapePoint> under = stackalloc ShapePoint[4];
        under[0] = v.P(cx - (halfW * 0.88f), cy + (halfH * 0.18f));
        under[1] = v.P(cx + (halfW * 0.88f), cy + (halfH * 0.18f));
        under[2] = v.P(cx + halfW, bottom);
        under[3] = v.P(cx - halfW, bottom);
        Shapes.FillPolygon(canvas, under, Blend.ScaleRgb(body, 0.66f));

        Shapes.StrokePolyline(canvas, pts[..pathCount], Ink, v.W(3.0f));

        Span<ShapePoint> rimPts = stackalloc ShapePoint[18];
        int rimCount = 0;
        for (int i = 1; i < count - 1 && rimCount < rimPts.Length; i++)
        {
            if (pts[i].Y < v.Y(cy))
            {
                rimPts[rimCount++] = new ShapePoint(pts[i].X, pts[i].Y + (2.2f * v.Sy));
            }
        }

        if (rimCount >= 2)
        {
            Shapes.StrokePolyline(canvas, rimPts[..rimCount], A(rim, 0.80f), v.W(2.0f));
        }

        for (int i = 0; i < 3; i++)
        {
            float dx = cx - (halfW * 0.55f) + (i * halfW * 0.55f);
            Shapes.FillRect(canvas, v.R(dx, cy + (halfH * 0.28f), 10f + (i * 3f), 1.8f), A(rim, 0.32f));
        }
    }

    private static void DitherStrip(Canvas canvas, in View v, float yCenter, float thickness, uint upper, uint lower)
    {
        int y0 = Math.Clamp(v.Y(yCenter - (thickness * 0.5f)), 0, canvas.Height);
        int y1 = Math.Clamp(v.Y(yCenter + (thickness * 0.5f)), 0, canvas.Height);
        if (y1 <= y0)
        {
            return;
        }

        Span<uint> pixels = canvas.Pixels;
        int w = canvas.Width;
        for (int y = y0; y < y1; y++)
        {
            float t = (y - y0 + 0.5f) / (y1 - y0);
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (t > (Dither.Bayer4(k, y) + 0.5f) / 16f)
                {
                    mask |= 1 << k;
                }
            }

            int rowBase = y * w;
            for (int x = 0; x < w; x++)
            {
                pixels[rowBase + x] = ((mask >> (x & 3)) & 1) != 0 ? lower : upper;
            }
        }
    }

    private static void DitherEllipse(
        Canvas canvas, in View v, float cx, float cy, float rx, float ry, uint color, float strength)
    {
        if (strength <= 0.01f)
        {
            return;
        }

        int canvasW = canvas.Width;
        int canvasH = canvas.Height;
        int px0 = Math.Clamp(v.X(cx - rx), 0, canvasW - 1);
        int px1 = Math.Clamp(v.X(cx + rx), 0, canvasW - 1);
        int py0 = Math.Clamp(v.Y(cy - ry), 0, canvasH - 1);
        int py1 = Math.Clamp(v.Y(cy + ry), 0, canvasH - 1);
        float cxPx = v.X(cx);
        float cyPx = v.Y(cy);
        float rxPx = MathF.Max(1f, rx * v.Sx);
        float ryPx = MathF.Max(1f, ry * v.Sy);
        Span<uint> pixels = canvas.Pixels;
        uint stamp = A(color, Math.Clamp(0.55f + (0.45f * strength), 0f, 0.95f));
        bool stampOpaque = (stamp >> 24) == 0xFFu;
        float invRx = 1f / rxPx;
        float invRy = 1f / ryPx;
        for (int y = py0; y <= py1; y++)
        {
            float ny = (y - cyPx) * invRy;
            float ny2 = ny * ny;
            if (ny2 >= 1f)
            {
                continue;
            }

            int span = (int)MathF.Ceiling(MathF.Sqrt(1f - ny2) * rxPx);
            int xStart = Math.Max(px0, (int)MathF.Floor(cxPx - span));
            int xEnd = Math.Min(px1, (int)MathF.Ceiling(cxPx + span));
            int rowBase = y * canvasW;
            for (int x = xStart; x <= xEnd; x++)
            {
                float nx = (x - cxPx) * invRx;
                float d2 = (nx * nx) + ny2;
                if (d2 >= 1f)
                {
                    continue;
                }

                float coverage = strength * (1.12f - (d2 * 0.95f));
                float threshold = (Dither.Bayer4(x, y) + 0.5f) * 0.0625f;
                if (coverage > threshold)
                {
                    int index = rowBase + x;
                    pixels[index] = stampOpaque ? stamp : Blend.Over(pixels[index], stamp);
                }
            }
        }
    }

    private static float WaveY(float x, float baseY, float amp, float freq, float phase, float offset) =>
        baseY
        + (MathF.Sin((x * freq) + phase + offset) * amp)
        + (MathF.Sin((x * freq * 0.47f) - (phase * 0.6f) + (offset * 1.7f)) * (amp * 0.28f));

    private static void DrawSurfaceWaves(Canvas canvas, in View v, float water, float light, HermitSignalMotion motion)
    {
        float wf = 0.55f + (0.45f * water);
        float glowLight = 0.75f + (0.25f * light);
        float phase = motion.WaterPhase * MathF.Tau;
        Span<ShapePoint> ribbon = stackalloc ShapePoint[128];
        for (int band = 0; band < WaveBands.Length; band++)
        {
            (float baseY, float amp, float freq, float thickness, float offset, uint fill, uint crest, float crestWidth, float crestAlpha) = WaveBands[band];
            int count = 0;
            for (float x = -12f; x <= 760f; x += 16f)
            {
                float y = WaveY(x, baseY, amp, freq, phase, offset);
                ribbon[count++] = v.P(x, y);
            }

            int topCount = count;
            float thicknessPx = thickness * v.Sy;
            for (int i = topCount - 1; i >= 0; i--)
            {
                ribbon[count++] = new ShapePoint(ribbon[i].X, ribbon[i].Y + thicknessPx);
            }

            Shapes.FillPolygon(canvas, ribbon[..count], fill);
            Shapes.StrokePolyline(canvas, ribbon[..topCount], Ink, v.W(3.2f));
            Shapes.StrokePolyline(canvas, ribbon[..topCount], A(crest, crestAlpha * wf), v.W(crestWidth));

            for (int i = 0; i < topCount - 1; i++)
            {
                if (((i + band) & 3) != 0)
                {
                    continue;
                }

                ShapePoint a = ribbon[i];
                ShapePoint b = ribbon[i + 1];
                uint ripple = BlendTone(fill, crest, 0.42f);
                Shapes.StrokeLine(canvas, new ShapePoint(a.X, a.Y + (4.5f * v.Sy)), new ShapePoint(b.X, b.Y + (4.5f * v.Sy)), A(ripple, 0.70f * wf), v.W(1.8f));
            }
        }

        foreach ((float gx, float width, float glintPhase) in FoamGlints)
        {
            float y = WaveY(gx, 61f, 4.0f, 0.022f, phase, 3.1f);
            float pulse = 0.5f + (0.5f * MathF.Sin(phase + glintPhase));
            float alpha = (0.42f + (0.48f * pulse)) * wf * glowLight;
            Shapes.FillCapsule(canvas, v.R(gx - (width * 0.5f), y - 0.4f, width, 2.8f), A(0xFF030B14u, 0.72f));
            Shapes.FillCapsule(canvas, v.R(gx - (width * 0.42f), y - 1.0f, width * 0.84f, 1.8f), A(0xFFF2E4C5u, alpha));
            Shapes.FillCapsule(canvas, v.R(gx - (width * 0.18f), y + 2.2f, width * 0.40f, 1.3f), A(0xFFC7EEE4u, alpha * 0.75f));
        }

        for (int i = 0; i < 6; i++)
        {
            float y = 80f + (i * 8.5f);
            float width = 34f - (i * 4.6f);
            if (width <= 2f)
            {
                break;
            }

            float shift = MathF.Sin((phase * 0.8f) + (i * 0.9f)) * 3.5f;
            float alpha = (0.80f - (i * 0.10f)) * wf * glowLight * (0.78f + (0.22f * MathF.Sin(phase + i)));
            Shapes.FillCapsule(canvas, v.R(614f + shift - (width * 0.5f), y + 0.8f, width, 1.4f + (i * 0.18f)), A(0xFFF2E4C5u, Math.Clamp(alpha, 0.16f, 0.92f)));
            if ((i & 1) == 0)
            {
                Shapes.FillCapsule(canvas, v.R(614f + shift - (width * 0.30f), y + 3.0f, width * 0.60f, 1.3f), A(0xFF8FD8D2u, Math.Clamp(alpha * 0.75f, 0.12f, 0.70f)));
            }
        }
    }

    private static uint BlendTone(uint a, uint b, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        byte r = (byte)MathF.Round(Blend.RedOf(a) + ((Blend.RedOf(b) - Blend.RedOf(a)) * clamped));
        byte g = (byte)MathF.Round(Blend.GreenOf(a) + ((Blend.GreenOf(b) - Blend.GreenOf(a)) * clamped));
        byte bl = (byte)MathF.Round(Blend.BlueOf(a) + ((Blend.BlueOf(b) - Blend.BlueOf(a)) * clamped));
        return Blend.Argb(0xFF, r, g, bl);
    }

    private static void DrawShafts(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        if (light <= 0.01f)
        {
            return;
        }

        float pulse = 0.84f + (0.16f * MathF.Sin(motion.CausticPhase * MathF.Tau));
        Span<ShapePoint> outer = stackalloc ShapePoint[4];
        Span<ShapePoint> core = stackalloc ShapePoint[4];
        for (int i = 0; i < Shafts.Length; i++)
        {
            (float x, float width, float alpha, float lean) = Shafts[i];
            float sway = MathF.Sin((motion.CausticPhase * MathF.Tau) + (i * 1.3f)) * 5f;
            float bottomY = 340f;
            outer[0] = v.P(x + sway, 60f);
            outer[1] = v.P(x + width + sway, 60f);
            outer[2] = v.P(x + lean + (width * 1.45f) + sway, bottomY);
            outer[3] = v.P(x + lean + sway, bottomY);
            Shapes.FillPolygon(canvas, outer, A(0xFF8FE3D8u, alpha * 0.72f * light * pulse));

            float inset = width * 0.32f;
            core[0] = v.P(x + inset + sway, 60f);
            core[1] = v.P(x + width - inset + sway, 60f);
            core[2] = v.P(x + lean + (width * 1.12f) + sway, bottomY);
            core[3] = v.P(x + lean + (width * 0.32f) + sway, bottomY);
            Shapes.FillPolygon(canvas, core, A(0xFFD9F0E0u, alpha * 0.46f * light * pulse));

            for (int k = 0; k < 4; k++)
            {
                float y = 106f + (k * 52f);
                float t = (y - 60f) / (bottomY - 60f);
                float left = x + (lean * t) + (inset * (1f - t)) + sway;
                float span = (width - (inset * 2f)) * (1f - (0.28f * t));
                float dash = span * (0.45f + (0.16f * MathF.Sin((motion.CausticPhase * MathF.Tau) + k + i)));
                Shapes.FillCapsule(canvas, v.R(left + ((span - dash) * 0.5f), y, dash, 1.8f), A(0xFFDFF4E4u, Math.Clamp(alpha * 1.4f * light * pulse, 0.05f, 0.30f)));
            }
        }
    }

    private static void DrawCaustics(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        if (light <= 0.01f)
        {
            return;
        }

        float phase = motion.CausticPhase * MathF.Tau;
        float pulse = 0.8f + (0.2f * MathF.Sin(phase));
        DitherEllipse(canvas, v, 150f, 118f, 70f, 50f, 0xFF8FE3D8u, 0.12f * light * pulse);
        DitherEllipse(canvas, v, 360f, 104f, 82f, 56f, 0xFFB7E36Au, 0.10f * light * (1.8f - pulse));
        DitherEllipse(canvas, v, 655f, 140f, 72f, 52f, 0xFF8FE3D8u, 0.11f * light * (1.7f - pulse));

        Span<ShapePoint> line = stackalloc ShapePoint[64];
        for (int band = 0; band < 3; band++)
        {
            float baseY = 96f + (band * 38f);
            int count = 0;
            for (float x = 18f; x <= 730f; x += 12f)
            {
                float y = baseY
                    + (MathF.Sin((x * 0.028f) + phase + (band * 1.1f)) * 6f)
                    + (MathF.Sin((x * 0.061f) - (phase * 0.6f)) * 2.4f);
                line[count++] = v.P(x, y);
            }

            uint causticColor = A(0xFF9FE6DEu, (0.20f - (band * 0.035f)) * light);
            for (int i = 0; i < count - 1; i++)
            {
                if (((i + (int)(motion.CausticPhase * 24f) + band) % 4) >= 2)
                {
                    continue;
                }

                Shapes.StrokeLine(canvas, line[i], line[i + 1], causticColor, v.W(2.2f - (band * 0.3f)));
            }
        }
    }

    private static void DrawPocket(Canvas canvas, in View v)
    {
        DitherEllipse(canvas, v, 373f, 312f, 196f, 104f, 0xFF050916u, 0.72f);
        DitherEllipse(canvas, v, 373f, 312f, 132f, 70f, 0xFF030812u, 0.55f);
    }

    private static void DrawFish(Canvas canvas, in View v, HermitSignalMotion motion)
    {
        Span<ShapePoint> tail = stackalloc ShapePoint[5];
        Span<ShapePoint> body = stackalloc ShapePoint[7];
        Span<ShapePoint> fin = stackalloc ShapePoint[4];
        Span<ShapePoint> highlight = stackalloc ShapePoint[4];
        foreach ((float phaseOffset, float baseY, float scale, uint bodyColor, uint highlightColor, uint tailColor) in FishDefs)
        {
            float p = motion.FishPhase + phaseOffset;
            p -= MathF.Floor(p);
            float cx = -42f + (p * 832f);
            float wiggle = MathF.Sin((p * MathF.Tau * 18f) + (phaseOffset * 9f));
            float cy = baseY + (MathF.Sin((p * MathF.Tau * 3f) + (phaseOffset * 7f)) * 4f);
            float tailSwing = wiggle * 5.5f * scale;

            tail[0] = v.P(cx - (11f * scale), cy);
            tail[1] = v.P(cx - (25f * scale), cy - (9f * scale) + tailSwing);
            tail[2] = v.P(cx - (19f * scale), cy + (tailSwing * 0.35f));
            tail[3] = v.P(cx - (25f * scale), cy + (9f * scale) + tailSwing);
            tail[4] = tail[0];
            Shapes.FillPolygon(canvas, tail[..4], tailColor);
            Shapes.StrokePolyline(canvas, tail, Ink, v.W(2.4f));

            fin[0] = v.P(cx - (7f * scale), cy - (4.4f * scale));
            fin[1] = v.P(cx - (1f * scale), cy - (9f * scale));
            fin[2] = v.P(cx + (2f * scale), cy - (4.2f * scale));
            fin[3] = fin[0];
            Shapes.FillPolygon(canvas, fin[..3], tailColor);
            Shapes.StrokePolyline(canvas, fin, Ink, v.W(2.2f));

            body[0] = v.P(cx + (17f * scale), cy);
            body[1] = v.P(cx + (7f * scale), cy - (6f * scale));
            body[2] = v.P(cx - (8f * scale), cy - (5f * scale));
            body[3] = v.P(cx - (13f * scale), cy);
            body[4] = v.P(cx - (8f * scale), cy + (5f * scale));
            body[5] = v.P(cx + (7f * scale), cy + (6f * scale));
            body[6] = body[0];
            Shapes.FillPolygon(canvas, body[..6], bodyColor);
            Shapes.StrokePolyline(canvas, body, Ink, v.W(2.6f));

            highlight[0] = v.P(cx + (14f * scale), cy - (0.8f * scale));
            highlight[1] = v.P(cx + (6f * scale), cy - (4.5f * scale));
            highlight[2] = v.P(cx - (7f * scale), cy - (4f * scale));
            highlight[3] = v.P(cx - (11f * scale), cy - (1.4f * scale));
            Shapes.FillPolygon(canvas, highlight, highlightColor);
            Shapes.FillRect(canvas, v.R(cx - (4f * scale), cy + (1.4f * scale), 5f * scale, 1.6f), A(bodyColor, 0.72f));

            Shapes.FillCircle(canvas, v.X(cx + (10f * scale)), v.Y(cy - (1.5f * scale)), v.Rad(1.8f * scale), 0xFFF2E4C5u);
            Shapes.FillCircle(canvas, v.X(cx + (10.3f * scale)), v.Y(cy - (1.5f * scale)), v.Rad(1f * scale), Ink);
        }
    }

    private static void DrawReefs(Canvas canvas, in View v)
    {
        Span<ShapePoint> left =
        [
            v.P(0, 412), v.P(0, 336), v.P(26, 328), v.P(58, 340), v.P(92, 354),
            v.P(126, 368), v.P(164, 382), v.P(198, 394), v.P(232, 406), v.P(250, 412),
        ];
        Shapes.FillPolygon(canvas, left, 0xFF040B18u);

        Span<ShapePoint> leftTop =
        [
            v.P(0, 338), v.P(26, 330), v.P(58, 342), v.P(92, 356), v.P(126, 370),
            v.P(164, 384), v.P(198, 396), v.P(156, 402), v.P(112, 392), v.P(66, 378),
            v.P(0, 360),
        ];
        Shapes.FillPolygon(canvas, leftTop, 0xFF0C2438u);
        DitherEllipse(canvas, v, 92f, 366f, 110f, 22f, 0xFF071A2Du, 0.45f);
        StrokePath(canvas, v, [new(0, 337), new(26, 329), new(58, 341), new(92, 355), new(126, 369), new(164, 383), new(198, 395), new(232, 407)], Ink, 3.2f);
        StrokePath(canvas, v, [new(0, 337), new(26, 329), new(58, 341), new(92, 355), new(126, 369), new(164, 383), new(198, 395), new(232, 407)], A(0xFF6FC4C4u, 0.88f), 2.0f);
        StrokePath(canvas, v, [new(0, 360), new(66, 378), new(112, 392), new(156, 402)], A(0xFF2C6874u, 0.72f), 1.8f);
        StrokePath(canvas, v, [new(30, 346), new(72, 362), new(120, 378)], A(0xFF9BDDD6u, 0.55f), 1.6f);
        StrokePath(canvas, v, [new(108, 388), new(150, 398)], A(0xFF5AA8B2u, 0.50f), 1.5f);
    }

    private static void DrawShelf(Canvas canvas, in View v, float water, float light, HermitSignalMotion motion)
    {
        Span<ShapePoint> mass =
        [
            v.P(430, 412), v.P(448, 396), v.P(470, 386), v.P(484, 382), v.P(540, 380), v.P(552, 362),
            v.P(562, 346), v.P(590, 343), v.P(650, 341), v.P(705, 339), v.P(747, 333), v.P(747, 412),
        ];
        Shapes.FillPolygon(canvas, mass, 0xFF040B18u);

        Span<ShapePoint> cliff =
        [
            v.P(544, 384), v.P(548, 383), v.P(562, 389), v.P(620, 392), v.P(700, 390),
            v.P(744, 382), v.P(747, 412), v.P(544, 412),
        ];
        Shapes.FillPolygon(canvas, cliff, 0xFF07182Au);

        Span<ShapePoint> cliffLight =
        [
            v.P(548, 383), v.P(562, 389), v.P(620, 392), v.P(630, 412), v.P(548, 412),
        ];
        Shapes.FillPolygon(canvas, cliffLight, 0xFF0A2135u);

        Span<ShapePoint> cliffDark =
        [
            v.P(650, 391), v.P(700, 390), v.P(744, 382), v.P(747, 412), v.P(640, 412),
        ];
        Shapes.FillPolygon(canvas, cliffDark, 0xFF04101Fu);

        Span<ShapePoint> topFace =
        [
            v.P(474, 388), v.P(486, 383), v.P(538, 381), v.P(550, 366), v.P(562, 349), v.P(590, 346),
            v.P(650, 344), v.P(705, 342), v.P(744, 337), v.P(744, 382), v.P(700, 390), v.P(620, 392),
            v.P(562, 389), v.P(548, 383),
        ];
        Shapes.FillPolygon(canvas, topFace, 0xFF123449u);

        Span<ShapePoint> topRidge =
        [
            v.P(562, 349), v.P(590, 346), v.P(650, 344), v.P(705, 342), v.P(744, 337),
            v.P(744, 346), v.P(705, 351), v.P(650, 353), v.P(590, 355), v.P(566, 358),
        ];
        Shapes.FillPolygon(canvas, topRidge, 0xFF1A4B5Eu);

        Span<ShapePoint> pad =
        [
            v.P(478, 387), v.P(486, 383), v.P(538, 381), v.P(548, 386), v.P(542, 392), v.P(490, 393),
        ];
        Shapes.FillPolygon(canvas, pad, 0xFF183F50u);

        StrokePath(canvas, v, [new(562, 349), new(590, 346), new(650, 344), new(705, 342), new(744, 337)], Ink, 3.0f);
        StrokePath(canvas, v, [new(562, 349), new(590, 346), new(650, 344), new(705, 342), new(744, 337)], A(0xFF8ADBD5u, 0.90f), 2.0f);
        StrokePath(canvas, v, [new(474, 388), new(486, 383), new(538, 381), new(552, 362)], Ink, 2.8f);
        StrokePath(canvas, v, [new(474, 388), new(486, 383), new(538, 381), new(552, 362)], A(0xFFF09A54u, 0.45f + (0.35f * light)), 1.8f);
        StrokePath(canvas, v, [new(548, 386), new(570, 392), new(620, 393), new(700, 390), new(744, 382)], Ink, 2.8f);
        StrokePath(canvas, v, [new(560, 354), new(596, 351), new(650, 349), new(704, 347), new(738, 342)], A(0xFFA8E4DCu, 0.70f), 1.8f);
        StrokePath(canvas, v, [new(604, 396), new(648, 400)], A(0xFF2E6B78u, 0.65f), 1.8f);
        StrokePath(canvas, v, [new(676, 384), new(712, 380)], A(0xFF2E6B78u, 0.60f), 1.8f);
        DitherEllipse(canvas, v, 668f, 392f, 74f, 22f, 0xFF030B14u, 0.45f);

        const float PoolCx = 648f;
        const float PoolCy = 375f;
        FillEllipse(canvas, v, PoolCx, PoolCy + 1.2f, 68f, 15.8f, Ink);
        FillEllipse(canvas, v, PoolCx, PoolCy, 60f, 12.5f, 0xFF194657u);
        FillEllipse(canvas, v, PoolCx, PoolCy, 55f, 10f, 0xFF0C3E54u);
        FillEllipse(canvas, v, PoolCx, PoolCy + 0.8f, 49f, 7.5f, 0xFF135A6Cu);
        FillEllipse(canvas, v, PoolCx - 4f, PoolCy - 1.5f, 34f, 4.5f, 0xFF2E7F87u);
        StrokeArc(canvas, v, PoolCx - 8f, PoolCy - 1.5f, 26f, -2.70f, -1.55f, A(0xFFF2E4C5u, 0.90f), v.W(2.0f), 12);
        StrokeArc(canvas, v, PoolCx + 6f, PoolCy + 2f, 23f, 0.35f, 1.55f, A(0xFF7FD7D0u, 0.80f), v.W(1.8f), 12);

        float ripplePhase = motion.WaterPhase * MathF.Tau;
        float rippleBase = 0.55f + (0.45f * water);
        float rippleA = 0.85f + (0.15f * MathF.Sin(ripplePhase));
        FillEllipse(canvas, v, PoolCx - 6f, PoolCy + 3f, 22f + (4f * MathF.Sin(ripplePhase)), 1.6f, A(0xFFBCEEE6u, Math.Clamp(0.75f * rippleBase * rippleA, 0.25f, 0.95f)));
        FillEllipse(canvas, v, PoolCx + 9f, PoolCy + 6f, 18f, 1.3f, A(0xFFBCEEE6u, Math.Clamp(0.55f * rippleBase * (1.7f - rippleA), 0.2f, 0.85f)));
        Shapes.FillCapsule(canvas, v.R(PoolCx - 24f, PoolCy - 4.6f, 16f, 1.4f), A(0xFFF2E4C5u, 0.78f));
    }

    private static void DrawSubmarine(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        float travel = Math.Clamp(motion.SubmarineTravel, 0f, 1f);
        float sx = 196f + (MathF.Sin(travel * MathF.Tau) * 58f);
        float sy = 158f + (motion.SubmarineBob * 2.2f);
        float lightBase = MathF.Max(light, 0.45f);

        if (light > 0.01f)
        {
            DitherEllipse(canvas, v, sx, sy, 104f, 54f, 0xFF56D5C6u, 0.24f * light);
            DitherEllipse(canvas, v, sx + 67f, sy + 1f, 40f, 30f, 0xFFF6C86Eu, 0.32f * light);
        }

        Shapes.StrokeLine(canvas, v.P(sx - 80f, sy), v.P(sx - 112f, sy), A(0xFF030B14u, 0.72f), v.W(8f));
        Shapes.StrokeLine(canvas, v.P(sx - 82f, sy), v.P(sx - 104f, sy), A(0xFF7FD7D0u, 0.72f), v.W(2f));

        Span<ShapePoint> finInk = stackalloc ShapePoint[4];
        Span<ShapePoint> finFill = stackalloc ShapePoint[4];
        finInk[0] = v.P(sx - 54f, sy - 14f);
        finInk[1] = v.P(sx - 72f, sy - 29f);
        finInk[2] = v.P(sx - 80f, sy - 28f);
        finInk[3] = v.P(sx - 66f, sy - 6f);
        Shapes.FillPolygon(canvas, finInk, Ink);
        finFill[0] = v.P(sx - 56f, sy - 14f);
        finFill[1] = v.P(sx - 70f, sy - 25f);
        finFill[2] = v.P(sx - 76f, sy - 25f);
        finFill[3] = v.P(sx - 65f, sy - 9f);
        Shapes.FillPolygon(canvas, finFill, 0xFF1E5670u);

        finInk[0] = v.P(sx - 54f, sy + 14f);
        finInk[1] = v.P(sx - 72f, sy + 29f);
        finInk[2] = v.P(sx - 80f, sy + 28f);
        finInk[3] = v.P(sx - 66f, sy + 6f);
        Shapes.FillPolygon(canvas, finInk, Ink);
        finFill[0] = v.P(sx - 56f, sy + 14f);
        finFill[1] = v.P(sx - 70f, sy + 25f);
        finFill[2] = v.P(sx - 76f, sy + 25f);
        finFill[3] = v.P(sx - 65f, sy + 9f);
        Shapes.FillPolygon(canvas, finFill, 0xFF1E5670u);

        Shapes.FillCircle(canvas, v.X(sx - 80f), v.Y(sy), v.Rad(5.5f), Ink);
        Shapes.FillCircle(canvas, v.X(sx - 80f), v.Y(sy), v.Rad(3.2f), 0xFFD1B58Du);

        // Tower drawn behind the hull so its base tucks into the pressure hull.
        Span<ShapePoint> towerInk = stackalloc ShapePoint[6];
        Span<ShapePoint> towerFill = stackalloc ShapePoint[6];
        towerInk[0] = v.P(sx - 22f, sy - 8f);
        towerInk[1] = v.P(sx - 17f, sy - 44f);
        towerInk[2] = v.P(sx - 12f, sy - 48f);
        towerInk[3] = v.P(sx + 12f, sy - 48f);
        towerInk[4] = v.P(sx + 17f, sy - 44f);
        towerInk[5] = v.P(sx + 22f, sy - 8f);
        Shapes.FillPolygon(canvas, towerInk, Ink);

        towerFill[0] = v.P(sx - 18f, sy - 12f);
        towerFill[1] = v.P(sx - 14f, sy - 42f);
        towerFill[2] = v.P(sx - 10f, sy - 45f);
        towerFill[3] = v.P(sx + 10f, sy - 45f);
        towerFill[4] = v.P(sx + 14f, sy - 42f);
        towerFill[5] = v.P(sx + 18f, sy - 12f);
        Shapes.FillPolygon(canvas, towerFill, 0xFF1D576Cu);

        Shapes.FillCapsule(canvas, v.R(sx - 15f, sy - 52f, 30f, 7f), Ink);
        Shapes.FillCapsule(canvas, v.R(sx - 12.5f, sy - 50.5f, 25f, 4f), 0xFF2A6D7Eu);
        StrokePath(canvas, v, [new(sx - 15f, sy - 41f), new(sx - 19f, sy - 14f)], A(0xFF9FE6DEu, 0.55f), 2.2f);

        StrokePath(canvas, v, [new(sx + 3f, sy - 49f), new(sx + 3f, sy - 68f), new(sx + 17f, sy - 68f)], Ink, 4.2f);
        StrokePath(canvas, v, [new(sx + 3f, sy - 50f), new(sx + 3f, sy - 67f), new(sx + 16f, sy - 67f)], 0xFFB9D6D2u, 1.8f);
        Shapes.FillCircle(canvas, v.X(sx + 17f), v.Y(sy - 68f), v.Rad(2.4f), 0xFFF6C86Eu);

        Shapes.FillCircle(canvas, v.X(sx + 8f), v.Y(sy - 36f), v.Rad(3.6f), Ink);
        Shapes.FillCircle(canvas, v.X(sx + 8f), v.Y(sy - 36f), v.Rad(2.4f), A(0xFFEF8C3Fu, 0.9f * lightBase));

        // Hull covers the tower base; the saddle collar then welds both together.
        Shapes.FillCapsule(canvas, v.R(sx - 66f, sy - 24f, 132f, 49f), Ink);
        Shapes.FillCapsule(canvas, v.R(sx - 63f, sy - 21f, 126f, 43f), 0xFF184C63u);
        Shapes.FillCapsule(canvas, v.R(sx - 59f, sy - 20f, 118f, 11f), 0xFF2B7180u);
        Shapes.FillCapsule(canvas, v.R(sx - 57f, sy + 9f, 114f, 10f), 0xFF0A2439u);
        DitherEllipse(canvas, v, sx + 4f, sy + 12f, 54f, 10f, 0xFF071C31u, 0.36f);
        StrokePath(canvas, v, [new(sx - 48f, sy - 17f), new(sx - 24f, sy - 21f), new(sx + 16f, sy - 21f), new(sx + 44f, sy - 16f)], Ink, 2.8f);
        StrokePath(canvas, v, [new(sx - 48f, sy - 17f), new(sx - 24f, sy - 21f), new(sx + 16f, sy - 21f), new(sx + 44f, sy - 16f)], A(0xFF8ADBD5u, 0.90f), 1.8f);
        StrokePath(canvas, v, [new(sx - 38f, sy + 12f), new(sx - 8f, sy + 14f)], A(0xFF3A8896u, 0.72f), 1.6f);
        StrokePath(canvas, v, [new(sx + 22f, sy + 12f), new(sx + 46f, sy + 8f)], A(0xFF3A8896u, 0.68f), 1.6f);

        Shapes.FillCapsule(canvas, v.R(sx - 24f, sy - 29f, 48f, 12f), Ink);
        Shapes.FillCapsule(canvas, v.R(sx - 21f, sy - 27f, 42f, 8f), 0xFF225D72u);
        Shapes.FillCapsule(canvas, v.R(sx - 17f, sy - 26f, 34f, 3f), 0xFF8ADBD5u);

        foreach ((float offset, uint color) in Portholes)
        {
            float px = sx + offset;
            float py = sy - 1f;
            Shapes.FillCircle(canvas, v.X(px), v.Y(py), v.Rad(8.8f), Ink);
            Shapes.FillCircle(canvas, v.X(px), v.Y(py), v.Rad(7.4f), 0xFFC9A875u);
            Shapes.FillCircle(canvas, v.X(px), v.Y(py), v.Rad(5.6f), A(color, 0.55f + (0.45f * lightBase)));
            Shapes.FillCircle(canvas, v.X(px), v.Y(py), v.Rad(3.4f), A(0xFF0A2236u, 0.45f));
            Shapes.FillCircle(canvas, v.X(px - 1.8f), v.Y(py - 2.2f), v.Rad(1.7f), A(0xFFF8F4DCu, 0.85f));
        }

        Shapes.FillCircle(canvas, v.X(sx + 64f), v.Y(sy + 1f), v.Rad(4.4f), Ink);
        Shapes.FillCircle(canvas, v.X(sx + 64f), v.Y(sy + 1f), v.Rad(2.8f), 0xFFF8D98Au);

        for (int i = 0; i < 3; i++)
        {
            float phase = motion.SonarPhase + (i * 0.3f);
            phase -= MathF.Floor(phase);
            float radius = 34f + (phase * 78f);
            float alpha = (1f - phase) * 0.42f * MathF.Max(light, 0.30f);
            StrokeArc(canvas, v, sx + 66f, sy + 1f, radius, -0.55f, 0.30f, A(0xFFB7E36Au, alpha), v.W(2.2f));
        }
    }

    private static void DrawRadio(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        const float Cx = 508f;
        const float Cy = 361f;
        const float Tilt = -0.06f;
        float lightBase = MathF.Max(light, 0.45f);
        ShapePoint T(float x, float y) => Rot(Cx, Cy, Tilt, x, y);

        if (light > 0.01f)
        {
            float flick = 0.72f + (0.28f * motion.RadioFlicker);
            DitherEllipse(canvas, v, Cx - 6f, Cy - 2f, 90f, 58f, 0xFFF6B15Cu, 0.28f * light * flick);
            DitherEllipse(canvas, v, Cx - 14f, Cy, 48f, 38f, 0xFF56D5C6u, 0.36f * light * flick);
        }

        FillEllipse(canvas, v, Cx + 1f, Cy + 22f, 32f, 6.5f, A(0xFF030B14u, 0.88f), Tilt);
        FillEllipse(canvas, v, Cx, Cy + 22f, 44f, 7.5f, A(0xFFF09A54u, 0.24f * light * (0.7f + (0.3f * motion.RadioFlicker))));

        ShapePoint handle0 = T(-15f, -19f);
        ShapePoint handle1 = T(-15f, -36f);
        ShapePoint handle2 = T(12f, -37f);
        ShapePoint handle3 = T(14f, -19f);
        Shapes.StrokeCubicBezier(canvas, v.P(handle0.X, handle0.Y), v.P(handle1.X, handle1.Y), v.P(handle2.X, handle2.Y), v.P(handle3.X, handle3.Y), Ink, v.W(6.2f), 14);
        Shapes.StrokeCubicBezier(canvas, v.P(handle0.X, handle0.Y), v.P(handle1.X, handle1.Y), v.P(handle2.X, handle2.Y), v.P(handle3.X, handle3.Y), A(0xFFD1B58Du, 0.9f), v.W(2.6f), 14);

        ShapePoint antBase = T(18f, -19f);
        ShapePoint antTip = T(15f, -63f);
        Shapes.StrokeLine(canvas, v.P(antBase.X, antBase.Y), v.P(antTip.X, antTip.Y), Ink, v.W(4.2f));
        Shapes.StrokeLine(canvas, v.P(antBase.X, antBase.Y), v.P(antTip.X, antTip.Y), A(0xFFBFD8D0u, 0.9f), v.W(1.8f));

        FillRotRect(canvas, v, Cx, Cy, Tilt, -28f, -21f, 56f, 43f, Ink);
        FillRotRect(canvas, v, Cx, Cy, Tilt, -25f, -18f, 50f, 37f, 0xFFC8543Cu);
        FillRotRect(canvas, v, Cx, Cy, Tilt, -24f, -17f, 48f, 8f, 0xFFE37B55u);
        FillRotRect(canvas, v, Cx, Cy, Tilt, -24f, 10f, 48f, 8f, A(0xFF7C2E24u, 0.85f));
        ShapePoint bodyHi0 = T(-22f, -15f);
        ShapePoint bodyHi1 = T(-8f, -15f);
        Shapes.StrokeLine(canvas, v.P(bodyHi0.X, bodyHi0.Y), v.P(bodyHi1.X, bodyHi1.Y), A(0xFFF2E4C5u, 0.45f), v.W(1.8f));

        ShapePoint screen = T(-8f, 0f);
        int screenX = v.X(screen.X);
        int screenY = v.Y(screen.Y);
        Shapes.FillCircle(canvas, screenX, screenY, v.Rad(16.4f), Ink);
        Shapes.FillCircle(canvas, screenX, screenY, v.Rad(14.8f), 0xFFD1B58Du);
        Shapes.FillCircle(canvas, screenX, screenY, v.Rad(12.6f), 0xFF0E4D50u);
        Shapes.FillCircle(canvas, screenX, screenY, v.Rad(10.4f), 0xFF2C7E72u);
        Shapes.FillCircle(canvas, v.X(screen.X - 2.2f), v.Y(screen.Y - 2.4f), v.Rad(6.2f), 0xFF7FB894u);
        Shapes.FillCircle(canvas, v.X(screen.X - 3.0f), v.Y(screen.Y - 3.2f), v.Rad(2.8f), 0xFFE9F5A6u);
        StrokeArc(canvas, v, screen.X, screen.Y, 10.2f, 0.45f, 1.75f, A(0xFF0B4346u, 0.75f), v.W(1.8f), 12);
        Shapes.StrokeCircle(canvas, screenX, screenY, v.Rad(7.2f), A(0xFF0B4346u, 0.72f), Math.Max(1, (int)MathF.Round(v.W(1.2f))));
        float sweep = -2.2f + (motion.SonarPhase * MathF.Tau);
        float sweepX = screen.X + (MathF.Cos(sweep) * 10.5f);
        float sweepY = screen.Y + (MathF.Sin(sweep) * 10.5f);
        Shapes.StrokeLine(canvas, v.P(screen.X, screen.Y), v.P(sweepX, sweepY), A(0xFF0A3A3Cu, 0.85f), v.W(1.8f));
        float blipAngle = sweep + 1.9f;
        Shapes.FillCircle(canvas, v.X(screen.X + (MathF.Cos(blipAngle) * 6.4f)), v.Y(screen.Y + (MathF.Sin(blipAngle) * 6.4f)), v.Rad(2.2f), 0xFFE75A3Fu);
        StrokeArc(canvas, v, screen.X, screen.Y, 13.8f, -2.75f, -1.85f, A(0xFFF2E4C5u, 0.55f), v.W(1.6f), 12);

        DrawKnob(canvas, v, T(16f, -11f), 4.2f, Tilt);
        for (int i = 0; i < 2; i++)
        {
            ShapePoint lamp = T(12f + (i * 8f), 4f);
            float alpha = i == 1 ? 0.55f + (0.45f * motion.RadioFlicker) : 0.95f;
            Shapes.FillCircle(canvas, v.X(lamp.X), v.Y(lamp.Y), v.Rad(2.6f), Ink);
            Shapes.FillCircle(canvas, v.X(lamp.X), v.Y(lamp.Y), v.Rad(1.7f), A(RadioLampColors[i], alpha));
        }

        for (int i = 0; i < 3; i++)
        {
            ShapePoint ga = T(10f, 10f + (i * 3.4f));
            ShapePoint gb = T(21f, 10f + (i * 3.4f));
            Shapes.StrokeLine(canvas, v.P(ga.X, ga.Y), v.P(gb.X, gb.Y), A(0xFF5A2A22u, 0.65f), v.W(1.6f));
        }

        Shapes.FillCircle(canvas, v.X(antTip.X), v.Y(antTip.Y), v.Rad(4.2f), Ink);
        Shapes.FillCircle(canvas, v.X(antTip.X), v.Y(antTip.Y), v.Rad(2.8f), A(0xFFFFB45Eu, 0.75f + (0.25f * motion.RadioFlicker)));
        Shapes.FillCircle(canvas, v.X(antTip.X - 0.8f), v.Y(antTip.Y - 0.9f), v.Rad(1f), A(0xFFF2E4C5u, 0.85f));

        for (int i = 0; i < 3; i++)
        {
            float phase = motion.SonarPhase + (i * 0.25f);
            phase -= MathF.Floor(phase);
            float radius = 14f + (phase * 22f);
            float alpha = 0.45f * (1f - (phase * 0.6f)) * MathF.Max(light, 0.35f);
            uint color = i == 0 ? 0xFFE75A3Fu : 0xFFB7E36Au;
            StrokeArc(canvas, v, antTip.X, antTip.Y - 1f, radius, -2.35f, -1.45f, A(color, alpha), v.W(2f), 16);
        }

        float screenGlow = 0.65f + (0.35f * lightBase);
        Shapes.FillCircle(canvas, screenX, screenY, v.Rad(3.4f), A(0xFFF2E4C5u, 0.22f * screenGlow));
    }

    private static void DrawKelp(Canvas canvas, in View v, HermitSignalMotion motion)
    {
        Span<ShapePoint> leaf = stackalloc ShapePoint[5];
        for (int i = 0; i < KelpStrands.Length; i++)
        {
            (float baseX, float baseY, float height, float bendBase, float width, float phase) = KelpStrands[i];
            float sway = motion.KelpSway * (5f + (phase * 2f));
            float bend = bendBase + (sway * 0.9f);
            float x1 = baseX + (bend * 0.2f);
            float y1 = baseY - (height * 0.36f);
            float x2 = baseX + (bend * 0.7f) + (sway * 0.5f);
            float y2 = baseY - (height * 0.72f);
            float x3 = baseX + bend + (sway * 0.5f);
            float y3 = baseY - height;

            ShapePoint p0 = v.P(baseX, baseY);
            ShapePoint p1 = v.P(x1, y1);
            ShapePoint p2 = v.P(x2, y2);
            ShapePoint p3 = v.P(x3, y3);
            Shapes.StrokeCubicBezier(canvas, p0, p1, p2, p3, Ink, v.W(width + 4f), 18);
            Shapes.StrokeCubicBezier(canvas, p0, p1, p2, p3, 0xFF1A6470u, v.W(width), 18);
            Shapes.StrokeCubicBezier(canvas, v.P(baseX - 1.8f, baseY), v.P(x1 - 1.8f, y1), v.P(x2 - 1.8f, y2), v.P(x3 - 1.8f, y3), A(0xFF6FC4C4u, 0.55f), v.W(width * 0.32f), 16);

            for (int l = 0; l < 2; l++)
            {
                float t = l == 0 ? 0.42f : 0.70f;
                ShapePoint at = CubicAt(baseX, baseY, x1, y1, x2, y2, x3, y3, t);
                float side = ((i + l) % 2) == 0 ? 1f : -1f;
                float length = width * (2.6f - (l * 0.35f));
                float rise = 16f - (l * 2f);
                float leafSway = sway * 0.6f;
                leaf[0] = v.P(at.X, at.Y);
                leaf[1] = v.P(at.X + (side * length * 0.45f), at.Y - (rise * 0.55f) + (leafSway * 0.2f));
                leaf[2] = v.P(at.X + (side * length) + leafSway, at.Y - rise);
                leaf[3] = v.P(at.X + (side * length * 0.40f), at.Y + 2f);
                leaf[4] = leaf[0];
                Shapes.FillPolygon(canvas, leaf[..4], l == 0 ? 0xFF207985u : 0xFF2A8790u);
                Shapes.StrokePolyline(canvas, leaf, Ink, v.W(2.4f));
                Shapes.StrokeLine(canvas, leaf[0], leaf[2], A(0xFF8ADBD5u, 0.42f), v.W(1.8f));
            }
        }
    }

    private static void DrawDetails(Canvas canvas, in View v, float particles, HermitSignalMotion motion)
    {
        float bubbleBase = 0.35f + (0.65f * particles);
        float phase = motion.WaterPhase * MathF.Tau;
        float causticPulse = 0.7f + (0.3f * MathF.Sin(motion.CausticPhase * MathF.Tau));
        foreach ((float bx, float by, float radius, float bubblePhase) in Bubbles)
        {
            float y = by + (MathF.Sin(phase + bubblePhase) * 3.5f);
            int px = v.X(bx);
            int py = v.Y(y);
            int pr = v.Rad(radius);
            Shapes.FillCircle(canvas, px, py, pr, A(0xFF56D5C6u, 0.18f * bubbleBase));
            Shapes.StrokeCircle(canvas, px, py, pr, A(0xFFB7F0E8u, 0.65f * bubbleBase), Math.Max(1, (int)MathF.Round(v.W(1.1f))));
            Shapes.FillCircle(canvas, v.X(bx - (radius * 0.35f)), v.Y(y - (radius * 0.35f)), Math.Max(1, v.Rad(radius * 0.3f)), A(0xFFF2E4C5u, 0.65f * bubbleBase));
        }

        if (particles > 0.01f)
        {
            for (int i = 0; i < 22; i++)
            {
                float x = 28f + (Grain.Noise01(i, 21, 0x9A71u) * 690f);
                float y = 82f + (Grain.Noise01(i, 27, 0x9A71u) * 246f);
                if (x > 244f && x < 502f && y > 246f && y < 374f)
                {
                    continue;
                }

                float radius = 1.5f + (Grain.Noise01(i, 31, 0x9A71u) * 1.1f);
                uint color = (i % 3) switch
                {
                    0 => 0xFFB7E36Au,
                    1 => 0xFF56D5C6u,
                    _ => 0xFFF2E4C5u,
                };
                float alpha = (0.18f + (Grain.Noise01(i, 37, 0x9A71u) * 0.28f)) * particles * causticPulse;
                Shapes.FillCircle(canvas, v.X(x), v.Y(y), v.Rad(radius), A(color, alpha));
            }
        }
    }

    private static ShapePoint CubicAt(float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3, float t)
    {
        float u = 1f - t;
        float uu = u * u;
        float tt = t * t;
        return new ShapePoint(
            (uu * u * x0) + (3f * uu * t * x1) + (3f * u * tt * x2) + (tt * t * x3),
            (uu * u * y0) + (3f * uu * t * y1) + (3f * u * tt * y2) + (tt * t * y3));
    }

    private static void DrawKnob(Canvas canvas, in View v, ShapePoint p, float radius, float tilt)
    {
        int px = v.X(p.X);
        int py = v.Y(p.Y);
        Shapes.FillCircle(canvas, px, py, v.Rad(radius + 1.6f), Ink);
        Shapes.FillCircle(canvas, px, py, v.Rad(radius), 0xFFD5A349u);
        Shapes.FillCircle(canvas, px, py, v.Rad(radius * 0.55f), A(0xFF6E4526u, 0.75f));
        float dx = MathF.Cos(tilt) * radius * 0.62f;
        float dy = MathF.Sin(tilt) * radius * 0.62f;
        Shapes.StrokeLine(canvas, v.P(p.X, p.Y), v.P(p.X + dx, p.Y + dy - (radius * 0.55f)), Ink, v.W(1.8f));
    }

    private static void FillRotRect(
        Canvas canvas, in View v, float cx, float cy, float angle,
        float x, float y, float width, float height, uint color)
    {
        Span<ShapePoint> pts =
        [
            Rot(cx, cy, angle, x, y),
            Rot(cx, cy, angle, x + width, y),
            Rot(cx, cy, angle, x + width, y + height),
            Rot(cx, cy, angle, x, y + height),
        ];
        for (int i = 0; i < pts.Length; i++)
        {
            pts[i] = v.P(pts[i].X, pts[i].Y);
        }

        Shapes.FillPolygon(canvas, pts, color);
    }

    private static ShapePoint Rot(float cx, float cy, float angle, float x, float y)
    {
        float c = MathF.Cos(angle);
        float s = MathF.Sin(angle);
        return new ShapePoint(cx + (x * c) - (y * s), cy + (x * s) + (y * c));
    }

    private static void StrokeArc(
        Canvas canvas, in View v, float cx, float cy, float radius,
        float start, float end, uint color, float width, int segments = 28)
    {
        int steps = Math.Clamp(segments, 2, 63);
        Span<ShapePoint> pts = stackalloc ShapePoint[64];
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float a = start + ((end - start) * t);
            pts[i] = v.P(cx + (MathF.Cos(a) * radius), cy + (MathF.Sin(a) * radius));
        }

        Shapes.StrokePolyline(canvas, pts[..(steps + 1)], color, width);
    }

    private static void FillEllipse(
        Canvas canvas, in View v, float cx, float cy, float rx, float ry, uint color, float angle = 0f)
    {
        Span<ShapePoint> pts = stackalloc ShapePoint[24];
        float ca = MathF.Cos(angle);
        float sa = MathF.Sin(angle);
        for (int i = 0; i < 24; i++)
        {
            float a = i * MathF.Tau / 24f;
            float x = MathF.Cos(a) * rx;
            float y = MathF.Sin(a) * ry;
            pts[i] = v.P(cx + (x * ca) - (y * sa), cy + (x * sa) + (y * ca));
        }

        Shapes.FillPolygon(canvas, pts, color);
    }

    private static void StrokePath(Canvas canvas, in View v, ReadOnlySpan<ShapePoint> pts, uint color, float width)
    {
        Span<ShapePoint> scaled = stackalloc ShapePoint[pts.Length];
        for (int i = 0; i < pts.Length; i++)
        {
            scaled[i] = v.P(pts[i].X, pts[i].Y);
        }

        Shapes.StrokePolyline(canvas, scaled, color, v.W(width));
    }

    private static Dictionary<string, uint> BuildRoleMap()
    {
        var map = new Dictionary<string, uint>(RoleEntries.Length, StringComparer.Ordinal);
        foreach ((string name, uint color) in RoleEntries)
        {
            map[name] = color;
        }

        return map;
    }

    private static uint A(uint rgb, float alpha) =>
        Blend.WithAlpha(rgb, (byte)Math.Clamp((int)MathF.Round(255f * alpha), 0, 255));

    private const uint Ink = 0xFF030B14u;

    private readonly struct View
    {
        public View(Canvas canvas)
        {
            Width = canvas.Width;
            Height = canvas.Height;
            Sx = canvas.Width / (float)BaseWidth;
            Sy = canvas.Height / (float)BaseHeight;
            Scale = (Sx + Sy) * 0.5f;
        }

        public int Width { get; }

        public int Height { get; }

        public float Sx { get; }

        public float Sy { get; }

        public float Scale { get; }

        public ShapePoint P(float x, float y) => new(x * Sx, y * Sy);

        public Rect R(float x, float y, float w, float h) => new(
            (int)MathF.Round(x * Sx),
            (int)MathF.Round(y * Sy),
            Math.Max(1, (int)MathF.Round(w * Sx)),
            Math.Max(1, (int)MathF.Round(h * Sy)));

        public int X(float x) => (int)MathF.Round(x * Sx);

        public int Y(float y) => (int)MathF.Round(y * Sy);

        public int Rad(float radius) => Math.Max(1, (int)MathF.Round(radius * Scale));

        public float W(float width) => MathF.Max(1f, width * Scale);
    }
}
