using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Beacon Heart: a living lighthouse-buoy over a quiet night harbor, in flat woodcut bands.</summary>
public sealed class BeaconHeartScene : IWelcomeScene, IWelcomeMascotProtection
{
    /// <summary>Deepest sky ink.</summary>
    public const uint SkyTop = 0xFF0B1626u;
    /// <summary>Mid sky band.</summary>
    public const uint SkyMid = 0xFF1D3550u;
    /// <summary>Horizon glow band.</summary>
    public const uint Horizon = 0xFF8A622F;
    /// <summary>Open water band.</summary>
    public const uint WaterTop = 0xFF1E4258;
    /// <summary>Deep water band.</summary>
    public const uint WaterDeep = 0xFF081A2B;
    /// <summary>Dark ink used for outlines and silhouettes.</summary>
    public const uint Ink = 0xFF08121F;
    /// <summary>Tower cream stripe.</summary>
    public const uint Cream = 0xFFE8D9B0;
    /// <summary>Tower rust stripe.</summary>
    public const uint Rust = 0xFFA34A2E;
    /// <summary>Lamp amber.</summary>
    public const uint Amber = 0xFFF2B84B;
    /// <summary>Lamp face amber.</summary>
    public const uint Face = 0xFFF7C978;
    /// <summary>Teal ring accent.</summary>
    public const uint Teal = 0xFF2F7E8F;
    /// <summary>Pale moon.</summary>
    public const uint Moon = 0xFFF2DFA8;

    private static readonly Rect[] KeepOutArray = [new Rect(54, 26, 42, 9)];

    private readonly MascotLayer _mascot = new();

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) =>
        new(Math.Max(0, (cols * 66) / 100), Math.Max(0, (rows * 16) / 100), Math.Max(1, (cols * 18) / 100), Math.Max(1, (rows * 54) / 100));

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.BeaconHeart;

    /// <inheritdoc />
    public string Label => "Beacon Heart";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => KeepOutArray;

    /// <summary>Woodcut palette in paint order, for settings previews and tests.</summary>
    public static IReadOnlyList<RgbColor> PaletteColors { get; } =
    [
        new RgbColor(0x0B, 0x16, 0x26), new RgbColor(0x1D, 0x35, 0x50),
        new RgbColor(0x8A, 0x62, 0x2F), new RgbColor(0x1E, 0x42, 0x58),
        new RgbColor(0x08, 0x1A, 0x2B), new RgbColor(0x08, 0x12, 0x1F),
        new RgbColor(0xE8, 0xD9, 0xB0), new RgbColor(0xA3, 0x4A, 0x2E),
        new RgbColor(0xF2, 0xB8, 0x4B), new RgbColor(0xF7, 0xC9, 0x78),
        new RgbColor(0x2F, 0x7E, 0x8F), new RgbColor(0xF2, 0xDF, 0xA8),
    ];

    /// <summary>Beam sweep angle in radians at <paramref name="timeMs"/>; fixed when reduced motion is on.</summary>
    public static float BeamAngleAt(long timeMs, bool reducedMotion)
    {
        if (reducedMotion)
        {
            return -0.06f;
        }
        float t = (timeMs % 24000L) / 24000f;
        return -0.06f + (MathF.Sin(t * MathF.Tau) * 0.10f);
    }

    /// <summary>Lamp pulse in 0..1 at <paramref name="timeMs"/>; steady when reduced motion is on.</summary>
    public static float LampPulseAt(long timeMs, bool reducedMotion)
    {
        if (reducedMotion)
        {
            return 0.85f;
        }
        float t = (timeMs % 4000L) / 4000f;
        return 0.78f + (0.22f * (0.5f + (0.5f * MathF.Sin((t * MathF.Tau) - MathF.PI / 2f))));
    }

    /// <summary>Water drift phase in pixels at <paramref name="timeMs"/>; zero when reduced motion is on.</summary>
    public static float WaterPhaseAt(long timeMs, bool reducedMotion) =>
        reducedMotion ? 0f : (timeMs % 6000L) / 6000f * 24f;

    /// <summary>True when the frame allows animated beam, pulse and water motion.</summary>
    public static bool MotionEnabled(WelcomeSceneFrame frame) => !frame.ReducedMotion;

    /// <inheritdoc />
    public void Draw(Canvas canvas, WelcomeSceneFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int w = canvas.Width;
        int h = canvas.Height;
        if (w <= 0 || h <= 0)
        {
            return;
        }
        bool motion = MotionEnabled(frame);
        float light = Math.Clamp(frame.Layers.Light, 0f, 1f);
        float waterI = Math.Clamp(frame.Layers.Water, 0f, 1f);
        float beamAngle = BeamAngleAt(frame.TimeMs, !motion);
        float pulse = LampPulseAt(frame.TimeMs, !motion) * light;
        float phase = WaterPhaseAt(frame.TimeMs, !motion) * waterI;

        int horizon = Math.Max(1, (int)(h * 0.68f));
        DrawSky(canvas, w, horizon);
        DrawMoonAndClouds(canvas, w, horizon);
        DrawBeam(canvas, w, h, beamAngle, pulse);
        DrawDistantShore(canvas, w, horizon);
        DrawWater(canvas, w, h, horizon, phase);
        DrawTower(canvas, frame, w, h, horizon);
        DrawForeground(canvas, w, h);
        Grain.Apply(canvas, 0xBEA1u, 0.008f);
    }

    private static void DrawSky(Canvas canvas, int w, int horizon)
    {
        var sky = new Rect(0, 0, w, horizon);
        Gradients.FillVertical(canvas, sky, SkyTop, SkyMid);
        int glowY = Math.Max(0, horizon - Math.Max(1, horizon / 6));
        if (horizon > glowY)
        {
            Gradients.FillVertical(canvas, new Rect(0, glowY, w, horizon - glowY), SkyMid, Horizon);
        }
        int band = Math.Max(1, horizon / 22);
        for (int y = band; y < horizon; y += band * 2)
        {
            Shapes.FillRect(canvas, new Rect(0, y, w, 1), Blend.WithAlpha(Ink, 40));
        }
        // Sparse fixed stars, kept out of the lower sky near the horizon glow.
        uint star = Blend.WithAlpha(Moon, 170);
        for (int i = 0; i < 42; i++)
        {
            int x = (i * 173 + 41) % Math.Max(1, w);
            int y = (i * 97 + 13) % Math.Max(1, horizon * 2 / 5);
            if (x > w * 58 / 100 && y < horizon / 3)
            {
                continue;
            }
            canvas.SetPixel(x, y, star);
        }
    }

    private static void DrawMoonAndClouds(Canvas canvas, int w, int horizon)
    {
        int r = Math.Max(2, Math.Min(w, horizon) / 9);
        int cx = Math.Max(r, w * 16 / 100);
        int cy = Math.Max(r, horizon * 28 / 100);
        Gradients.FillRadial(canvas, cx, cy, r, Moon, Blend.WithAlpha(Moon, 0));
        Shapes.FillCircle(canvas, cx, cy, r * 4 / 5, Moon);
        DrawCloud(canvas, w * 8 / 100, horizon * 22 / 100, Math.Max(4, w * 7 / 100), Math.Max(1, r / 9));
        DrawCloud(canvas, w * 34 / 100, horizon * 16 / 100, Math.Max(4, w * 6 / 100), Math.Max(1, r / 10));
        DrawCloud(canvas, w * 70 / 100, horizon * 12 / 100, Math.Max(4, w * 7 / 100), Math.Max(1, r / 10));
        DrawCloud(canvas, w * 82 / 100, horizon * 20 / 100, Math.Max(3, w * 4 / 100), 1);
    }

    private static void DrawCloud(Canvas canvas, int cx, int cy, int halfW, int halfH)
    {
        if (halfW <= 0 || halfH <= 0)
        {
            return;
        }
        uint c = Blend.WithAlpha(Blend.Rgb(0x93, 0xA8, 0xBB), 80);
        var pts = new ShapePoint[10];
        for (int i = 0; i < pts.Length; i++)
        {
            float a = i / (float)(pts.Length - 1) * MathF.Tau;
            pts[i] = new ShapePoint(cx + (MathF.Cos(a) * halfW), cy + (MathF.Sin(a) * halfH));
        }
        Shapes.FillPolygon(canvas, pts, c);
    }

    private static void DrawBeam(Canvas canvas, int w, int h, float angle, float pulse)
    {
        float lx = w * 0.75f;
        float ly = h * 0.43f;
        float len = w * 0.78f;
        float spread = 0.16f;
        uint core = Blend.WithAlpha(Blend.Rgb(0xF7, 0xD9, 0x8A), (byte)(150 * pulse));
        uint halo = Blend.WithAlpha(Blend.Rgb(0xC9, 0xB8, 0x8A), (byte)(55 * pulse));
        DrawWedge(canvas, lx, ly, len, angle, spread * 1.9f, halo);
        DrawWedge(canvas, lx, ly, len, angle, spread, core);
        // Short return beam to the right edge, echoing the reference cut.
        DrawWedge(canvas, lx, ly, w * 0.22f, angle + MathF.PI, spread * 0.9f, Blend.WithAlpha(core, (byte)(Blend.AlphaOf(core) / 2)));
    }

    private static void DrawWedge(Canvas canvas, float x, float y, float len, float angle, float spread, uint color)
    {
        float a1 = angle - spread;
        float a2 = angle + spread;
        var pts = new[]
        {
            new ShapePoint(x, y),
            new ShapePoint(x + (MathF.Cos(a1) * len), y + (MathF.Sin(a1) * len)),
            new ShapePoint(x + (MathF.Cos(a2) * len), y + (MathF.Sin(a2) * len)),
        };
        Shapes.FillPolygon(canvas, pts, color);
    }

    private static void DrawDistantShore(Canvas canvas, int w, int horizon)
    {
        int baseY = horizon;
        ShapePoint[] left =
        [
            new(0, baseY), new(w * 0.05f, baseY - horizon * 0.10f),
            new(w * 0.12f, baseY - horizon * 0.16f), new(w * 0.20f, baseY - horizon * 0.07f),
            new(w * 0.30f, baseY), new(0, baseY),
        ];
        Shapes.FillPolygon(canvas, left, Ink);
        ShapePoint[] mid =
        [
            new(w * 0.42f, baseY), new(w * 0.50f, baseY - horizon * 0.08f),
            new(w * 0.62f, baseY), new(w * 0.42f, baseY),
        ];
        Shapes.FillPolygon(canvas, mid, Blend.Rgb(0x10, 0x24, 0x3A));
        Shapes.StrokeLine(canvas, new ShapePoint(0, horizon), new ShapePoint(w, horizon), Teal, 1f);
    }

    private static void DrawSail(Canvas canvas, int x, int baseY, int tall, uint color)
    {
        if (tall <= 0)
        {
            return;
        }
        Shapes.FillPolygon(canvas,
            [new ShapePoint(x, baseY - tall), new ShapePoint(x, baseY), new ShapePoint(x + tall * 0.8f, baseY)],
            Blend.WithAlpha(color, 210));
        Shapes.FillRect(canvas, new Rect(x - tall / 2, baseY, tall, 1), Ink);
    }

    private static void DrawWater(Canvas canvas, int w, int h, int horizon, float phase)
    {
        int waterH = h - horizon;
        if (waterH <= 0)
        {
            return;
        }
        Gradients.FillVertical(canvas, new Rect(0, horizon, w, waterH), WaterTop, WaterDeep);
        int band = Math.Max(2, waterH / 7);
        for (int i = 0; i < 6; i++)
        {
            int y = horizon + (i * band);
            if (y >= h)
            {
                break;
            }
            Shapes.FillRect(canvas, new Rect(0, y, w, 1), Blend.WithAlpha(Ink, 120));
        }
        // Drifting swell lines and crest dashes keep the harbor water alive.
        Span<ShapePoint> wave = stackalloc ShapePoint[48];
        float wavePhase = phase * 0.14f;
        for (int k = 0; k < 3; k++)
        {
            int count = 0;
            float baseY = horizon + Math.Max(2, waterH * (0.18f + (0.13f * k)));
            for (float x = 0f; x <= w; x += Math.Max(4f, w / 36f))
            {
                float y = baseY + (MathF.Sin((x * 0.028f) + wavePhase + (k * 1.7f)) * Math.Max(0.6f, waterH * 0.025f));
                wave[count++] = new ShapePoint(x, y);
            }

            uint waveColor = k == 0
                ? Blend.WithAlpha(Blend.Rgb(0x9C, 0xC7, 0xD4), 130)
                : k == 1
                    ? Blend.WithAlpha(Blend.Rgb(0x4F, 0x88, 0x9C), 150)
                    : Blend.WithAlpha(Ink, 170);
            Shapes.StrokePolyline(canvas, wave[..count], waveColor, Math.Max(1f, h / 260f));
        }

        uint streak = Blend.WithAlpha(Blend.Rgb(0x7F, 0xA3, 0xB5), 150);
        uint dark = Blend.WithAlpha(Ink, 180);
        for (int i = 0; i < 14; i++)
        {
            int y = horizon + 2 + (i * Math.Max(2, waterH / 14));
            if (y >= h)
            {
                break;
            }
            int len = Math.Max(3, w / 9 - (i % 4) * w / 40);
            int x = (int)(((i * 197 + 31) % Math.Max(1, w)) + phase * (i % 2 == 0 ? 1f : -0.6f));
            x = ((x % w) + w) % w;
            Shapes.FillRect(canvas, new Rect(x, y, Math.Min(len, w - x), 1), i % 3 == 0 ? dark : streak);
            if (i % 4 == 1 && x + len < w)
            {
                canvas.SetPixel(x, y + 1, streak);
            }
        }
        // Amber reflection path below the lamp, broken into short dashes.
        int rx = (int)(w * 0.75f);
        for (int i = 0; i < 7; i++)
        {
            int y = horizon + 3 + i * Math.Max(2, waterH / 8);
            if (y >= h)
            {
                break;
            }
            int rw = Math.Max(3, w / 14 - i * Math.Max(1, w / 90));
            int off = (int)(MathF.Sin(i * 1.7f + phase * 0.35f) * w * 0.012f);
            uint rc = Blend.WithAlpha(i % 2 == 0 ? Amber : Face, (byte)(140 - i * 14));
            Shapes.FillRect(canvas, new Rect(Math.Max(0, rx - rw / 2 + off), y, rw, 1), rc);
        }
    }

    private void DrawTower(Canvas canvas, WelcomeSceneFrame frame, int w, int h, int horizon)
    {
        float cx = w * 0.75f;
        DrawRockBase(canvas, cx, horizon, Math.Max(3, w / 26));
        var scene = new MascotHiResScene(
            frame.MascotCandidate,
            frame.MascotState,
            frame.ReducedMotion ? 0f : frame.TimeMs / 1000f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        Rect destination = new(
            (int)(w * 0.52f),
            (int)(h * 0.20f),
            Math.Max(16, (int)(w * 0.46f)),
            Math.Max(16, horizon - (int)(h * 0.20f)));
        _mascot.Render(canvas, scene, destination);
    }

    private static void DrawRockBase(Canvas canvas, float cx, int baseY, int halfBot)
    {
        int spread = (int)(halfBot * 1.7f);
        int tall = Math.Max(2, canvas.Height / 40);
        Shapes.FillPolygon(canvas,
            [
                new(cx - spread, baseY), new(cx - halfBot * 0.5f, baseY - tall),
                new(cx + halfBot * 0.6f, baseY - tall), new(cx + spread, baseY),
            ], Ink);
        Shapes.StrokeLine(canvas,
            new ShapePoint(cx - spread, baseY), new ShapePoint(cx + spread, baseY), Ink, 1f);
    }

    private static void DrawForeground(Canvas canvas, int w, int h)
    {
        int baseY = (int)(h * 0.82f);
        // Dark pier silhouette, bottom-left, with a single warm lamp dot.
        Shapes.FillPolygon(canvas,
            [
                new(0, h), new(0, baseY + h / 18), new(w * 0.20f, baseY + h / 14),
                new(w * 0.27f, h), new(0, h),
            ], Ink);
        int postTop = baseY - h / 24;
        foreach (float fx in new[] { 0.04f, 0.10f, 0.17f, 0.22f })
        {
            int x = (int)(w * fx);
            Shapes.StrokeLine(canvas, new ShapePoint(x, h), new ShapePoint(x, postTop), Ink, 2f);
        }
        Shapes.StrokeLine(canvas,
            new ShapePoint(w * 0.03f, postTop), new ShapePoint(w * 0.19f, postTop + h / 40), Ink, 2f);
        int lampX = (int)(w * 0.19f);
        int lampY = postTop + h / 34;
        Gradients.FillRadial(canvas, lampX, lampY, Math.Max(2, w / 40), Blend.WithAlpha(Amber, 160), Blend.WithAlpha(Amber, 0));
        Shapes.FillCircle(canvas, lampX, lampY, Math.Max(1, w / 160), Amber);
    }
}
