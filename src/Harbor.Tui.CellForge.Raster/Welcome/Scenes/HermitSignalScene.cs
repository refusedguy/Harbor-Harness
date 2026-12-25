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
/// Clean pixel-art underwater night cutaway: chunky stepped surface waves,
/// stippled moonlit light shafts and caustics, a small attached-tower
/// submarine crossing the upper water, blocky fish and kelp, and a right
/// tidepool shelf carrying a radio and the Hermit-Shell mascot as the hero.
/// The centered stack zone stays a calm dark water pocket.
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

    private static readonly (float BaseY, float Amp, float Freq, float Thickness, float Offset, uint Fill, uint Crest, uint Shadow)[] WaveBands =
    [
        (46f, 2.2f, 0.030f, 13f, 0.4f, 0xFF0B3554u, 0xFF7FD0CCu, 0xFF07253Eu),
        (53f, 3.2f, 0.026f, 16f, 1.8f, 0xFF124A66u, 0xFFBFE8E0u, 0xFF0A314Au),
        (61f, 4.0f, 0.022f, 14f, 3.1f, 0xFF1A6178u, 0xFFF2E4C5u, 0xFF0F425Cu),
    ];

    private static readonly (float Y, float Height, uint Color)[] BackdropBands =
    [
        (0f, 26f, 0xFF050A18u),
        (26f, 22f, 0xFF09162Eu),
        (48f, 20f, 0xFF0D2140u),
        (68f, 60f, 0xFF15506Bu),
        (128f, 54f, 0xFF12445Fu),
        (182f, 52f, 0xFF0E3651u),
        (234f, 52f, 0xFF0A2942u),
        (286f, 50f, 0xFF081E34u),
        (336f, 42f, 0xFF061528u),
        (378f, 34f, 0xFF040D1Cu),
    ];

    private static readonly (float X, float Y, float Width, float Height, float Drift, uint Body, uint Rim)[] Clouds =
    [
        (92f, 22f, 104f, 18f, 7f, 0xFF1E3D60u, 0xFF5E8FAAu),
        (286f, 13f, 124f, 20f, 9f, 0xFF183455u, 0xFF4C7E99u),
        (474f, 33f, 106f, 17f, 6f, 0xFF214263u, 0xFF6597B0u),
        (696f, 19f, 88f, 15f, 5f, 0xFF1A3859u, 0xFF53829Du),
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

    private static readonly (float X, float Width, float Lean)[] Shafts =
    [
        (64f, 54f, 46f),
        (168f, 72f, 58f),
        (300f, 42f, 30f),
        (548f, 72f, 60f),
        (650f, 38f, 30f),
    ];

    private static readonly (float Phase, float Y, float Scale, uint Body, uint Highlight, uint Tail)[] FishDefs =
    [
        (0.06f, 118f, 1.30f, 0xFF235F84u, 0xFF8FE0DAu, 0xFF12334Eu),
        (0.43f, 154f, 0.96f, 0xFF26708Au, 0xFFB7F0E8u, 0xFF143A52u),
        (0.74f, 186f, 1.14f, 0xFFE2733Eu, 0xFFF6C77Au, 0xFFA9452Au),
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
        var px = new PixelPainter(canvas, view);
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float water = Math.Clamp(frame.Layers.Water, 0f, 1f);
        float particles = Math.Clamp(frame.Layers.Particles, 0f, 1f);
        float mascot = Math.Clamp(frame.Layers.Mascot, 0f, 1f);
        HermitSignalMotion motion = ResolveMotion(frame.TimeMs, frame.ReducedMotion);

        canvas.Clear(0xFF040812u);
        DrawWaterBackdrop(px, light, motion);
        DrawShafts(px, light, motion);
        DrawSurfaceWaves(px, water, light, motion);
        DrawCaustics(px, light, motion);
        DrawPocket(px);
        DrawFish(px, motion);
        DrawReefs(px);
        DrawShelf(px, water, light, motion);
        DrawSubmarine(px, light, motion);
        DrawRadio(px, light, motion);
        DrawKelp(px, motion);
        DrawDetails(px, particles, motion);

        if (mascot > 0.01f)
        {
            DrawMascot(canvas, view, frame, motion);
        }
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

    private static void DrawWaterBackdrop(in PixelPainter px, float light, HermitSignalMotion motion)
    {
        for (int i = 0; i < BackdropBands.Length; i++)
        {
            (float y, float height, uint color) = BackdropBands[i];
            px.FillRect(0f, y, BaseWidth, height + 1f, color);
            if (i > 0)
            {
                px.DitherSeam(y, 10f, BackdropBands[i - 1].Color, color);
            }
        }

        float skyPhase = MathF.Round(motion.WaterPhase * 48f) / 48f * MathF.Tau;
        for (int i = 0; i < 34; i++)
        {
            float sx = 16f + (Grain.Noise01(i, 5, 0x57A2u) * 714f);
            float sy = 5f + (Grain.Noise01(i, 7, 0x57A2u) * 48f);
            float size = 1.1f + (Grain.Noise01(i, 11, 0x57A2u) * 1.2f);
            float twinkle = 0.48f + (0.42f * MathF.Sin((skyPhase * 2f) + (i * 1.7f)));
            uint warm = (i % 5) == 0 ? 0xFFBFE8E2u : 0xFFF2E4C5u;
            uint color = twinkle > 0.66f
                ? warm
                : twinkle > 0.34f
                    ? ((i % 5) == 0 ? 0xFF5FA6AEu : 0xFF9A9C9Cu)
                    : 0xFF3A556Cu;
            int cells = size > 1.8f ? 2 : 1;
            px.FillCells(px.SnapX(sx), px.SnapY(sy), cells, cells, color);
            if (twinkle > 0.66f && (i % 7) == 0)
            {
                int bx = px.BlockX(sx);
                int by = px.BlockY(sy);
                px.FillBlockRect(bx - 1, by, bx, by + 1, color);
                px.FillBlockRect(bx + cells, by, bx + cells + 1, by + 1, color);
                px.FillBlockRect(bx, by - 1, bx + 1, by, color);
                px.FillBlockRect(bx, by + cells, bx + 1, by + cells + 1, color);
            }
        }

        for (int i = 0; i < Clouds.Length; i++)
        {
            (float cx, float cy, float width, float height, float drift, uint body, uint rim) = Clouds[i];
            float shift = px.SnapX(MathF.Sin((skyPhase * 0.55f) + (i * 1.3f)) * drift);
            DrawCelCloud(px, cx + shift, cy, width, height, body, rim);
        }

        const float MoonX = 614f;
        const float MoonY = 28f;
        px.FillCircle(MoonX, MoonY, 17.6f, Ink);
        px.FillCircle(MoonX, MoonY, 15.2f, 0xFFF2E4C5u);
        px.FillCircle(MoonX + 4.4f, MoonY + 3.4f, 12.6f, 0xFFD2BE98u);
        px.FillCircle(MoonX - 2.4f, MoonY - 2.2f, 10.8f, 0xFFF7ECCDu);
        px.FillCells(MoonX - 11f, MoonY - 6f, 2, 1, 0xFFFBF0D8u);
        px.FillCells(MoonX - 9f, MoonY - 10f, 1, 2, 0xFFFBF0D8u);
        px.FillCells(MoonX + 5.4f, MoonY - 2.4f, 1, 1, 0xFFC4B38Eu);
        px.FillCells(MoonX + 9.0f, MoonY + 3.8f, 1, 1, 0xFFB09C79u);
        px.FillCells(MoonX + 4.0f, MoonY + 7.0f, 2, 1, 0xFFB09C79u);

        for (int i = 0; i < 6; i++)
        {
            float y = 82f + (i * 46f);
            float drift = px.SnapX(MathF.Sin((skyPhase * 0.7f) + (i * 0.8f)) * 18f);
            uint streak = (i % 2) == 0
                ? (light > 0.5f ? 0xFF34849Au : 0xFF2C7084u)
                : (light > 0.5f ? 0xFF2A6C84u : 0xFF235C72u);
            float x = 48f + drift + (i * 112f);
            float width = 46f - (i * 3f);
            px.FillRect(x, y, width, 3f, streak);
            if ((i & 1) == 0)
            {
                px.FillRect(x + width + 8f, y, 12f, 3f, streak);
            }
        }
    }

    private static void DrawCelCloud(
        in PixelPainter px, float cx, float cy, float width, float height, uint body, uint rim)
    {
        const int LobeCount = 4;
        float halfW = width * 0.5f;
        float halfH = height * 0.5f;
        float bottom = cy + (halfH * 0.52f);
        Span<ShapePoint> pts = stackalloc ShapePoint[24];
        int count = 0;
        pts[count++] = new ShapePoint(cx - halfW, bottom);
        for (int i = 0; i < LobeCount; i++)
        {
            float left = cx - halfW + (width * i / LobeCount);
            float span = width / LobeCount;
            float lift = halfH * ((i % 2) == 0 ? 0.92f : 1.22f);
            pts[count++] = new ShapePoint(left, cy - (halfH * 0.02f));
            pts[count++] = new ShapePoint(left + (span * 0.28f), cy - (lift * 0.74f));
            pts[count++] = new ShapePoint(left + (span * 0.50f), cy - lift);
            pts[count++] = new ShapePoint(left + (span * 0.72f), cy - (lift * 0.74f));
        }

        pts[count++] = new ShapePoint(cx + halfW, bottom);
        pts[count] = pts[0];
        int pathCount = count + 1;
        px.FillPolygon(pts[..count], body);

        Span<ShapePoint> under = stackalloc ShapePoint[4];
        under[0] = new ShapePoint(cx - (halfW * 0.88f), cy + (halfH * 0.18f));
        under[1] = new ShapePoint(cx + (halfW * 0.88f), cy + (halfH * 0.18f));
        under[2] = new ShapePoint(cx + halfW, bottom);
        under[3] = new ShapePoint(cx - halfW, bottom);
        px.FillPolygon(under, Blend.ScaleRgb(body, 0.62f));

        px.StrokePolyline(pts[..pathCount], Ink, 3.2f);

        Span<ShapePoint> rimPts = stackalloc ShapePoint[18];
        int rimCount = 0;
        for (int i = 1; i < count - 1 && rimCount < rimPts.Length; i++)
        {
            if (pts[i].Y < cy)
            {
                rimPts[rimCount++] = new ShapePoint(pts[i].X, pts[i].Y + 3.0f);
            }
        }

        if (rimCount >= 2)
        {
            px.StrokePolyline(rimPts[..rimCount], rim, 2.2f);
        }

        uint dash = BlendTone(body, rim, 0.55f);
        for (int i = 0; i < 3; i++)
        {
            float dx = cx - (halfW * 0.55f) + (i * halfW * 0.55f);
            px.FillCells(dx, cy + (halfH * 0.28f), 3 + i, 1, dash);
        }
    }

    private static float WaveY(float x, float baseY, float amp, float freq, float phase, float offset) =>
        baseY
        + (MathF.Sin((x * freq) + phase + offset) * amp)
        + (MathF.Sin((x * freq * 0.47f) - (phase * 0.6f) + (offset * 1.7f)) * (amp * 0.28f));

    private static void DrawSurfaceWaves(in PixelPainter px, float water, float light, HermitSignalMotion motion)
    {
        float phase = MathF.Round(motion.WaterPhase * 48f) / 48f * MathF.Tau;
        int cols = px.Cols;
        float blockHeight = px.Block / px.Sy;
        for (int band = 0; band < WaveBands.Length; band++)
        {
            (float baseY, float amp, float freq, float thickness, float offset, uint fill, uint crest, uint shadow) = WaveBands[band];
            int thicknessBlocks = Math.Max(2, (int)MathF.Round(thickness / blockHeight));
            for (int col = 0; col < cols; col++)
            {
                float x = px.DesignX(col);
                float y = WaveY(x, baseY, amp, freq, phase, offset);
                int top = px.BlockY(y);
                int bottom = top + thicknessBlocks - 1;
                px.FillBlockRect(col, top - 1, col + 1, bottom + 2, Ink);
                px.FillBlockRect(col, top, col + 1, bottom + 1, fill);
                px.FillBlockRect(col, top, col + 1, top + 1, crest);
                int shadowRows = Math.Max(1, thicknessBlocks / 4);
                int shadowStart = Math.Max(top + 1, bottom - shadowRows + 1);
                if (shadowStart <= bottom)
                {
                    px.FillBlockRect(col, shadowStart, col + 1, bottom + 1, shadow);
                }
            }
        }

        foreach ((float gx, float width, float glintPhase) in FoamGlints)
        {
            float y = WaveY(px.SnapX(gx), 61f, 4.0f, 0.022f, phase, 3.1f);
            float pulse = 0.5f + (0.5f * MathF.Sin(phase + glintPhase));
            int level = pulse > 0.66f ? 2 : pulse > 0.33f ? 1 : 0;
            int colsW = Math.Max(2, (int)MathF.Round(width / px.CellW));
            if (level == 2)
            {
                colsW += 1;
            }

            int bx = px.BlockX(px.SnapX(gx - (width * 0.5f)));
            int by = px.BlockY(y);
            uint crestColor = water < 0.25f
                ? 0xFF4E8794u
                : level == 2
                    ? 0xFFFBF0D8u
                    : level == 1
                        ? 0xFFF2E4C5u
                        : 0xFF8FD8D2u;
            px.FillBlockRect(bx - 1, by + 1, bx + colsW + 1, by + 2, Ink);
            px.FillBlockRect(bx, by, bx + colsW, by + 1, crestColor);
            if (level >= 1)
            {
                px.FillBlockRect(bx + 1, by + 2, bx + Math.Max(2, colsW - 1), by + 3, 0xFF8FD8D2u);
            }
        }

        for (int i = 0; i < 6; i++)
        {
            float y = 80f + (i * 8.5f);
            float width = 34f - (i * 4.6f);
            if (width <= 2f)
            {
                break;
            }

            float shift = px.SnapX(MathF.Sin((phase * 0.8f) + (i * 0.9f)) * 3.5f);
            int colsW = Math.Max(2, (int)MathF.Round(width / px.CellW));
            int bx = px.BlockX(px.SnapX(614f + shift - (width * 0.5f)));
            int by = px.BlockY(y);
            uint tone = i < 3
                ? (light < 0.35f ? 0xFF9BB0AEu : 0xFFF2E4C5u)
                : (light < 0.35f ? 0xFF6F9AA0u : 0xFFCFE9DFu);
            px.FillBlockRect(bx, by, bx + colsW, by + 1, tone);
            if ((i & 1) == 0)
            {
                px.FillBlockRect(bx + 1, by + 1, bx + Math.Max(2, (colsW / 2) + 1), by + 2, 0xFF8FD8D2u);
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

    private static void DrawShafts(in PixelPainter px, float light, HermitSignalMotion motion)
    {
        if (light <= 0.01f)
        {
            return;
        }

        float turn = MathF.Round(motion.CausticPhase * 48f) / 48f;
        float phase = turn * MathF.Tau;
        bool pulseHigh = MathF.Sin(phase) >= 0f;
        int outerLevel = pulseHigh ? 6 : 5;
        int coreLevel = pulseHigh ? 5 : 4;
        uint outerColor = light > 0.5f ? 0xFF5ABCC2u : 0xFF37848Eu;
        uint coreColor = light > 0.5f ? 0xFFC7EEE4u : 0xFF8FCBC4u;
        Span<ShapePoint> outer = stackalloc ShapePoint[4];
        Span<ShapePoint> core = stackalloc ShapePoint[4];
        for (int i = 0; i < Shafts.Length; i++)
        {
            (float x, float width, float lean) = Shafts[i];
            float sway = px.SnapX(MathF.Sin(phase + (i * 1.3f)) * 5f);
            float bottomY = 340f;
            outer[0] = new ShapePoint(x + sway, 60f);
            outer[1] = new ShapePoint(x + width + sway, 60f);
            outer[2] = new ShapePoint(x + lean + (width * 1.45f) + sway, bottomY);
            outer[3] = new ShapePoint(x + lean + sway, bottomY);
            px.FillPolygonDither(outer, outerColor, outerLevel, 0);

            float inset = width * 0.32f;
            core[0] = new ShapePoint(x + inset + sway, 60f);
            core[1] = new ShapePoint(x + width - inset + sway, 60f);
            core[2] = new ShapePoint(x + lean + (width * 1.12f) + sway, bottomY);
            core[3] = new ShapePoint(x + lean + (width * 0.32f) + sway, bottomY);
            px.FillPolygonDither(core, coreColor, coreLevel, 2);

            for (int k = 0; k < 4; k++)
            {
                float y = 106f + (k * 52f);
                float t = (y - 60f) / (bottomY - 60f);
                float left = x + (lean * t) + (inset * (1f - t)) + sway;
                float span = (width - (inset * 2f)) * (1f - (0.28f * t));
                float dashFrac = 0.45f + (0.16f * MathF.Sin(phase + k + i));
                int dashCols = Math.Max(1, (int)MathF.Round(span * dashFrac / px.CellW));
                int leftCol = px.BlockX(left + ((span * (1f - dashFrac)) * 0.5f));
                int yRow = px.BlockY(y);
                px.FillBlockRect(leftCol, yRow, leftCol + dashCols, yRow + 1, coreColor);
            }
        }
    }

    private static void DrawCaustics(in PixelPainter px, float light, HermitSignalMotion motion)
    {
        if (light <= 0.01f)
        {
            return;
        }

        float turn = MathF.Round(motion.CausticPhase * 48f) / 48f;
        float phase = turn * MathF.Tau;
        bool pulseHigh = MathF.Sin(phase) >= 0f;
        int density = light > 0.5f ? 3 : 2;
        uint patchA = light > 0.5f ? 0xFF3F99A0u : 0xFF2C6F78u;
        uint patchB = light > 0.5f ? 0xFF6DAE72u : 0xFF4C815Eu;
        px.FillEllipseDither(150f, 118f, 70f, 50f, patchA, density + (pulseHigh ? 1 : 0), 0);
        px.FillEllipseDither(360f, 104f, 82f, 56f, patchB, density + (pulseHigh ? 0 : 1), 2);
        px.FillEllipseDither(655f, 140f, 72f, 52f, patchA, density + (pulseHigh ? 0 : 1), 1);

        uint lineBright = light > 0.5f ? 0xFF6BC4C0u : 0xFF4A9098u;
        uint lineDim = light > 0.5f ? 0xFF3E8E98u : 0xFF2E6878u;
        int patternOffset = (int)MathF.Round(turn * 24f);
        for (int band = 0; band < 3; band++)
        {
            float baseY = 96f + (band * 38f);
            uint color = band == 0 ? lineBright : lineDim;
            for (int col = 4; col < px.Cols - 4; col += 2)
            {
                float x = px.DesignX(col);
                float y = baseY
                    + (MathF.Sin((x * 0.028f) + phase + (band * 1.1f)) * 6f)
                    + (MathF.Sin((x * 0.061f) - (phase * 0.6f)) * 2.4f);
                if (((col + patternOffset + band) & 3) >= 2)
                {
                    continue;
                }

                int row = px.BlockY(y);
                px.FillBlockRect(col, row, col + 2, row + 1, color);
            }
        }
    }

    private static void DrawPocket(in PixelPainter px)
    {
        px.FillEllipseDither(373f, 312f, 196f, 104f, 0xFF050916u, 10, 0);
        px.FillEllipseDither(373f, 312f, 132f, 70f, 0xFF030812u, 12, 0);
    }

    private static void DrawFish(in PixelPainter px, HermitSignalMotion motion)
    {
        Span<ShapePoint> tail = stackalloc ShapePoint[5];
        Span<ShapePoint> body = stackalloc ShapePoint[7];
        Span<ShapePoint> fin = stackalloc ShapePoint[4];
        Span<ShapePoint> highlight = stackalloc ShapePoint[4];
        Span<ShapePoint> belly = stackalloc ShapePoint[4];
        foreach ((float phaseOffset, float baseY, float scale, uint bodyColor, uint highlightColor, uint tailColor) in FishDefs)
        {
            float p = motion.FishPhase + phaseOffset;
            p -= MathF.Floor(p);
            float cx = px.SnapX(-42f + (p * 832f));
            float wiggle = MathF.Sin((p * MathF.Tau * 18f) + (phaseOffset * 9f));
            float cy = px.SnapY(baseY + (MathF.Sin((p * MathF.Tau * 3f) + (phaseOffset * 7f)) * 4f));
            float tailSwing = px.SnapY(wiggle * 5.5f * scale);

            tail[0] = new ShapePoint(cx - (11f * scale), cy);
            tail[1] = new ShapePoint(cx - (25f * scale), cy - (9f * scale) + tailSwing);
            tail[2] = new ShapePoint(cx - (19f * scale), cy + (tailSwing * 0.35f));
            tail[3] = new ShapePoint(cx - (25f * scale), cy + (9f * scale) + tailSwing);
            tail[4] = tail[0];
            px.FillPolygon(tail[..4], tailColor);
            px.StrokePolyline(tail, Ink, 3.0f);

            fin[0] = new ShapePoint(cx - (7f * scale), cy - (4.4f * scale));
            fin[1] = new ShapePoint(cx - (1f * scale), cy - (9f * scale));
            fin[2] = new ShapePoint(cx + (2f * scale), cy - (4.2f * scale));
            fin[3] = fin[0];
            px.FillPolygon(fin[..3], tailColor);
            px.StrokePolyline(fin, Ink, 2.8f);

            body[0] = new ShapePoint(cx + (17f * scale), cy);
            body[1] = new ShapePoint(cx + (7f * scale), cy - (6f * scale));
            body[2] = new ShapePoint(cx - (8f * scale), cy - (5f * scale));
            body[3] = new ShapePoint(cx - (13f * scale), cy);
            body[4] = new ShapePoint(cx - (8f * scale), cy + (5f * scale));
            body[5] = new ShapePoint(cx + (7f * scale), cy + (6f * scale));
            body[6] = body[0];
            px.FillPolygon(body[..6], bodyColor);

            belly[0] = new ShapePoint(cx + (13f * scale), cy + (1f * scale));
            belly[1] = new ShapePoint(cx + (6f * scale), cy + (6f * scale));
            belly[2] = new ShapePoint(cx - (8f * scale), cy + (5f * scale));
            belly[3] = new ShapePoint(cx - (11f * scale), cy + (1.5f * scale));
            px.FillPolygon(belly, tailColor);

            highlight[0] = new ShapePoint(cx + (14f * scale), cy - (0.8f * scale));
            highlight[1] = new ShapePoint(cx + (6f * scale), cy - (4.5f * scale));
            highlight[2] = new ShapePoint(cx - (7f * scale), cy - (4f * scale));
            highlight[3] = new ShapePoint(cx - (11f * scale), cy - (1.4f * scale));
            px.FillPolygon(highlight, highlightColor);
            px.StrokePolyline(body, Ink, 3.2f);

            int eyeX = px.BlockX(cx + (9f * scale));
            int eyeY = px.BlockY(cy - (2f * scale));
            px.FillBlockRect(eyeX, eyeY, eyeX + 2, eyeY + 2, 0xFFF2E4C5u);
            px.FillBlockRect(eyeX + 1, eyeY + 1, eyeX + 2, eyeY + 2, Ink);
        }
    }

    private static void DrawReefs(in PixelPainter px)
    {
        Span<ShapePoint> left =
        [
            new(0f, 412f), new(0f, 336f), new(26f, 328f), new(58f, 340f), new(92f, 354f),
            new(126f, 368f), new(164f, 382f), new(198f, 394f), new(232f, 406f), new(250f, 412f),
        ];
        px.FillPolygon(left, 0xFF040B18u);

        Span<ShapePoint> leftTop =
        [
            new(0f, 338f), new(26f, 330f), new(58f, 342f), new(92f, 356f), new(126f, 370f),
            new(164f, 384f), new(198f, 396f), new(156f, 402f), new(112f, 392f), new(66f, 378f),
            new(0f, 360f),
        ];
        px.FillPolygon(leftTop, 0xFF0C2438u);
        px.FillEllipseDither(92f, 366f, 110f, 22f, 0xFF071A2Du, 5, 0);

        Span<ShapePoint> ridge =
        [
            new(0f, 337f), new(26f, 329f), new(58f, 341f), new(92f, 355f),
            new(126f, 369f), new(164f, 383f), new(198f, 395f), new(232f, 407f),
        ];
        px.StrokePolyline(ridge, Ink, 3.2f);

        Span<ShapePoint> rim =
        [
            new(0f, 343f), new(26f, 335f), new(58f, 347f), new(92f, 361f),
            new(126f, 375f), new(164f, 389f), new(198f, 401f), new(226f, 410f),
        ];
        px.StrokePolyline(rim, 0xFF6FC4C4u, 2.2f);

        Span<ShapePoint> mid =
        [
            new(0f, 360f), new(66f, 378f), new(112f, 392f), new(156f, 402f),
        ];
        px.StrokePolyline(mid, 0xFF2C6874u, 2.4f);

        Span<ShapePoint> dashA = [new(30f, 349f), new(72f, 365f), new(120f, 381f)];
        px.StrokePolyline(dashA, 0xFF9BDDD6u, 2.2f);
        Span<ShapePoint> dashB = [new(108f, 391f), new(150f, 401f)];
        px.StrokePolyline(dashB, 0xFF5AA8B2u, 2.2f);
    }

    private static void DrawShelf(in PixelPainter px, float water, float light, HermitSignalMotion motion)
    {
        Span<ShapePoint> mass =
        [
            new(430f, 412f), new(448f, 396f), new(470f, 386f), new(484f, 382f), new(540f, 380f),
            new(552f, 362f), new(562f, 346f), new(590f, 343f), new(650f, 341f), new(705f, 339f),
            new(747f, 333f), new(747f, 412f),
        ];
        px.FillPolygon(mass, 0xFF040B18u);

        Span<ShapePoint> cliff =
        [
            new(544f, 384f), new(548f, 383f), new(562f, 389f), new(620f, 392f), new(700f, 390f),
            new(744f, 382f), new(747f, 412f), new(544f, 412f),
        ];
        px.FillPolygon(cliff, 0xFF07182Au);

        Span<ShapePoint> cliffLight =
        [
            new(548f, 383f), new(562f, 389f), new(620f, 392f), new(630f, 412f), new(548f, 412f),
        ];
        px.FillPolygon(cliffLight, 0xFF0A2135u);

        Span<ShapePoint> cliffDark =
        [
            new(650f, 391f), new(700f, 390f), new(744f, 382f), new(747f, 412f), new(640f, 412f),
        ];
        px.FillPolygon(cliffDark, 0xFF04101Fu);

        Span<ShapePoint> topFace =
        [
            new(474f, 388f), new(486f, 383f), new(538f, 381f), new(550f, 366f), new(562f, 349f),
            new(590f, 346f), new(650f, 344f), new(705f, 342f), new(744f, 337f), new(744f, 382f),
            new(700f, 390f), new(620f, 392f), new(562f, 389f), new(548f, 383f),
        ];
        px.FillPolygon(topFace, 0xFF123449u);

        Span<ShapePoint> topRidge =
        [
            new(562f, 349f), new(590f, 346f), new(650f, 344f), new(705f, 342f), new(744f, 337f),
            new(744f, 346f), new(705f, 351f), new(650f, 353f), new(590f, 355f), new(566f, 358f),
        ];
        px.FillPolygon(topRidge, 0xFF1C5266u);

        Span<ShapePoint> pad =
        [
            new(478f, 387f), new(486f, 383f), new(538f, 381f), new(548f, 386f), new(542f, 392f),
            new(490f, 393f),
        ];
        px.FillPolygon(pad, 0xFF183F50u);

        Span<ShapePoint> ridgeLine =
        [
            new(562f, 349f), new(590f, 346f), new(650f, 344f), new(705f, 342f), new(744f, 337f),
        ];
        px.StrokePolyline(ridgeLine, Ink, 3.2f);

        Span<ShapePoint> ridgeHi =
        [
            new(560f, 354f), new(596f, 351f), new(650f, 349f), new(704f, 347f), new(738f, 342f),
        ];
        px.StrokePolyline(ridgeHi, 0xFFA8E4DCu, 2.2f);

        Span<ShapePoint> padLine =
        [
            new(474f, 388f), new(486f, 383f), new(538f, 381f), new(552f, 362f),
        ];
        px.StrokePolyline(padLine, Ink, 3.2f);

        Span<ShapePoint> padHi =
        [
            new(480f, 391f), new(490f, 386f), new(536f, 384f), new(548f, 368f),
        ];
        px.StrokePolyline(padHi, light > 0.5f ? 0xFFF09A54u : 0xFFB06132u, 2.2f);

        Span<ShapePoint> lip =
        [
            new(548f, 386f), new(570f, 392f), new(620f, 393f), new(700f, 390f), new(744f, 382f),
        ];
        px.StrokePolyline(lip, Ink, 3.2f);

        Span<ShapePoint> tickA = [new(604f, 398f), new(648f, 402f)];
        px.StrokePolyline(tickA, 0xFF2E6B78u, 2.4f);
        Span<ShapePoint> tickB = [new(676f, 386f), new(712f, 382f)];
        px.StrokePolyline(tickB, 0xFF2E6B78u, 2.4f);
        px.FillEllipseDither(668f, 392f, 74f, 22f, 0xFF030B14u, 5, 0);

        const float PoolCx = 648f;
        const float PoolCy = 375f;
        px.FillEllipse(PoolCx, PoolCy + 1.2f, 68f, 15.8f, Ink);
        px.FillEllipse(PoolCx, PoolCy, 60f, 12.5f, 0xFF194657u);
        px.FillEllipse(PoolCx, PoolCy, 55f, 10f, 0xFF0E3D54u);
        px.FillEllipse(PoolCx, PoolCy + 0.8f, 49f, 7.5f, 0xFF15637Au);
        px.FillEllipse(PoolCx - 4f, PoolCy - 1.5f, 34f, 4.5f, 0xFF2E7F87u);
        px.StrokeArc(PoolCx - 8f, PoolCy - 1.5f, 26f, -2.70f, -1.55f, 0xFFF2E4C5u, 2.4f, 12);
        px.StrokeArc(PoolCx + 6f, PoolCy + 2f, 23f, 0.35f, 1.55f, 0xFF7FD7D0u, 2.2f, 12);

        float ripplePhase = MathF.Round(motion.WaterPhase * 48f) / 48f * MathF.Tau;
        float wobble = MathF.Sin(ripplePhase);
        int extraCols = wobble > 0.25f ? 1 : wobble < -0.25f ? -1 : 0;
        int rippleCols = Math.Max(2, (int)MathF.Round(44f / px.CellW));
        int rippleColsB = Math.Max(2, (int)MathF.Round(36f / px.CellW));
        uint rippleTone = water < 0.25f ? 0xFF5F98A0u : 0xFFBCEEE6u;
        int rx = px.BlockX(PoolCx - 6f - 22f);
        int ry = px.BlockY(PoolCy + 3f);
        px.FillBlockRect(rx, ry, rx + rippleCols + extraCols, ry + 1, rippleTone);
        int rxB = px.BlockX(PoolCx + 9f - 18f);
        int ryB = px.BlockY(PoolCy + 6f);
        px.FillBlockRect(rxB, ryB, rxB + rippleColsB - extraCols, ryB + 1, 0xFF8FD8D2u);
        px.FillCells(PoolCx - 24f, PoolCy - 4.6f, Math.Max(3, (int)MathF.Round(16f / px.CellW)), 1, 0xFFF2E4C5u);
    }

    private static void DrawSubmarine(in PixelPainter px, float light, HermitSignalMotion motion)
    {
        float travel = Math.Clamp(motion.SubmarineTravel, 0f, 1f);
        float sx = px.SnapX(196f + (MathF.Sin(travel * MathF.Tau) * 58f));
        float sy = px.SnapY(158f + (motion.SubmarineBob * 2.2f));
        float lightBase = MathF.Max(light, 0.45f);

        if (light > 0.01f)
        {
            int glow = light > 0.5f ? 4 : 3;
            px.FillEllipseDither(sx, sy, 104f, 54f, 0xFF2E8B96u, glow, 0);
            px.FillEllipseDither(sx + 67f, sy + 1f, 40f, 30f, 0xFFD89A4Au, glow + 1, 2);
        }

        px.StrokeLine(sx - 80f, sy, sx - 112f, sy, Ink, 8f);
        px.StrokeLine(sx - 81f, sy, sx - 104f, sy, 0xFF7FD7D0u, 2.4f);

        Span<ShapePoint> finInk = stackalloc ShapePoint[4];
        Span<ShapePoint> finFill = stackalloc ShapePoint[4];
        finInk[0] = new ShapePoint(sx - 54f, sy - 14f);
        finInk[1] = new ShapePoint(sx - 72f, sy - 29f);
        finInk[2] = new ShapePoint(sx - 80f, sy - 28f);
        finInk[3] = new ShapePoint(sx - 66f, sy - 6f);
        px.FillPolygon(finInk, Ink);
        finFill[0] = new ShapePoint(sx - 56f, sy - 14f);
        finFill[1] = new ShapePoint(sx - 70f, sy - 25f);
        finFill[2] = new ShapePoint(sx - 76f, sy - 25f);
        finFill[3] = new ShapePoint(sx - 65f, sy - 9f);
        px.FillPolygon(finFill, 0xFF1E5670u);

        finInk[0] = new ShapePoint(sx - 54f, sy + 14f);
        finInk[1] = new ShapePoint(sx - 72f, sy + 29f);
        finInk[2] = new ShapePoint(sx - 80f, sy + 28f);
        finInk[3] = new ShapePoint(sx - 66f, sy + 6f);
        px.FillPolygon(finInk, Ink);
        finFill[0] = new ShapePoint(sx - 56f, sy + 14f);
        finFill[1] = new ShapePoint(sx - 70f, sy + 25f);
        finFill[2] = new ShapePoint(sx - 76f, sy + 25f);
        finFill[3] = new ShapePoint(sx - 65f, sy + 9f);
        px.FillPolygon(finFill, 0xFF1E5670u);

        px.FillCircle(sx - 80f, sy, 5.5f, Ink);
        px.FillCircle(sx - 80f, sy, 3.2f, 0xFFD1B58Du);

        // Tower drawn behind the hull so its base tucks into the pressure hull.
        Span<ShapePoint> towerInk = stackalloc ShapePoint[6];
        Span<ShapePoint> towerFill = stackalloc ShapePoint[6];
        towerInk[0] = new ShapePoint(sx - 22f, sy - 8f);
        towerInk[1] = new ShapePoint(sx - 17f, sy - 44f);
        towerInk[2] = new ShapePoint(sx - 12f, sy - 48f);
        towerInk[3] = new ShapePoint(sx + 12f, sy - 48f);
        towerInk[4] = new ShapePoint(sx + 17f, sy - 44f);
        towerInk[5] = new ShapePoint(sx + 22f, sy - 8f);
        px.FillPolygon(towerInk, Ink);

        towerFill[0] = new ShapePoint(sx - 18f, sy - 12f);
        towerFill[1] = new ShapePoint(sx - 14f, sy - 42f);
        towerFill[2] = new ShapePoint(sx - 10f, sy - 45f);
        towerFill[3] = new ShapePoint(sx + 10f, sy - 45f);
        towerFill[4] = new ShapePoint(sx + 14f, sy - 42f);
        towerFill[5] = new ShapePoint(sx + 18f, sy - 12f);
        px.FillPolygon(towerFill, 0xFF1D576Cu);

        px.StrokeLine(sx - 11f, sy - 40f, sx - 14f, sy - 16f, 0xFF3FA0A8u, 2.2f);
        px.StrokeLine(sx + 9f, sy - 39f, sx + 12f, sy - 16f, 0xFF0A2439u, 2.2f);

        px.FillCapsule(sx - 15f, sy - 52f, 30f, 7f, Ink);
        px.FillCapsule(sx - 12.5f, sy - 50.5f, 25f, 4f, 0xFF2A6D7Eu);
        px.FillRect(sx - 9f, sy - 50f, 12f, 1.8f, 0xFF7FD0CCu);

        px.StrokeLine(sx + 3f, sy - 49f, sx + 3f, sy - 68f, Ink, 4.2f);
        px.StrokeLine(sx + 3f, sy - 68f, sx + 17f, sy - 68f, Ink, 4.2f);
        px.StrokeLine(sx + 3f, sy - 50f, sx + 3f, sy - 67f, 0xFFB9D6D2u, 1.8f);
        px.StrokeLine(sx + 3f, sy - 67f, sx + 16f, sy - 67f, 0xFFB9D6D2u, 1.8f);
        px.FillCircle(sx + 17f, sy - 68f, 3.6f, Ink);
        px.FillCircle(sx + 17f, sy - 68f, 2.2f, 0xFFF6C86Eu);

        px.FillCircle(sx + 8f, sy - 36f, 3.6f, Ink);
        px.FillCircle(sx + 8f, sy - 36f, 2.4f, lightBase > 0.6f ? 0xFFEF8C3Fu : 0xFFB05E2Eu);

        // Hull covers the tower base; the saddle collar then welds both together.
        px.FillCapsule(sx - 66f, sy - 24f, 132f, 49f, Ink);
        px.FillCapsule(sx - 63f, sy - 21f, 126f, 43f, 0xFF184C63u);
        px.FillCapsule(sx - 59f, sy - 20f, 118f, 11f, 0xFF2B7180u);
        px.FillCapsule(sx - 57f, sy + 9f, 114f, 10f, 0xFF0A2439u);
        px.FillEllipseDither(sx + 4f, sy + 12f, 54f, 10f, 0xFF071C31u, 5, 0);

        Span<ShapePoint> topLine =
        [
            new(sx - 46f, sy - 13f), new(sx - 24f, sy - 17f),
            new(sx + 16f, sy - 17f), new(sx + 42f, sy - 13f),
        ];
        px.StrokePolyline(topLine, 0xFF8ADBD5u, 2.2f);
        Span<ShapePoint> plateA = [new(sx - 38f, sy + 12f), new(sx - 8f, sy + 14f)];
        px.StrokePolyline(plateA, 0xFF3A8896u, 2.2f);
        Span<ShapePoint> plateB = [new(sx + 22f, sy + 12f), new(sx + 46f, sy + 8f)];
        px.StrokePolyline(plateB, 0xFF3A8896u, 2.2f);

        px.FillCapsule(sx - 24f, sy - 29f, 48f, 12f, Ink);
        px.FillCapsule(sx - 21f, sy - 27f, 42f, 8f, 0xFF225D72u);
        px.FillCapsule(sx - 17f, sy - 26f, 34f, 3.5f, 0xFF8ADBD5u);

        foreach ((float offset, uint color) in Portholes)
        {
            float pxc = sx + offset;
            float pyc = sy - 1f;
            px.FillCircle(pxc, pyc, 8.8f, Ink);
            px.FillCircle(pxc, pyc, 7.6f, 0xFFC9A875u);
            px.FillCircle(pxc, pyc, 5.8f, color);
            px.FillCircle(pxc, pyc, 3.6f, 0xFF0A2236u);
            px.FillCircle(pxc - 1.8f, pyc - 2.2f, 1.7f, 0xFFF8F4DCu);
        }

        px.FillCircle(sx + 64f, sy + 1f, 4.6f, Ink);
        px.FillCircle(sx + 64f, sy + 1f, 2.8f, 0xFFF8D98Au);

        for (int i = 0; i < 3; i++)
        {
            float phase = motion.SonarPhase + (i * 0.3f);
            phase -= MathF.Floor(phase);
            float radius = MathF.Round((34f + (phase * 78f)) / px.CellW) * px.CellW;
            uint color = phase < 0.34f ? 0xFFB7E36Au : phase < 0.68f ? 0xFF6FA66Au : 0xFF4A7A62u;
            if (light < 0.35f && phase >= 0.34f)
            {
                color = 0xFF355F5Au;
            }

            px.StrokeArc(sx + 66f, sy + 1f, radius, -0.55f, 0.30f, color, 2.4f, 10);
        }
    }

    private static void DrawRadio(in PixelPainter px, float light, HermitSignalMotion motion)
    {
        const float Cx = 508f;
        const float Cy = 361f;
        const float Tilt = -0.06f;
        ShapePoint T(float x, float y) => Rot(Cx, Cy, Tilt, x, y);

        if (light > 0.01f)
        {
            bool flickHigh = motion.RadioFlicker >= 0.5f;
            int lvl = light > 0.5f ? (flickHigh ? 5 : 4) : 3;
            px.FillEllipseDither(Cx - 6f, Cy - 2f, 90f, 58f, 0xFFD98C44u, lvl, 0);
            px.FillEllipseDither(Cx - 14f, Cy, 48f, 38f, 0xFF2E8B96u, lvl + 1, 2);
        }

        px.FillEllipse(Cx + 1f, Cy + 22f, 32f, 6.8f, 0xFF030B14u);
        int underLevel = motion.RadioFlicker >= 0.5f ? 5 : 4;
        px.FillEllipseDither(Cx, Cy + 22f, 44f, 7.5f, 0xFFD98545u, underLevel, 0);

        ShapePoint handle0 = T(-15f, -19f);
        ShapePoint handle1 = T(-15f, -36f);
        ShapePoint handle2 = T(12f, -37f);
        ShapePoint handle3 = T(14f, -19f);
        px.StrokeCubicBezier(handle0.X, handle0.Y, handle1.X, handle1.Y, handle2.X, handle2.Y, handle3.X, handle3.Y, Ink, 6.2f, 12);
        px.StrokeCubicBezier(handle0.X, handle0.Y, handle1.X, handle1.Y, handle2.X, handle2.Y, handle3.X, handle3.Y, 0xFFD1B58Du, 2.8f, 12);

        ShapePoint antBase = T(18f, -19f);
        ShapePoint antTip = T(15f, -63f);
        px.StrokeLine(antBase.X, antBase.Y, antTip.X, antTip.Y, Ink, 4.2f);
        px.StrokeLine(antBase.X, antBase.Y, antTip.X, antTip.Y, 0xFFBFD8D0u, 2.0f);

        px.FillRotRect(Cx, Cy, Tilt, -28f, -21f, 56f, 43f, Ink);
        px.FillRotRect(Cx, Cy, Tilt, -25f, -18f, 50f, 37f, 0xFFC8543Cu);
        px.FillRotRect(Cx, Cy, Tilt, -24f, -17f, 48f, 8f, 0xFFE37B55u);
        px.FillRotRect(Cx, Cy, Tilt, -24f, 10f, 48f, 8f, 0xFF7C2E24u);
        ShapePoint bodyHi0 = T(-21f, -13f);
        ShapePoint bodyHi1 = T(-8f, -13f);
        px.StrokeLine(bodyHi0.X, bodyHi0.Y, bodyHi1.X, bodyHi1.Y, 0xFFF2C08Cu, 2.2f);

        ShapePoint screen = T(-8f, 0f);
        float scx = screen.X;
        float scy = screen.Y;
        px.FillCircle(scx, scy, 16.4f, Ink);
        px.FillCircle(scx, scy, 14.8f, 0xFFD1B58Du);
        px.FillCircle(scx, scy, 12.6f, 0xFF0E3F46u);
        px.FillCircle(scx, scy, 10.4f, 0xFF246A62u);
        px.FillCircle(scx - 2.2f, scy - 2.4f, 6.4f, 0xFF4C9B7Cu);
        px.FillCircle(scx - 3.0f, scy - 3.2f, 3.2f, 0xFFE9F5A6u);
        px.StrokeArc(scx, scy, 10.2f, 0.45f, 1.75f, 0xFF0B4346u, 2.0f, 10);
        px.StrokeCircle(scx, scy, 7.2f, 0xFF0B4346u, 2.0f);
        float quantPhase = MathF.Floor(motion.SonarPhase * 32f) / 32f;
        float sweep = -2.2f + (quantPhase * MathF.Tau);
        float sweepX = scx + (MathF.Cos(sweep) * 10.5f);
        float sweepY = scy + (MathF.Sin(sweep) * 10.5f);
        px.StrokeLine(scx, scy, sweepX, sweepY, 0xFF0A3A3Cu, 2.0f);
        float blipAngle = sweep + 1.9f;
        px.FillCells(scx + (MathF.Cos(blipAngle) * 6.4f), scy + (MathF.Sin(blipAngle) * 6.4f), 1, 1, 0xFFE75A3Fu);
        px.StrokeArc(scx, scy, 13.8f, -2.75f, -1.85f, 0xFFF2E4C5u, 2.2f, 8);

        DrawKnob(px, T(16f, -11f), 4.2f, Tilt);
        for (int i = 0; i < 2; i++)
        {
            ShapePoint lamp = T(12f + (i * 8f), 4f);
            bool on = i == 0 || motion.RadioFlicker >= 0.35f;
            px.FillCircle(lamp.X, lamp.Y, 2.8f, Ink);
            px.FillCircle(lamp.X, lamp.Y, 1.8f, on ? RadioLampColors[i] : 0xFF5A3A2Au);
        }

        for (int i = 0; i < 3; i++)
        {
            ShapePoint ga = T(10f, 10f + (i * 3.4f));
            ShapePoint gb = T(21f, 10f + (i * 3.4f));
            px.StrokeLine(ga.X, ga.Y, gb.X, gb.Y, 0xFF5A2A22u, 2.0f);
        }

        px.FillCircle(antTip.X, antTip.Y, 4.4f, Ink);
        uint tipColor = motion.RadioFlicker >= 0.5f ? 0xFFFFB45Eu : 0xFFC98A48u;
        px.FillCircle(antTip.X, antTip.Y, 2.8f, tipColor);
        px.FillCells(antTip.X - 1f, antTip.Y - 1f, 1, 1, 0xFFF2E4C5u);

        for (int i = 0; i < 3; i++)
        {
            float phase = motion.SonarPhase + (i * 0.25f);
            phase -= MathF.Floor(phase);
            float radius = MathF.Round((14f + (phase * 22f)) / px.CellW) * px.CellW;
            uint baseColor = i == 0 ? 0xFFE75A3Fu : 0xFFB7E36Au;
            uint dimColor = i == 0 ? 0xFF9C3F2Du : 0xFF5F8C4Eu;
            uint color = phase < 0.5f ? baseColor : dimColor;
            if (light < 0.25f && phase >= 0.5f)
            {
                color = 0xFF4E5B4Du;
            }

            px.StrokeArc(antTip.X, antTip.Y - 1f, radius, -2.35f, -1.45f, color, 2.2f, 8);
        }
    }

    private static void DrawKelp(in PixelPainter px, HermitSignalMotion motion)
    {
        Span<ShapePoint> leaf = stackalloc ShapePoint[5];
        for (int i = 0; i < KelpStrands.Length; i++)
        {
            (float baseX, float baseY, float height, float bendBase, float width, float phase) = KelpStrands[i];
            float sway = px.SnapX(motion.KelpSway * (5f + (phase * 2f)));
            float bend = bendBase + (sway * 0.9f);
            float x1 = baseX + (bend * 0.2f);
            float y1 = baseY - (height * 0.36f);
            float x2 = baseX + (bend * 0.7f) + (sway * 0.5f);
            float y2 = baseY - (height * 0.72f);
            float x3 = baseX + bend + (sway * 0.5f);
            float y3 = baseY - height;

            px.StrokeCubicBezier(baseX, baseY, x1, y1, x2, y2, x3, y3, Ink, width + 4f, 16);
            px.StrokeCubicBezier(baseX, baseY, x1, y1, x2, y2, x3, y3, 0xFF1A6470u, width, 16);
            px.StrokeCubicBezier(baseX - 1.8f, baseY, x1 - 1.8f, y1, x2 - 1.8f, y2, x3 - 1.8f, y3, 0xFF6FC4C4u, width * 0.34f, 14);

            for (int l = 0; l < 2; l++)
            {
                float t = l == 0 ? 0.42f : 0.70f;
                ShapePoint at = CubicAt(baseX, baseY, x1, y1, x2, y2, x3, y3, t);
                float side = ((i + l) % 2) == 0 ? 1f : -1f;
                float length = width * (2.6f - (l * 0.35f));
                float rise = 16f - (l * 2f);
                float leafSway = sway * 0.6f;
                leaf[0] = new ShapePoint(at.X, at.Y);
                leaf[1] = new ShapePoint(at.X + (side * length * 0.45f), at.Y - (rise * 0.55f) + (leafSway * 0.2f));
                leaf[2] = new ShapePoint(at.X + (side * length) + leafSway, at.Y - rise);
                leaf[3] = new ShapePoint(at.X + (side * length * 0.40f), at.Y + 2f);
                leaf[4] = leaf[0];
                px.FillPolygon(leaf[..4], l == 0 ? 0xFF207985u : 0xFF2A8790u);
                px.StrokePolyline(leaf, Ink, 3.0f);
                px.StrokeLine(leaf[0].X, leaf[0].Y, leaf[2].X, leaf[2].Y, 0xFF8ADBD5u, 2.0f);
            }
        }
    }

    private static void DrawDetails(in PixelPainter px, float particles, HermitSignalMotion motion)
    {
        float bubbleBase = 0.35f + (0.65f * particles);
        float phase = MathF.Round(motion.WaterPhase * 48f) / 48f * MathF.Tau;
        bool bubbleBright = bubbleBase >= 0.65f;
        uint bubbleRing = bubbleBright ? 0xFF56D5C6u : 0xFF2F7F86u;
        uint bubbleHi = bubbleBright ? 0xFFF2E4C5u : 0xFF8FBDB8u;
        foreach ((float bx, float by, float radius, float bubblePhase) in Bubbles)
        {
            _ = radius;
            float y = px.SnapY(by + (MathF.Sin(phase + bubblePhase) * 3.5f));
            int cellX = px.BlockX(px.SnapX(bx));
            int cellY = px.BlockY(y);
            px.FillBlockRect(cellX, cellY, cellX + 2, cellY + 2, bubbleRing);
            px.FillBlockRect(cellX, cellY, cellX + 1, cellY + 1, bubbleHi);
        }

        if (particles > 0.01f)
        {
            float turn = MathF.Round(motion.CausticPhase * 48f) / 48f;
            float causticPulse = 0.7f + (0.3f * MathF.Sin(turn * MathF.Tau));
            bool bright = causticPulse >= 0.7f && particles >= 0.5f;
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
                    0 => bright ? 0xFF8FBF5Eu : 0xFF4F7A4Au,
                    1 => bright ? 0xFF56B5B0u : 0xFF2A6F78u,
                    _ => bright ? 0xFFD9CBAAu : 0xFF8C8B7Cu,
                };
                int cells = radius > 2.35f ? 2 : 1;
                px.FillCells(px.SnapX(x), px.SnapY(y), cells, cells, color);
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

    private static void DrawKnob(in PixelPainter px, ShapePoint p, float radius, float tilt)
    {
        px.FillCircle(p.X, p.Y, radius + 1.6f, Ink);
        px.FillCircle(p.X, p.Y, radius, 0xFFD5A349u);
        px.FillCircle(p.X, p.Y, radius * 0.55f, 0xFF6E4526u);
        float dx = MathF.Cos(tilt) * radius * 0.62f;
        float dy = MathF.Sin(tilt) * radius * 0.62f;
        px.StrokeLine(p.X, p.Y, p.X + dx, p.Y + dy - (radius * 0.55f), Ink, 2.0f);
    }

    private static ShapePoint Rot(float cx, float cy, float angle, float x, float y)
    {
        float c = MathF.Cos(angle);
        float s = MathF.Sin(angle);
        return new ShapePoint(cx + (x * c) - (y * s), cy + (x * s) + (y * c));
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

    /// <summary>
    /// Coarse pixel-block painter: snaps every background form onto a shared grid
    /// of square canvas blocks so curves, outlines and fills step like pixel art.
    /// </summary>
    private readonly struct PixelPainter
    {
        private readonly Canvas _canvas;
        private readonly float _sx;
        private readonly float _sy;
        private readonly int _width;
        private readonly int _height;

        public PixelPainter(Canvas canvas, in View v)
        {
            _canvas = canvas;
            _sx = v.Sx;
            _sy = v.Sy;
            _width = canvas.Width;
            _height = canvas.Height;
            int block = (int)MathF.Round(2.6f * v.Scale);
            Block = Math.Clamp(block, 2, 6);
        }

        public int Block { get; }

        public int Cols => (_width + Block - 1) / Block;

        public int Rows => (_height + Block - 1) / Block;

        public float Sx => _sx;

        public float Sy => _sy;

        public float CellW => Block / _sx;

        public float CellH => Block / _sy;

        public float SnapX(float x) => MathF.Round((x * _sx) / Block) * Block / _sx;

        public float SnapY(float y) => MathF.Round((y * _sy) / Block) * Block / _sy;

        public int BlockX(float x) => (int)MathF.Floor((x * _sx) / Block);

        public int BlockY(float y) => (int)MathF.Floor((y * _sy) / Block);

        public float DesignX(int blockCol) => ((blockCol + 0.5f) * Block) / _sx;

        public float DesignY(int blockRow) => ((blockRow + 0.5f) * Block) / _sy;

        public void FillCells(float x, float y, int cols, int rows, uint color)
        {
            int bx = BlockX(x);
            int by = BlockY(y);
            FillBlockRect(bx, by, bx + Math.Max(1, cols), by + Math.Max(1, rows), color);
        }

        public void FillRect(float x, float y, float w, float h, uint color)
        {
            if (w <= 0f || h <= 0f || (color >> 24) == 0u)
            {
                return;
            }

            int bx0 = (int)MathF.Floor((x * _sx) / Block);
            int bx1 = (int)MathF.Ceiling(((x + w) * _sx) / Block);
            int by0 = (int)MathF.Floor((y * _sy) / Block);
            int by1 = (int)MathF.Ceiling(((y + h) * _sy) / Block);
            if (bx1 <= bx0)
            {
                bx1 = bx0 + 1;
            }

            if (by1 <= by0)
            {
                by1 = by0 + 1;
            }

            FillBlockRect(bx0, by0, bx1, by1, color);
        }

        public void FillBlockRect(int bx0, int by0, int bx1, int by1, uint color)
        {
            if (bx1 <= bx0 || by1 <= by0 || (color >> 24) == 0u)
            {
                return;
            }

            int c0 = Math.Max(0, bx0);
            int c1 = Math.Min(Cols, bx1);
            int r0 = Math.Max(0, by0);
            int r1 = Math.Min(Rows, by1);
            if (c0 >= c1 || r0 >= r1)
            {
                return;
            }

            int x0 = c0 * Block;
            int x1 = Math.Min(_width, c1 * Block);
            int len = x1 - x0;
            Span<uint> pixels = _canvas.Pixels;
            bool opaque = (color >> 24) == 0xFFu;
            for (int by = r0; by < r1; by++)
            {
                int y0 = by * Block;
                int y1 = Math.Min(_height, y0 + Block);
                for (int y = y0; y < y1; y++)
                {
                    int row = (y * _width) + x0;
                    if (opaque)
                    {
                        pixels.Slice(row, len).Fill(color);
                    }
                    else
                    {
                        for (int i = 0; i < len; i++)
                        {
                            pixels[row + i] = Blend.Over(pixels[row + i], color);
                        }
                    }
                }
            }
        }

        public void DitherSeam(float yDesign, float thickness, uint upper, uint lower)
        {
            int by0 = Math.Max(0, BlockY(yDesign - (thickness * 0.5f)));
            int by1 = Math.Min(Rows, BlockY(yDesign + (thickness * 0.5f)) + 1);
            int span = Math.Max(1, by1 - by0);
            int cols = Cols;
            for (int by = by0; by < by1; by++)
            {
                int threshold = 4 + (((by - by0) * 9) / span);
                for (int bx = 0; bx < cols; bx++)
                {
                    uint color = Dither.Bayer4(bx, by) < threshold ? lower : upper;
                    FillBlockRect(bx, by, bx + 1, by + 1, color);
                }
            }
        }

        public void FillPolygon(ReadOnlySpan<ShapePoint> points, uint color) =>
            FillPolygonCore(points, color, 16, 0);

        public void FillPolygonDither(ReadOnlySpan<ShapePoint> points, uint color, int level, int shift) =>
            FillPolygonCore(points, color, level, shift);

        private void FillPolygonCore(ReadOnlySpan<ShapePoint> points, uint color, int ditherLevel, int ditherShift)
        {
            if (points.Length < 3 || (color >> 24) == 0u)
            {
                return;
            }

            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < points.Length; i++)
            {
                float py = points[i].Y * _sy;
                minY = Math.Min(minY, py);
                maxY = Math.Max(maxY, py);
            }

            int by0 = Math.Max(0, (int)MathF.Floor(minY / Block));
            int by1 = Math.Min(Rows - 1, (int)MathF.Ceiling(maxY / Block));
            if (by0 > by1)
            {
                return;
            }

            Span<float> xs = stackalloc float[64];
            int cols = Cols;
            for (int by = by0; by <= by1; by++)
            {
                float sampleY = (by + 0.5f) * Block;
                int count = 0;
                for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
                {
                    ShapePoint a = points[i];
                    ShapePoint b = points[j];
                    float ay = a.Y * _sy;
                    float byA = b.Y * _sy;
                    if ((ay > sampleY) != (byA > sampleY) && count < xs.Length)
                    {
                        float ax = a.X * _sx;
                        float bx = b.X * _sx;
                        xs[count++] = ax + (((sampleY - ay) / (byA - ay)) * (bx - ax));
                    }
                }

                if (count < 2)
                {
                    continue;
                }

                xs[..count].Sort();
                for (int i = 0; i + 1 < count; i += 2)
                {
                    float xStart = xs[i];
                    float xEnd = xs[i + 1];
                    if (xEnd <= xStart)
                    {
                        continue;
                    }

                    int bx0 = (int)MathF.Ceiling((xStart / Block) - 0.5f);
                    int bx1 = (int)MathF.Ceiling((xEnd / Block) - 0.5f);
                    int c0 = Math.Max(0, bx0);
                    int c1 = Math.Min(cols, bx1);
                    if (c0 >= c1)
                    {
                        continue;
                    }

                    if (ditherLevel >= 16)
                    {
                        FillBlockRect(c0, by, c1, by + 1, color);
                        continue;
                    }

                    int run = -1;
                    for (int bx = c0; bx < c1; bx++)
                    {
                        bool on = Dither.Bayer4(bx + ditherShift, by) < ditherLevel;
                        if (on)
                        {
                            if (run < 0)
                            {
                                run = bx;
                            }
                        }
                        else if (run >= 0)
                        {
                            FillBlockRect(run, by, bx, by + 1, color);
                            run = -1;
                        }
                    }

                    if (run >= 0)
                    {
                        FillBlockRect(run, by, c1, by + 1, color);
                    }
                }
            }
        }

        public void FillCircle(float cx, float cy, float radius, uint color) =>
            FillEllipse(cx, cy, radius, radius, color);

        public void FillEllipse(float cx, float cy, float rx, float ry, uint color) =>
            FillEllipseDither(cx, cy, rx, ry, color, 16, 0);

        public void FillEllipseDither(float cx, float cy, float rx, float ry, uint color, int level, int shift)
        {
            if (rx <= 0f || ry <= 0f || (color >> 24) == 0u)
            {
                return;
            }

            if (rx * _sx < Block * 0.75f && ry * _sy < Block * 0.75f)
            {
                int tinyX = BlockX(cx);
                int tinyY = BlockY(cy);
                FillBlockRect(tinyX, tinyY, tinyX + 1, tinyY + 1, color);
                return;
            }

            int by0 = Math.Max(0, BlockY(cy - ry));
            int by1 = Math.Min(Rows - 1, BlockY(cy + ry));
            for (int by = by0; by <= by1; by++)
            {
                float dy = (((by + 0.5f) * Block) / _sy) - cy;
                float ny = dy / ry;
                if (ny <= -1f || ny >= 1f)
                {
                    continue;
                }

                float span = rx * MathF.Sqrt(1f - (ny * ny));
                FillBlockSpanDesign(by, cx - span, cx + span, color, level, shift);
            }
        }

        public void FillCapsule(float x, float y, float w, float h, uint color)
        {
            if (w <= 0f || h <= 0f || (color >> 24) == 0u)
            {
                return;
            }

            float r = MathF.Min(w, h) * 0.5f;
            if (r <= 0f)
            {
                return;
            }

            int by0 = Math.Max(0, BlockY(y));
            int by1 = Math.Min(Rows - 1, BlockY(y + h));
            for (int by = by0; by <= by1; by++)
            {
                float designY = ((by + 0.5f) * Block) / _sy;
                if (w >= h)
                {
                    float dy = designY - (y + (h * 0.5f));
                    float ady = MathF.Abs(dy);
                    if (ady >= r)
                    {
                        continue;
                    }

                    float half = MathF.Sqrt((r * r) - (ady * ady));
                    FillBlockSpanDesign(by, x + r - half, x + w - r + half, color, 16, 0);
                }
                else
                {
                    float cy0 = y + r;
                    float cy1 = y + h - r;
                    float nearest = Math.Clamp(designY, cy0, cy1);
                    float dy = designY - nearest;
                    float ady = MathF.Abs(dy);
                    if (ady >= r)
                    {
                        continue;
                    }

                    float half = MathF.Sqrt((r * r) - (ady * ady));
                    FillBlockSpanDesign(by, x + r - half, x + r + half, color, 16, 0);
                }
            }
        }

        private void FillBlockSpanDesign(int by, float xStart, float xEnd, uint color, int level, int shift)
        {
            if (xEnd <= xStart)
            {
                return;
            }

            int bx0 = (int)MathF.Ceiling(((xStart * _sx) / Block) - 0.5f);
            int bx1 = (int)MathF.Ceiling(((xEnd * _sx) / Block) - 0.5f);
            int c0 = Math.Max(0, bx0);
            int c1 = Math.Min(Cols, bx1);
            if (c0 >= c1)
            {
                return;
            }

            if (level >= 16)
            {
                FillBlockRect(c0, by, c1, by + 1, color);
                return;
            }

            int run = -1;
            for (int bx = c0; bx < c1; bx++)
            {
                bool on = Dither.Bayer4(bx + shift, by) < level;
                if (on)
                {
                    if (run < 0)
                    {
                        run = bx;
                    }
                }
                else if (run >= 0)
                {
                    FillBlockRect(run, by, bx, by + 1, color);
                    run = -1;
                }
            }

            if (run >= 0)
            {
                FillBlockRect(run, by, c1, by + 1, color);
            }
        }

        public void StrokePolyline(ReadOnlySpan<ShapePoint> points, uint color, float widthDesign)
        {
            if (points.Length == 0 || (color >> 24) == 0u)
            {
                return;
            }

            float scale = (_sx + _sy) * 0.5f;
            int blocks = Math.Max(1, (int)MathF.Round(widthDesign * scale / Block));
            int lo = (blocks - 1) >> 1;
            int hi = blocks >> 1;
            if (points.Length == 1)
            {
                StampBlock(points[0], lo, hi, color);
                return;
            }

            int lastBx = int.MinValue;
            int lastBy = int.MinValue;
            for (int i = 1; i < points.Length; i++)
            {
                float ax = points[i - 1].X * _sx;
                float ay = points[i - 1].Y * _sy;
                float bx = points[i].X * _sx;
                float by = points[i].Y * _sy;
                float dx = bx - ax;
                float dy = by - ay;
                float len = MathF.Sqrt((dx * dx) + (dy * dy));
                int steps = Math.Max(1, (int)MathF.Ceiling(len / MathF.Max(1f, Block * 0.5f)));
                for (int s = 0; s <= steps; s++)
                {
                    float t = s / (float)steps;
                    int cellX = (int)MathF.Floor((ax + (dx * t)) / Block);
                    int cellY = (int)MathF.Floor((ay + (dy * t)) / Block);
                    if (cellX == lastBx && cellY == lastBy)
                    {
                        continue;
                    }

                    lastBx = cellX;
                    lastBy = cellY;
                    FillBlockRect(cellX - lo, cellY - lo, cellX + hi + 1, cellY + hi + 1, color);
                }
            }
        }

        public void StrokeLine(float x0, float y0, float x1, float y1, uint color, float widthDesign)
        {
            Span<ShapePoint> pair = [new ShapePoint(x0, y0), new ShapePoint(x1, y1)];
            StrokePolyline(pair, color, widthDesign);
        }

        public void StrokeCircle(float cx, float cy, float radius, uint color, float widthDesign)
        {
            Span<ShapePoint> pts = stackalloc ShapePoint[25];
            for (int i = 0; i <= 24; i++)
            {
                float a = i * MathF.Tau / 24f;
                pts[i] = new ShapePoint(cx + (MathF.Cos(a) * radius), cy + (MathF.Sin(a) * radius));
            }

            StrokePolyline(pts, color, widthDesign);
        }

        public void StrokeArc(
            float cx, float cy, float radius, float start, float end, uint color, float widthDesign, int segments = 16)
        {
            int steps = Math.Clamp(segments, 2, 60);
            Span<ShapePoint> pts = stackalloc ShapePoint[65];
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float a = start + ((end - start) * t);
                pts[i] = new ShapePoint(cx + (MathF.Cos(a) * radius), cy + (MathF.Sin(a) * radius));
            }

            StrokePolyline(pts[..(steps + 1)], color, widthDesign);
        }

        public void StrokeCubicBezier(
            float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3,
            uint color, float widthDesign, int segments = 18)
        {
            int steps = Math.Clamp(segments, 2, 32);
            Span<ShapePoint> pts = stackalloc ShapePoint[33];
            for (int i = 0; i <= steps; i++)
            {
                pts[i] = CubicAt(x0, y0, x1, y1, x2, y2, x3, y3, i / (float)steps);
            }

            StrokePolyline(pts[..(steps + 1)], color, widthDesign);
        }

        public void FillRotRect(
            float cx, float cy, float angle, float x, float y, float w, float h, uint color)
        {
            Span<ShapePoint> pts =
            [
                Rot(cx, cy, angle, x, y),
                Rot(cx, cy, angle, x + w, y),
                Rot(cx, cy, angle, x + w, y + h),
                Rot(cx, cy, angle, x, y + h),
            ];
            FillPolygon(pts, color);
        }

        private void StampBlock(ShapePoint p, int lo, int hi, uint color)
        {
            int cellX = (int)MathF.Floor((p.X * _sx) / Block);
            int cellY = (int)MathF.Floor((p.Y * _sy) / Block);
            FillBlockRect(cellX - lo, cellY - lo, cellX + hi + 1, cellY + hi + 1, color);
        }
    }
}
