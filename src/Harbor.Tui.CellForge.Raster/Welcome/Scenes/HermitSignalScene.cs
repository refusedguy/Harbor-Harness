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
/// Clean risograph underwater cutaway root: night surface, light shafts, left
/// mid-depth submarine, right tidepool shelf with radio and Hermit-Shell, kelp
/// and caustics. The centered stack zone stays a dark readable water pocket.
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

    private static readonly Rect[] Keeps = [StackKeepOut, LogoKeepOut, InputCardKeepOut];

    private static readonly HermitSignalLayer[] Layers =
    [
        new("sonar", nameof(ResolveMotion), true, true),
        new("submarine", nameof(ResolveMotion), true, true),
        new("kelp", nameof(ResolveMotion), true, true),
        new("radio", nameof(ResolveMotion), true, true),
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

    private readonly MascotLayer _mascot = new();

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

        canvas.Clear(0xFF070A18u);
        DrawWater(canvas, view, water, motion.WaterPhase);

        DrawShafts(canvas, view, light, motion);
        DrawCaustics(canvas, view, light, motion);
        DrawReefs(canvas, view);
        DrawPocket(canvas, view);
        DrawSubmarine(canvas, view, light, motion);
        DrawShelf(canvas, view);
        DrawRadio(canvas, view, light, motion);

        if (light > 0.01f)
        {
            ApplyBloom(canvas, view, light);
        }

        DrawKelp(canvas, view, motion);
        DrawDetails(canvas, view, particles, motion.FishPhase);

        if (mascot > 0.01f)
        {
            DrawMascot(canvas, view, frame);
        }
    }

    private void DrawMascot(Canvas canvas, in View view, WelcomeSceneFrame frame)
    {
        var scene = new MascotHiResScene(
            MascotCandidateId.HermitShell,
            frame.MascotState,
            frame.ReducedMotion ? 0f : frame.TimeMs / 1000f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        Rect destination = ScaleRect(MascotPlacement, canvas.Width, canvas.Height);
        Rect keepOut = ScaleRect(StackKeepOut, canvas.Width, canvas.Height);
        _mascot.Render(canvas, scene, destination, keepOut);
    }

    private static void ApplyBloom(Canvas canvas, in View view, float intensity)
    {
        int radius = Math.Max(1, (int)MathF.Round(7f * view.Scale));
        var scratch = new Canvas(canvas.Width, canvas.Height);
        var rows = new uint[Math.Max(canvas.Width, canvas.Height)];
        Glow.Bloom(canvas, scratch, radius, 150, 0.24f * intensity, rows);
    }

    private static void DrawWater(Canvas canvas, in View v, float water, float waterPhase)
    {
        float w = 0.35f + (0.65f * water);
        Gradients.FillLinear(canvas, v.R(0, 0, 747, 68), v.P(0, 0), v.P(0, 68), 0xFF070A18u, Blend.Lerp(0xFF070A18u, 0xFF17435Au, w));
        Shapes.FillRect(canvas, v.R(0, 30, 747, 30), A(0xFF101A38u, 0.55f * w));
        Gradients.FillLinear(canvas, v.R(0, 58, 747, 110), v.P(0, 58), v.P(0, 168), A(0xFF1B6675u, w), A(0xFF0F4C62u, w));
        Gradients.FillLinear(canvas, v.R(0, 168, 747, 120), v.P(0, 168), v.P(0, 288), A(0xFF0F4C62u, w), A(0xFF0D2B4Cu, w));
        Gradients.FillLinear(canvas, v.R(0, 288, 747, 124), v.P(0, 288), v.P(0, 412), A(0xFF111C3Au, w), A(0xFF090D1Eu, w));

        float phase = waterPhase * MathF.Tau;
        Span<ShapePoint> wave = stackalloc ShapePoint[48];
        for (int k = 0; k < 3; k++)
        {
            int count = 0;
            for (float x = -10f; x <= 757f; x += 16f)
            {
                float y = 64f
                    + (MathF.Sin((x * 0.045f) + phase + (k * 1.4f)) * 2.8f)
                    + (MathF.Sin((x * 0.019f) - (phase * 0.65f) + (k * 0.8f)) * 1.3f)
                    + (k * 2.2f);
                wave[count++] = v.P(x, y);
            }

            uint color = k switch
            {
                0 => A(0xFFF2E4C5u, 0.62f * water),
                1 => A(0xFF56D5C6u, 0.38f * water),
                _ => A(0xFF4F93A0u, 0.26f * water),
            };
            Shapes.StrokePolyline(canvas, wave[..count], color, v.W(k < 2 ? 1.5f : 2.6f));
        }

        Span<ShapePoint> band = stackalloc ShapePoint[34];
        for (int i = 0; i < 8; i++)
        {
            float yy = 112f + (i * 26f);
            int count = 0;
            for (float x = -10f; x <= 757f; x += 24f)
            {
                float y = yy
                    + (MathF.Sin((x * 0.022f) + phase + (i * 0.8f)) * 3.2f)
                    + (MathF.Sin((x * 0.011f) - (phase * 0.5f) + i) * 1.4f);
                band[count++] = v.P(x, y);
            }

            uint color = (i % 3) switch
            {
                0 => 0xFF1B6C75u,
                1 => 0xFF244A78u,
                _ => 0xFF172F52u,
            };
            Shapes.StrokePolyline(canvas, band[..count], A(color, 0.26f * water), v.W(1.4f));
        }
    }

    private static void DrawShafts(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        if (light <= 0.01f)
        {
            return;
        }

        float pulse = 0.88f + (0.12f * MathF.Sin(motion.CausticPhase * MathF.Tau));
        (float X, float Width, float Alpha)[] shafts =
        [
            (66f, 44f, 0.12f),
            (132f, 58f, 0.09f),
            (300f, 38f, 0.07f),
            (566f, 52f, 0.11f),
            (640f, 36f, 0.08f),
        ];
        foreach ((float x, float width, float alpha) in shafts)
        {
            Span<ShapePoint> shaft =
            [
                v.P(x, 62f),
                v.P(x + width, 62f),
                v.P(x + (width * 1.6f), 345f),
                v.P(x + (width * 0.4f), 345f),
            ];
            Shapes.FillPolygon(canvas, shaft, A(0xFF56D5C6u, alpha * light * pulse));
        }
    }

    private static void DrawCaustics(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        if (light <= 0.01f)
        {
            return;
        }

        float phase = motion.CausticPhase * MathF.Tau;
        Span<ShapePoint> line = stackalloc ShapePoint[60];
        for (int i = 0; i < 5; i++)
        {
            float yy = 84f + (i * 27f);
            int count = 0;
            for (float x = 16f; x <= 730f; x += 12f)
            {
                float y = yy + (MathF.Sin((x * 0.032f) + phase + (i * 0.9f)) * 5f);
                line[count++] = v.P(x, y);
            }

            Shapes.StrokePolyline(canvas, line[..count], A(0xFF8FE3D8u, 0.12f * light), v.W(1.2f));
        }

        int count2 = 0;
        for (float x = 500f; x <= 742f; x += 10f)
        {
            float y = 214f + (MathF.Sin((x * 0.04f) + (phase * 0.7f)) * 4f);
            line[count2++] = v.P(x, y);
        }

        Shapes.StrokePolyline(canvas, line[..count2], A(0xFFB7E36Au, 0.16f * light), v.W(1.2f));
    }

    private static void DrawReefs(Canvas canvas, in View v)
    {
        Span<ShapePoint> left =
        [
            v.P(0, 412), v.P(0, 320), v.P(36, 304), v.P(82, 322), v.P(128, 310),
            v.P(176, 342), v.P(236, 356), v.P(300, 380), v.P(388, 412),
        ];
        Shapes.FillPolygon(canvas, left, 0xFF0B1730u);

        Span<ShapePoint> right =
        [
            v.P(747, 412), v.P(747, 236), v.P(712, 258), v.P(688, 302), v.P(646, 320),
            v.P(610, 356), v.P(566, 376), v.P(520, 392), v.P(486, 412),
        ];
        Shapes.FillPolygon(canvas, right, 0xFF0B1730u);
    }

    private static void DrawPocket(Canvas canvas, in View v)
    {
        uint peak = A(0xFF090D1Eu, 0.72f);
        uint edge = A(0xFF090D1Eu, 0f);
        Gradients.FillRadial(canvas, v.X(360f), v.Y(320f), v.Rad(190f), peak, edge);
    }

    private static void DrawKelp(Canvas canvas, in View v, HermitSignalMotion motion)
    {
        for (int i = 0; i < 9; i++)
        {
            float x = 700f + (Grain.Noise01(i, 1, 0x6B1Bu) * 70f) - 28f;
            float h = 34f + (Grain.Noise01(i, 4, 0x6B1Bu) * 48f);
            float bend = -18f + (Grain.Noise01(i, 8, 0x6B1Bu) * 36f) + (motion.KelpSway * 5f);
            ShapePoint p0 = v.P(x, 412f);
            ShapePoint p1 = v.P(x + (bend * 0.2f), 412f - (h * 0.4f));
            ShapePoint p2 = v.P(x + bend, 412f - (h * 0.75f));
            ShapePoint p3 = v.P(x + (bend * 1.2f), 412f - h);
            Shapes.StrokeCubicBezier(canvas, p0, p1, p2, p3, A(0xFF090B18u, 0.96f), v.W(6f), 16);
            Shapes.StrokeCubicBezier(canvas, p0, p1, p2, p3, A(0xFF1B6C75u, 0.95f), v.W(3f), 16);
        }
    }

    private static void DrawDetails(Canvas canvas, in View v, float particles, float fishPhase)
    {
        Span<ShapePoint> star = stackalloc ShapePoint[10];
        const float StarX = 690f;
        const float StarY = 392f;
        for (int k = 0; k < 10; k++)
        {
            float ang = -MathF.PI / 2f + (k * MathF.PI / 5f);
            float rr = (k % 2) == 0 ? 14f : 5f;
            star[k] = v.P(StarX + (rr * MathF.Cos(ang)), StarY + (rr * MathF.Sin(ang) * 0.68f));
        }

        Shapes.FillPolygon(canvas, star, 0xFF090B18u);
        Span<ShapePoint> starInner = stackalloc ShapePoint[10];
        for (int k = 0; k < 10; k++)
        {
            starInner[k] = v.P((StarX * 0.18f) + (star[k].X / v.Sx * 0.82f), (StarY * 0.18f) + (star[k].Y / v.Sy * 0.82f));
        }

        Shapes.FillPolygon(canvas, starInner, 0xFFE75A3Fu);
        for (int k = 0; k < 5; k++)
        {
            float ang = -MathF.PI / 2f + (k * MathF.Tau / 5f);
            Shapes.FillCircle(canvas, v.X(StarX + (7f * MathF.Cos(ang))), v.Y(StarY + (5f * MathF.Sin(ang))), v.Rad(1.3f), A(0xFFF2E4C5u, 0.8f));
        }

        (float X, float Y, float Scale, float Speed)[] fish = [(66f, 250f, 1f, 1f), (104f, 272f, 0.72f, 0.72f), (708f, 178f, 0.8f, 0.86f)];
        foreach ((float baseX, float baseY, float s, float speed) in fish)
        {
            float fx = ((baseX + (fishPhase * 760f * speed)) % 760f);
            float fy = baseY + (MathF.Sin((fishPhase * MathF.Tau * 2f) + baseX) * 4f);
            Span<ShapePoint> body =
            [
                v.P(fx - (12f * s), fy), v.P(fx, fy - (5f * s)), v.P(fx + (13f * s), fy), v.P(fx, fy + (5f * s)),
            ];
            Span<ShapePoint> tail =
            [
                v.P(fx - (10f * s), fy), v.P(fx - (19f * s), fy - (5f * s)), v.P(fx - (19f * s), fy + (5f * s)),
            ];
            Shapes.FillPolygon(canvas, body, 0xFF0A1930u);
            Shapes.FillPolygon(canvas, tail, 0xFF0A1930u);
            Shapes.FillCircle(canvas, v.X(fx + (6f * s)), v.Y(fy - (1f * s)), v.Rad(1.2f * s), A(0xFF56D5C6u, 0.65f));
        }

        (float X, float Y, float R)[] bubbles = [(132f, 148f, 2.2f), (140f, 132f, 1.5f), (256f, 214f, 2f), (264f, 198f, 1.2f), (420f, 124f, 1.5f), (616f, 174f, 1.8f), (626f, 160f, 1f)];
        foreach ((float bx, float by, float br) in bubbles)
        {
            Shapes.StrokeCircle(canvas, v.X(bx), v.Y(by), v.Rad(br), A(0xFF56D5C6u, 0.55f * MathF.Max(particles, 0.25f)), Math.Max(1, (int)MathF.Round(v.W(1.2f))));
        }

        if (particles > 0.01f)
        {
            for (int i = 0; i < 22; i++)
            {
                float x = 30f + (Grain.Noise01(i, 21, 0x9A71u) * 680f);
                float y = 84f + (Grain.Noise01(i, 27, 0x9A71u) * 246f);
                if (x > 250f && x < 495f && y > 250f && y < 380f)
                {
                    continue;
                }

                float r = 0.9f + (Grain.Noise01(i, 31, 0x9A71u) * 0.7f);
                uint color = (i % 3) switch
                {
                    0 => 0xFFB7E36Au,
                    1 => 0xFF56D5C6u,
                    _ => 0xFFF2E4C5u,
                };
                float alpha = (0.25f + (Grain.Noise01(i, 37, 0x9A71u) * 0.4f)) * particles;
                Shapes.FillCircle(canvas, v.X(x), v.Y(y), v.Rad(r), A(color, alpha));
            }
        }

        uint floorEdge = A(0xFF04060Eu, 0f);
        uint floor = A(0xFF04060Eu, 0.72f);
        Gradients.FillLinear(canvas, v.R(0, 384, 747, 28), v.P(0, 384), v.P(0, 412), floorEdge, floor);
    }

    private static void DrawSubmarine(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        float travel = Math.Clamp(motion.SubmarineTravel, 0f, 1f);
        float cx = 178f + (MathF.Sin(travel * MathF.Tau) * 102f);
        float cy = 174f + (motion.SubmarineBob * 1.6f);
        float dx = cx - 185f;
        if (light > 0.01f)
        {
            Gradients.FillRadial(canvas, v.X(cx), v.Y(cy), v.Rad(120), A(0xFF56D5C6u, 0.12f * light), A(0xFF56D5C6u, 0f));
        }

        // Soft wake trails behind the moving boat.
        Shapes.StrokeLine(canvas, v.P(116 + dx, cy), v.P(88 + dx, cy), A(0xFF090B18u, 0.55f), v.W(9f));
        Shapes.StrokeLine(canvas, v.P(116 + dx, cy), v.P(88 + dx, cy), A(0xFF56D5C6u, 0.65f), v.W(2.2f));
        float[] finAngles = [-0.7f, 0f, 0.7f];
        Span<ShapePoint> fin = stackalloc ShapePoint[4];
        Span<ShapePoint> local = [new(0, -2), new(-12, -7), new(-12, 7), new(0, 2)];
        foreach (float a in finAngles)
        {
            float c = MathF.Cos(a);
            float sn = MathF.Sin(a);
            for (int i = 0; i < 4; i++)
            {
                fin[i] = v.P(100f + dx + (local[i].X * c) - (local[i].Y * sn), cy + (local[i].X * sn) + (local[i].Y * c));
            }

            Shapes.FillPolygon(canvas, fin, 0xFF1B6C75u);
            Shapes.StrokePolyline(canvas, [fin[1], fin[0], fin[2], fin[3]], 0xFF090B18u, v.W(2f));
        }

        Shapes.FillCapsule(canvas, v.R(122 + (int)dx, cy - 23, 118, 46), 0xFF090B18u);
        Shapes.FillCapsule(canvas, v.R(125 + (int)dx, cy - 20, 112, 40), 0xFF1D4D5Eu);
        Shapes.FillCapsule(canvas, v.R(131 + (int)dx, cy - 19, 96, 13), A(0xFF3C7780u, 0.75f));
        Shapes.FillCapsule(canvas, v.R(132 + (int)dx, cy + 7, 98, 12), A(0xFF0B2238u, 0.55f));
        Span<ShapePoint> tower =
        [
            v.P(186 + dx, cy - 22), v.P(196 + dx, cy - 42), v.P(224 + dx, cy - 42), v.P(238 + dx, cy - 22),
        ];
        Shapes.FillPolygon(canvas, tower, 0xFF090B18u);
        Span<ShapePoint> towerInner =
        [
            v.P(190 + dx, cy - 23), v.P(198 + dx, cy - 38), v.P(222 + dx, cy - 38), v.P(233 + dx, cy - 23),
        ];
        Shapes.FillPolygon(canvas, towerInner, 0xFF275D6Au);
        StrokePath(canvas, v, [new(210 + dx, cy - 40), new(210 + dx, cy - 55), new(222 + dx, cy - 55)], 0xFF090B18u, 3.2f);
        Shapes.FillCircle(canvas, v.X(210 + dx), v.Y(cy - 40), v.Rad(2.4f), A(0xFFE75A3Fu, 0.95f));
        StrokePath(canvas, v, [new(150 + dx, cy - 23), new(240 + dx, cy - 23)], A(0xFFF2E4C5u, 0.45f), 1.2f);

        (float Px, uint Color)[] portholes =
        [
            (150f, 0xFF7CD7CDu),
            (178f, 0xFFF8D98Au),
            (214f, 0xFF7CD7CDu),
        ];
        foreach ((float px, uint color) in portholes)
        {
            Shapes.FillCircle(canvas, v.X(px + dx), v.Y(cy - 1), v.Rad(8.5f), 0xFF090B18u);
            Shapes.FillCircle(canvas, v.X(px + dx), v.Y(cy - 1), v.Rad(6.8f), A(color, 0.95f * MathF.Max(light, 0.35f)));
            Shapes.FillCircle(canvas, v.X(px + dx), v.Y(cy - 1), v.Rad(4.2f), A(0xFF183347u, 0.65f));
            Shapes.FillCircle(canvas, v.X(px + dx - 2.2f), v.Y(cy - 3.4f), v.Rad(1.8f), A(0xFFFFFFFFu, 0.8f));
        }

        Shapes.FillCircle(canvas, v.X(244 + dx), v.Y(cy + 2), v.Rad(3.2f), A(0xFFB7E36Au, 0.9f * light));
        for (int i = 0; i < 3; i++)
        {
            float phase = (motion.SonarPhase + (i * 0.3f)) % 1f;
            float radius = 42f + (phase * 76f);
            float alpha = (1f - phase) * 0.4f * light;
            StrokeArc(canvas, v, 244f + dx, cy + 2f, radius, -0.55f, 0.35f, A(0xFFB7E36Au, alpha), v.W(1.6f));
        }

        StrokePath(canvas, v, [new(136 + dx, cy - 17), new(164 + dx, cy - 22), new(196 + dx, cy - 20), new(224 + dx, cy - 15)], A(0xFF9FE0DCu, 0.38f), 1.6f);
        for (int i = 0; i < 8; i++)
        {
            float x = 132f + dx + (Grain.Noise01(i, 7, 0x51A4u) * 88f);
            float y = cy + 10f + (Grain.Noise01(i, 13, 0x51A4u) * 8f);
            float len = 4f + (Grain.Noise01(i, 19, 0x51A4u) * 5f);
            Shapes.StrokeLine(canvas, v.P(x, y), v.P(x + len, y - 2f), A(0xFF5A7D58u, 0.55f), v.W(1.2f));
        }
    }

    private static void DrawShelf(Canvas canvas, in View v)
    {
        Span<ShapePoint> leftRock =
        [
            v.P(0, 412), v.P(0, 356), v.P(34, 364), v.P(66, 360), v.P(112, 378),
            v.P(158, 388), v.P(194, 412),
        ];
        Shapes.FillPolygon(canvas, leftRock, 0xFF070C1Au);
        StrokePath(canvas, v, [new(0, 356), new(34, 364), new(66, 360), new(112, 378), new(158, 388)], A(0xFF56D5C6u, 0.36f), 1.5f);

        Span<ShapePoint> shelf =
        [
            v.P(446, 412), v.P(470, 374), v.P(506, 360), v.P(554, 352), v.P(618, 356),
            v.P(664, 340), v.P(706, 316), v.P(747, 300), v.P(747, 412),
        ];
        Shapes.FillPolygon(canvas, shelf, 0xFF070B18u);
        Span<ShapePoint> shelfInner =
        [
            v.P(512, 412), v.P(548, 378), v.P(600, 364), v.P(662, 364), v.P(720, 340),
            v.P(747, 328), v.P(747, 412),
        ];
        Shapes.FillPolygon(canvas, shelfInner, 0xFF101A30u);
        StrokePath(canvas, v, [new(470, 374), new(506, 360), new(554, 352), new(618, 356), new(664, 340), new(706, 316), new(747, 300)], A(0xFFE75A3Fu, 0.45f), 1.6f);
        StrokePath(canvas, v, [new(512, 382), new(566, 366), new(628, 366), new(684, 350), new(738, 330)], A(0xFF56D5C6u, 0.32f), 1.2f);

        for (int i = 0; i < 16; i++)
        {
            float x = 500f + (Grain.Noise01(i, 3, 0x5EEDu) * 235f);
            float y = 356f + (Grain.Noise01(i, 5, 0x5EEDu) * 46f);
            float len = 7f + (Grain.Noise01(i, 9, 0x5EEDu) * 12f);
            uint color = (i % 3) switch
            {
                0 => A(0xFF1A3D4Bu, 0.5f),
                1 => A(0xFF2A4C59u, 0.5f),
                _ => A(0xFF3C2A34u, 0.5f),
            };
            Shapes.StrokeLine(canvas, v.P(x, y), v.P(x + len, y - (len * 0.24f)), color, v.W(1f));
        }
    }

    private static void DrawRadio(Canvas canvas, in View v, float light, HermitSignalMotion motion)
    {
        const float Cx = 528f;
        const float Cy = 332f;
        const float Tilt = -0.07f;
        ShapePoint T(float x, float y) => Rot(Cx, Cy, Tilt, x, y);
        if (light > 0.01f)
        {
            Gradients.FillRadial(canvas, v.X(Cx - 12), v.Y(Cy - 4), v.Rad(130), A(0xFFB7E36Au, 0.24f * light), A(0xFFB7E36Au, 0f));
            Gradients.FillRadial(canvas, v.X(Cx - 12), v.Y(Cy - 4), v.Rad(72), A(0xFF56D5C6u, 0.28f * light), A(0xFF56D5C6u, 0f));
        }

        FillEllipse(canvas, v, Cx + 2f, Cy + 26f, 50f, 9f, A(0xFF03060Fu, 0.85f), Tilt);
        FillRotRect(canvas, v, Cx, Cy, Tilt, -41f, -26f, 84f, 54f, A(0xFFBD3D69u, 0.5f));
        FillRotRect(canvas, v, Cx, Cy, Tilt, -40f, -31f, 82f, 54f, 0xFF090B18u);
        FillRotRect(canvas, v, Cx, Cy, Tilt, -37f, -28f, 76f, 47f, 0xFF173241u);
        FillRotRect(canvas, v, Cx, Cy, Tilt, -35f, -26f, 70f, 10f, A(0xFF3B5560u, 0.5f));
        StrokePath(canvas, v, [T(-37, -28), T(39, -28), T(39, 19), T(-37, 19), T(-37, -28)], A(0xFFF2E4C5u, 0.5f), 1.8f);

        StrokePath(canvas, v, [T(-21, -28), T(-19, -39), T(-4, -43), T(12, -42), T(21, -28)], 0xFF090B18u, 7f);
        StrokePath(canvas, v, [T(-21, -28), T(-19, -39), T(-4, -43), T(12, -42), T(21, -28)], A(0xFFD1B58Du, 0.85f), 2.2f);

        FillRotRect(canvas, v, Cx, Cy, Tilt, 20f, -20f, 13f, 12f, 0xFF08121Eu);
        for (int i = 0; i < 4; i++)
        {
            float y = -17f + (i * 2.6f);
            StrokePath(canvas, v, [T(22, y), T(31, y)], A(0xFFD1B58Du, 0.55f), 1f);
        }

        DrawKnob(canvas, v, T(27, 5), 6.5f, Tilt);
        DrawKnob(canvas, v, T(11, 10), 4.5f, Tilt);

        uint[] lamps = [0xFFE75A3Fu, 0xFFF2E4C5u, 0xFFB7E36Au];
        for (int i = 0; i < 3; i++)
        {
            ShapePoint p = T(10 + (i * 7), 18);
            float alpha = i == 2 ? 0.55f + (0.4f * motion.RadioFlicker) : 0.95f;
            Shapes.FillCircle(canvas, v.X(p.X), v.Y(p.Y), v.Rad(1.6f), A(lamps[i], alpha));
        }

        ShapePoint screen = T(-11, -3);
        int sx = v.X(screen.X);
        int sy = v.Y(screen.Y);
        Shapes.FillCircle(canvas, sx, sy, v.Rad(22f), 0xFF090B18u);
        Shapes.FillCircle(canvas, sx, sy, v.Rad(20f), A(0xFFD1B58Du, 0.85f));
        Gradients.FillRadial(canvas, sx, sy, v.Rad(18f), 0xFFEFF6B0u, 0xFF155A58u);
        for (int ring = 5; ring <= 15; ring += 5)
        {
            Shapes.StrokeCircle(canvas, sx, sy, v.Rad(ring), A(0xFF0E4D50u, 0.6f), Math.Max(1, v.Rad(0.8f)));
        }

        Shapes.StrokeLine(canvas, v.P(screen.X - 18, screen.Y), v.P(screen.X + 18, screen.Y), A(0xFF0E4D50u, 0.55f), v.W(1f));
        Shapes.StrokeLine(canvas, v.P(screen.X, screen.Y - 18), v.P(screen.X, screen.Y + 18), A(0xFF0E4D50u, 0.55f), v.W(1f));
        float sweep = -1.2f + (motion.SonarPhase * 1.7f);
        float tx = screen.X + (MathF.Cos(sweep) * 13f);
        float ty = screen.Y + (MathF.Sin(sweep) * 13f);
        Shapes.StrokeLine(canvas, v.P(screen.X, screen.Y), v.P(tx, ty), A(0xFF0A3C3Du, 0.8f), v.W(1.4f));
        Shapes.FillCircle(canvas, v.X(tx), v.Y(ty), v.Rad(2.2f), A(0xFFE75A3Fu, 0.95f));
        StrokeArc(canvas, v, screen.X, screen.Y, 21f, -0.8f, 0.55f, A(0xFFEFFFD0u, 0.55f), v.W(1.3f), 16);
        StrokeArc(canvas, v, screen.X, screen.Y, 27f, -0.8f, 0.55f, A(0xFFEFFFD0u, 0.5f), v.W(1.3f), 16);
        StrokeArc(canvas, v, screen.X, screen.Y, 15f, -2.6f, -1.6f, A(0xFFFFFFFFu, 0.55f), v.W(1.8f), 12);

        ShapePoint ant = T(30, -27);
        ShapePoint tip = T(49, -70);
        Shapes.StrokeLine(canvas, v.P(ant.X, ant.Y), v.P(tip.X, tip.Y), 0xFF090B18u, v.W(5f));
        Shapes.StrokeLine(canvas, v.P(ant.X, ant.Y), v.P(tip.X, tip.Y), A(0xFFBFD8D0u, 0.9f), v.W(2f));
        Shapes.FillCircle(canvas, v.X(tip.X), v.Y(tip.Y), v.Rad(3.6f), 0xFFE75A3Fu);
        float[] radii = [12f, 20f, 28f];
        for (int i = 0; i < 3; i++)
        {
            float phase = (motion.SonarPhase + (i * 0.22f)) % 1f;
            float alpha = 0.55f * (1f - (phase * 0.55f)) * light;
            uint color = i == 0 ? 0xFFE75A3Fu : 0xFFB7E36Au;
            StrokeArc(canvas, v, tip.X, tip.Y - 1f, radii[i] + (phase * 5f), -2.5f, -1.25f, A(color, alpha), v.W(1.8f), 16);
        }
    }

    private static void DrawKnob(Canvas canvas, in View v, ShapePoint p, float radius, float tilt)
    {
        int px = v.X(p.X);
        int py = v.Y(p.Y);
        Shapes.FillCircle(canvas, px, py, v.Rad(radius + 1.5f), 0xFF090B18u);
        Shapes.FillCircle(canvas, px, py, v.Rad(radius), 0xFFD5A349u);
        Shapes.FillCircle(canvas, px, py, v.Rad(radius * 0.55f), A(0xFF6E4526u, 0.75f));
        float dx = MathF.Cos(tilt) * radius * 0.65f;
        float dy = MathF.Sin(tilt) * radius * 0.65f;
        Shapes.StrokeLine(canvas, v.P(p.X, p.Y), v.P(p.X + dx, p.Y + dy - (radius * 0.55f)), 0xFF090B18u, v.W(1.5f));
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
