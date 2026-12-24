using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome.Scenes;

/// <summary>Beacon Heart: a large living lighthouse-buoy over an animated night harbor in layered cel-shaded bands.</summary>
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
    public const uint Ink = 0xFF08121Fu;
    /// <summary>Tower cream stripe.</summary>
    public const uint Cream = 0xFFE8D9B0;
    /// <summary>Tower rust stripe.</summary>
    public const uint Rust = 0xFFA34A2Eu;
    /// <summary>Lamp amber.</summary>
    public const uint Amber = 0xFFF2B84Bu;
    /// <summary>Lamp face amber.</summary>
    public const uint Face = 0xFFF7C978u;
    /// <summary>Teal ring accent.</summary>
    public const uint Teal = 0xFF2F7E8Fu;
    /// <summary>Pale moon.</summary>
    public const uint Moon = 0xFFF2DFA8u;

    private const float HorizonFraction = 0.625f;
    private const float MascotCenterFraction = 0.755f;
    private const float MascotBaseFraction = 0.715f;
    private const float MascotHeightFraction = 0.84f;
    private const float MascotAspect = 1.5f;
    private const float LampHeightFraction = 0.462f;
    private const float ForegroundLanternX = 0.088f;
    private const float ForegroundLanternY = 0.732f;

    private const uint SkyDeep = 0xFF10243Eu;
    private const uint SkyLow = 0xFF1E405Eu;
    private const uint HorizonMist = 0xFF3A5F72u;
    private const uint Foam = 0xFFD4EAE4u;
    private const uint InkNoir = 0xFF030B14u;
    private const uint SkyWarm = 0xFF5A4636u;
    private const uint SeaMid = 0xFF173C56u;
    private const uint SeaLow = 0xFF0F2C45u;

    private static readonly uint[] SkyCel = [SkyTop, SkyDeep, SkyMid, SkyLow, HorizonMist, SkyWarm];
    private static readonly uint[] SeaCel = [WaterTop, SeaMid, SeaLow, WaterDeep];

    private static readonly Rect StackCellRect = new(54, 26, 42, 9);
    private static readonly Rect LogoCellRect = new(60, 21, 30, 4);
    private static readonly Rect HintsCellRect = new(54, 35, 42, 2);
    private static readonly Rect[] KeepOutArray = [StackCellRect];

    private static readonly float[] WaveBase = [0.000f, 0.105f, 0.225f, 0.370f, 0.545f, 0.760f];
    private static readonly float[] WaveAmp = [0.0045f, 0.0075f, 0.0115f, 0.017f, 0.024f, 0.033f];
    private static readonly float[] WaveCycles = [7.4f, 6.0f, 4.8f, 3.8f, 2.9f, 2.2f];
    private static readonly float[] WaveSpeedMs = [0.45f, 0.56f, 0.68f, 0.82f, 0.98f, 1.15f];
    private static readonly uint[] WaveColors =
    [
        0xFF2E6478u, 0xFF27596Fu, 0xFF1F4B64u, 0xFF173D57u, 0xFF0F2C45u, 0xFF081A2Fu,
    ];

    private static readonly (float X, float Y, float HalfW, float HalfH)[] CloudSpecs =
    [
        (0.060f, 0.085f, 0.145f, 0.020f),
        (0.300f, 0.190f, 0.115f, 0.016f),
        (0.145f, 0.302f, 0.125f, 0.014f),
        (0.520f, 0.110f, 0.165f, 0.019f),
        (0.790f, 0.195f, 0.145f, 0.017f),
        (0.905f, 0.075f, 0.105f, 0.014f),
        (0.445f, 0.335f, 0.095f, 0.012f),
    ];

    private static readonly float[] ShoreLightX = [0.036f, 0.086f, 0.118f, 0.208f];
    private static readonly float[] ShoreLightY = [0.052f, 0.088f, 0.112f, 0.064f];

    private readonly MascotLayer _mascot = new();
    private Canvas? _bloomScratch;
    private uint[]? _bloomRows;

    /// <inheritdoc />
    public Rect GetMascotCellRect(int cols, int rows) =>
        new(
            Math.Max(0, (cols * 65) / 100),
            Math.Max(0, (rows * 15) / 100),
            Math.Max(1, (cols * 22) / 100),
            Math.Max(1, (rows * 60) / 100));

    /// <inheritdoc />
    public WelcomeSceneId Id => WelcomeSceneId.BeaconHeart;

    /// <inheritdoc />
    public string Label => "Beacon Heart";

    /// <inheritdoc />
    public IReadOnlyList<Rect> KeepOutRects => KeepOutArray;

    /// <summary>Layered harbor palette in paint order, for settings previews and tests.</summary>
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
        return 0.78f + (0.22f * (0.5f + (0.5f * MathF.Sin((t * MathF.Tau) - (MathF.PI / 2f)))));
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

        bool reduced = frame.ReducedMotion;
        float light = Clamp01(frame.Layers.Light);
        float water = Clamp01(frame.Layers.Water);
        float particles = Clamp01(frame.Layers.Particles);
        float mascotI = Clamp01(frame.Layers.Mascot);
        float animTime = reduced ? 0f : frame.TimeMs / 1000f;
        float waveTime = reduced || water <= 0f ? 0f : animTime;
        float starTime = reduced || particles <= 0f ? 0f : animTime;
        float rootLight = Math.Max(0.55f, light);
        float rootWater = Math.Max(0.55f, water);
        float rootParticles = Math.Max(0.35f, particles);
        float beamAngle = BeamAngleAt(frame.TimeMs, reduced);
        float pulse = LampPulseAt(frame.TimeMs, reduced) * rootLight;

        Rect stackPx = CellToPixel(StackCellRect, w, h);
        Rect logoPx = CellToPixel(LogoCellRect, w, h);
        Rect hintsPx = CellToPixel(HintsCellRect, w, h);
        int horizon = Math.Clamp((int)MathF.Round(h * HorizonFraction), 1, Math.Max(1, h - 1));
        int moonR = Math.Max(4, (int)MathF.Round(w * 0.041f));
        int moonCx = Math.Max(moonR + (w / 80), (int)MathF.Round(w * 0.155f));
        int moonCy = Math.Max(moonR + (h / 60), (int)MathF.Round(horizon * 0.43f));

        DrawSky(canvas, w, horizon, animTime);
        DrawStars(canvas, w, horizon, starTime, rootParticles, moonCx, moonCy, moonR, logoPx);
        DrawMoonAndClouds(canvas, w, h, animTime, rootLight, moonCx, moonCy, moonR);

        Rect mascotDest = GetMascotDestinationRect(w, h);
        float mascotCx = mascotDest.X + (mascotDest.Width * 0.5f);
        float lampX = mascotCx;
        float lampY = mascotDest.Bottom - (mascotDest.Height * LampHeightFraction);
        DrawBeam(canvas, w, beamAngle, pulse, lampX, lampY);
        DrawDistantShore(canvas, w, horizon, animTime, rootLight);
        DrawWater(canvas, w, h, horizon, waveTime, rootWater, rootLight, stackPx, logoPx, hintsPx, moonCx, mascotCx);
        DrawForeground(canvas, w, h, animTime, rootLight);
        DrawAtmosphere(canvas, w, h);
        FinishBackground(canvas, w, h, rootLight);
        DrawCalmPockets(canvas, w, h, stackPx, logoPx, hintsPx);

        if (mascotI > 0f)
        {
            DrawMascot(canvas, frame, mascotDest, stackPx, animTime);
        }

        Grain.Apply(canvas, 0xBEA1u, 0.006f);
    }

    private static void DrawSky(Canvas canvas, int w, int horizon, float animTime)
    {
        FillCelVerticalBands(canvas, new Rect(0, 0, w, horizon), SkyCel, Math.Max(1.5f, horizon * 0.010f), animTime);

        int hazeH = Math.Max(2, horizon / 9);
        int top = horizon - hazeH;
        uint warm = Blend.Argb(110, 0xC9, 0x84, 0x4E);
        Span<uint> pixels = canvas.Pixels;
        for (int y = top; y < horizon; y++)
        {
            float t = (y - top) / (float)hazeH;
            int level = Math.Clamp((int)MathF.Round(t * t * 7f), 0, 16);
            if (level <= 0)
            {
                continue;
            }

            int row = y * w;
            if (level >= 16)
            {
                for (int x = 0; x < w; x++)
                {
                    pixels[row + x] = Blend.Over(pixels[row + x], warm);
                }

                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y) < level)
                {
                    mask |= 1 << k;
                }
            }

            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                for (int x = r; x < w; x += 4)
                {
                    int index = row + x;
                    pixels[index] = Blend.Over(pixels[index], warm);
                }
            }
        }
    }

    private static void DrawStars(
        Canvas canvas,
        int w,
        int horizon,
        float starTime,
        float rootParticles,
        int moonCx,
        int moonCy,
        int moonR,
        Rect logoPx)
    {
        int stepX = Math.Max(10, w / 62);
        int stepY = Math.Max(10, horizon / 24);
        int limitY = Math.Max(1, (horizon * 84) / 100);
        int baseSize = Math.Max(1, (int)MathF.Round(w / 820f));
        int clearR = Math.Max(4, moonR * 3);
        long clearR2 = (long)clearR * clearR;
        for (int gy = stepY / 2; gy < limitY; gy += stepY)
        {
            for (int gx = stepX / 2; gx < w; gx += stepX)
            {
                float n = Grain.Noise01(gx, gy, 0x57A2u);
                if (n < 0.90f)
                {
                    continue;
                }

                int x = gx + (int)MathF.Round((Grain.Noise01(gx, gy, 0x51A7u) - 0.5f) * stepX * 0.85f);
                int y = gy + (int)MathF.Round((Grain.Noise01(gx + 17, gy + 5, 0x51A7u) - 0.5f) * stepY * 0.85f);
                if ((uint)x >= (uint)w || (uint)y >= (uint)limitY || y < 0)
                {
                    continue;
                }

                int dx = x - moonCx;
                int dy = y - moonCy;
                if ((((long)dx * dx) + ((long)dy * dy)) < clearR2)
                {
                    continue;
                }

                if (logoPx.Contains(x, y))
                {
                    continue;
                }

                float twinkle = 0.62f + (0.38f * MathF.Sin((starTime * (0.9f + (n * 2.2f))) + (n * 41f)));
                float strength = Math.Clamp((n - 0.90f) / 0.10f, 0f, 1f);
                float alpha = (0.28f + (0.62f * strength)) * rootParticles * twinkle;
                int size = n > 0.975f ? baseSize + 1 : baseSize;
                uint color = n > 0.975f ? 0xFFF5E7C2u : n > 0.94f ? 0xFFC2E0E2u : 0xFF8FB8CCu;
                Shapes.FillRect(canvas, new Rect(x, y, size, size), Blend.WithAlpha(color, ByteOf(alpha * 255f)));
                if (n > 0.985f)
                {
                    int midX = x + (size / 2);
                    int midY = y + (size / 2);
                    int arm = Math.Max(2, baseSize * 2);
                    int thin = Math.Max(1, size / 2);
                    uint armColor = Blend.WithAlpha(color, ByteOf(alpha * 165f));
                    Shapes.FillRect(canvas, new Rect(midX - arm, midY, (arm * 2) + 1, thin), armColor);
                    Shapes.FillRect(canvas, new Rect(midX, midY - arm, thin, (arm * 2) + 1), armColor);
                }
            }
        }
    }

    private static void DrawMoonAndClouds(
        Canvas canvas,
        int w,
        int h,
        float driftTime,
        float rootLight,
        int moonCx,
        int moonCy,
        int moonR)
    {
        int halo1 = Math.Max(4, (int)MathF.Round(moonR * 4.2f));
        int halo2 = Math.Max(3, (int)MathF.Round(moonR * 2.2f));
        FillStippleDisc(canvas, moonCx, moonCy, halo1, Blend.Argb(ByteOf(26f * rootLight), 0x8F, 0xB6, 0xCE), 0.34f);
        FillStippleDisc(canvas, moonCx, moonCy, halo2, Blend.Argb(ByteOf(42f * rootLight), 0xE8, 0xD6, 0xA6), 0.48f);

        int inkW = Math.Max(2, (int)MathF.Round(w / 520f));
        Shapes.FillCircle(canvas, moonCx, moonCy, moonR + inkW, InkNoir);
        Shapes.FillCircle(canvas, moonCx, moonCy, moonR, 0xFFC9B47Eu);
        Shapes.FillCircle(canvas, moonCx - (moonR / 12), moonCy - (moonR / 12), Math.Max(1, moonR - (moonR / 6)), Moon);
        Shapes.FillCircle(canvas, moonCx - (moonR / 4), moonCy - (moonR / 4), Math.Max(1, (moonR * 2) / 5), 0xFFFBF0CCu);
        DrawCrater(canvas, moonCx + (moonR / 4), moonCy + (moonR / 5), Math.Max(1, moonR / 5));
        DrawCrater(canvas, moonCx - (moonR / 4), moonCy + (moonR / 8), Math.Max(1, moonR / 7));
        DrawCrater(canvas, moonCx + (moonR / 10), moonCy + (moonR / 2), Math.Max(1, moonR / 9));
        int strokeW = Math.Max(1, moonR / 10);
        Shapes.StrokeLine(canvas,
            new ShapePoint(moonCx - (moonR * 0.56f), moonCy - (moonR * 0.42f)),
            new ShapePoint(moonCx - (moonR * 0.14f), moonCy - (moonR * 0.72f)),
            0xFFFFF8E0u, strokeW);

        int cloudInk = Math.Max(1, (int)MathF.Round(w / 640f));
        for (int i = 0; i < CloudSpecs.Length; i++)
        {
            (float fx, float fy, float halfWFrac, float halfHFrac) = CloudSpecs[i];
            float drift = (MathF.Sin((driftTime * 0.05f) + (i * 1.7f)) * w * 0.010f)
                + (MathF.Sin((driftTime * 0.021f) + (i * 0.9f)) * w * 0.004f);
            int cx = (int)MathF.Round((fx * w) + drift);
            int cy = (int)MathF.Round(fy * h);
            int halfW = Math.Max(4, (int)MathF.Round(halfWFrac * w));
            int halfH = Math.Max(2, (int)MathF.Round(halfHFrac * h));
            bool nearMoon = fx < 0.27f;
            uint ink = Blend.WithAlpha(InkNoir, nearMoon ? (byte)215 : (byte)190);
            uint dark = nearMoon ? 0xFF1E405Eu : 0xFF1A344Cu;
            uint body = nearMoon ? 0xFF5A7C93u : 0xFF3E607Bu;
            uint light = nearMoon ? 0xFF86A6B7u : 0xFF6488A0u;
            uint rim = nearMoon ? 0xFFD2E2E4u : 0xFFB6CCD4u;

            PaintCloudSilhouette(canvas, cx, cy, halfW, halfH, cloudInk, ink);
            PaintCloudSilhouette(canvas, cx, cy, halfW, halfH, 0, dark);
            PaintCloudSilhouette(canvas, cx, cy - Math.Max(1, halfH / 3), halfW, halfH, 0, body);
            PaintCloudSilhouette(canvas, cx - (halfW / 10), cy - Math.Max(2, (halfH * 2) / 3),
                Math.Max(3, (halfW * 82) / 100), Math.Max(2, (halfH * 72) / 100), 0, light);

            int rimR = Math.Max(1, halfH / 3);
            Shapes.FillCircle(canvas, cx - (int)(halfW * 0.20f), cy - (int)(halfH * 0.85f), rimR, rim);
            Shapes.FillCircle(canvas, cx + (int)(halfW * 0.18f), cy - (int)(halfH * 0.98f), Math.Max(1, (int)(rimR * 1.1f)), rim);
            Shapes.FillCapsule(canvas,
                new Rect(cx - (int)(halfW * 0.45f), cy - (int)(halfH * 0.90f), Math.Max(2, halfW / 3), Math.Max(1, halfH / 2)),
                rim);
            FillStippleRect(canvas,
                new Rect(cx - halfW, cy + (halfH / 2), halfW * 2, Math.Max(1, halfH)),
                Blend.Argb(90, 0x03, 0x0B, 0x14), 0.5f);
        }

        int veilW = Math.Max(8, (int)MathF.Round(w * 0.105f));
        int veilH = Math.Max(2, (int)MathF.Round(h * 0.011f));
        int veilDrift = (int)MathF.Round(MathF.Sin((driftTime * 0.04f) + 0.9f) * (w * 0.008f));
        int vcx = moonCx + veilDrift;
        int vcy = moonCy + (moonR / 2);
        Shapes.FillCapsule(canvas,
            new Rect(vcx - veilW - cloudInk, vcy - veilH - cloudInk, (veilW * 2) + (cloudInk * 2), (veilH * 2) + (cloudInk * 2)),
            Blend.WithAlpha(InkNoir, 170));
        Shapes.FillCapsule(canvas,
            new Rect(vcx - veilW, vcy - veilH, veilW * 2, veilH * 2),
            Blend.WithAlpha(0xFF5A7C93u, 190));
        Shapes.FillCapsule(canvas,
            new Rect(vcx - ((veilW * 2) / 3), vcy - veilH, (veilW * 4) / 3, Math.Max(1, veilH)),
            Blend.WithAlpha(0xFFB6CCD4u, 135));
    }

    private static void DrawCrater(Canvas canvas, int cx, int cy, int r)
    {
        if (r <= 0)
        {
            return;
        }

        Shapes.FillCircle(canvas, cx, cy, r, 0xFFA58F60u);
        if (r > 1)
        {
            Shapes.FillCircle(canvas, cx - Math.Max(1, r / 3), cy - Math.Max(1, r / 3), Math.Max(1, r / 2), 0xFFD2BD88u);
        }
    }

    private static void PaintCloudSilhouette(
        Canvas canvas,
        int cx,
        int cy,
        int halfW,
        int halfH,
        int expand,
        uint color)
    {
        int r = Math.Max(2, halfH) + expand;
        int baseH = Math.Max(3, halfH * 2) + (expand * 2);
        Shapes.FillCapsule(canvas,
            new Rect(cx - halfW - expand, cy - (halfH / 2) - expand, (halfW + expand) * 2, baseH),
            color);
        Shapes.FillCircle(canvas, cx - (int)(halfW * 0.55f), cy + (halfH / 4), (int)(r * 0.85f), color);
        Shapes.FillCircle(canvas, cx - (int)(halfW * 0.20f), cy - (int)(halfH * 0.55f), (int)(r * 1.15f), color);
        Shapes.FillCircle(canvas, cx + (int)(halfW * 0.18f), cy - (int)(halfH * 0.85f), r, color);
        Shapes.FillCircle(canvas, cx + (int)(halfW * 0.52f), cy - (int)(halfH * 0.10f), (int)(r * 0.95f), color);
        Shapes.FillCircle(canvas, cx + (int)(halfW * 0.80f), cy + (halfH / 4), (int)(r * 0.75f), color);
    }

    private static void DrawBeam(Canvas canvas, int w, float angle, float pulse, float lampX, float lampY)
    {
        float p = Math.Clamp(pulse, 0f, 1f);
        if (p <= 0f)
        {
            return;
        }

        float leftAngle = MathF.PI + angle;
        float leftLen = w * 1.08f;
        DrawWedge(canvas, lampX, lampY, leftLen, leftAngle, 0.17f, Blend.Argb(ByteOf(20f * p), 0xE8, 0xB8, 0x78));
        DrawWedge(canvas, lampX, lampY, leftLen, leftAngle, 0.095f, Blend.Argb(ByteOf(34f * p), 0xF2, 0xC2, 0x7A));
        DrawWedge(canvas, lampX, lampY, leftLen, leftAngle, 0.040f, Blend.Argb(ByteOf(58f * p), 0xFF, 0xE2, 0xA8));

        float rightAngle = angle;
        float rightLen = w * 0.42f;
        DrawWedge(canvas, lampX, lampY, rightLen, rightAngle, 0.15f, Blend.Argb(ByteOf(16f * p), 0xE8, 0xB8, 0x78));
        DrawWedge(canvas, lampX, lampY, rightLen, rightAngle, 0.075f, Blend.Argb(ByteOf(28f * p), 0xF2, 0xC2, 0x7A));
        DrawWedge(canvas, lampX, lampY, rightLen, rightAngle, 0.028f, Blend.Argb(ByteOf(46f * p), 0xFF, 0xE2, 0xA8));

        int glowR = Math.Max(6, (int)MathF.Round(w * 0.105f));
        int glx = (int)MathF.Round(lampX);
        int gly = (int)MathF.Round(lampY);
        FillStippleDisc(canvas, glx, gly, glowR, Blend.Argb(ByteOf(34f * p), 0xF2, 0xB8, 0x4B), 0.40f);
        FillStippleDisc(canvas, glx, gly, Math.Max(3, glowR / 2), Blend.Argb(ByteOf(52f * p), 0xF2, 0xB8, 0x4B), 0.52f);
    }

    private static void DrawWedge(Canvas canvas, float x, float y, float len, float angle, float spread, uint color)
    {
        if (Blend.AlphaOf(color) == 0)
        {
            return;
        }

        Span<ShapePoint> pts = stackalloc ShapePoint[3];
        float a1 = angle - spread;
        float a2 = angle + spread;
        pts[0] = new ShapePoint(x + (MathF.Cos(angle) * 0.01f), y + (MathF.Sin(angle) * 0.01f));
        pts[1] = new ShapePoint(x + (MathF.Cos(a1) * len), y + (MathF.Sin(a1) * len));
        pts[2] = new ShapePoint(x + (MathF.Cos(a2) * len), y + (MathF.Sin(a2) * len));
        Shapes.FillPolygon(canvas, pts, color);
    }

    private static void DrawDistantShore(Canvas canvas, int w, int horizon, float flickerTime, float rootLight)
    {
        float hz = horizon;
        Span<ShapePoint> far = stackalloc ShapePoint[9];
        far[0] = new ShapePoint(0f, hz + 1f);
        far[1] = new ShapePoint(w * 0.020f, hz - (hz * 0.030f));
        far[2] = new ShapePoint(w * 0.065f, hz - (hz * 0.095f));
        far[3] = new ShapePoint(w * 0.105f, hz - (hz * 0.075f));
        far[4] = new ShapePoint(w * 0.150f, hz - (hz * 0.135f));
        far[5] = new ShapePoint(w * 0.200f, hz - (hz * 0.085f));
        far[6] = new ShapePoint(w * 0.250f, hz - (hz * 0.040f));
        far[7] = new ShapePoint(w * 0.295f, hz);
        far[8] = new ShapePoint(0f, hz);
        Shapes.FillPolygon(canvas, far, 0xFF102A40u);
        float contourW = Math.Max(1.6f, w / 560f);
        Shapes.StrokePolyline(canvas, far[1..8], Blend.WithAlpha(InkNoir, 205), contourW);
        Shapes.StrokePolyline(canvas, far[2..6], Blend.WithAlpha(0xFF3E6C82u, 170), Math.Max(1f, contourW * 0.55f));
        Shapes.StrokePolyline(canvas, far[2..6], Blend.WithAlpha(Teal, 95), Math.Max(1f, w / 900f));

        Span<ShapePoint> near = stackalloc ShapePoint[7];
        near[0] = new ShapePoint(0f, hz + 1f);
        near[1] = new ShapePoint(w * 0.035f, hz - (hz * 0.050f));
        near[2] = new ShapePoint(w * 0.085f, hz - (hz * 0.072f));
        near[3] = new ShapePoint(w * 0.130f, hz - (hz * 0.045f));
        near[4] = new ShapePoint(w * 0.175f, hz - (hz * 0.020f));
        near[5] = new ShapePoint(w * 0.215f, hz);
        near[6] = new ShapePoint(0f, hz);
        Shapes.FillPolygon(canvas, near, 0xFF071524u);
        Shapes.StrokePolyline(canvas, near[1..6], Blend.WithAlpha(InkNoir, 220), contourW);
        Shapes.StrokePolyline(canvas, near[2..5], Blend.WithAlpha(0xFF21465Cu, 150), Math.Max(1f, contourW * 0.5f));

        for (int i = 0; i < ShoreLightX.Length; i++)
        {
            int lx = (int)MathF.Round(w * ShoreLightX[i]);
            int ly = (int)MathF.Round(horizon - (horizon * ShoreLightY[i]));
            float flick = 0.78f + (0.22f * MathF.Sin((flickerTime * 1.7f) + (i * 2.1f)));
            float glow = Math.Clamp(flick * rootLight, 0f, 1f);
            int halo = Math.Max(2, (int)MathF.Round(w * 0.011f));
            FillStippleDisc(canvas, lx, ly, halo, Blend.Argb(ByteOf(78f * glow), 0xF2, 0xB8, 0x4B), 0.42f);
            int r = Math.Max(1, (int)MathF.Round(w / 760f));
            Shapes.FillCircle(canvas, lx, ly, r + 1, Blend.WithAlpha(InkNoir, 190));
            Shapes.FillCircle(canvas, lx, ly, r, i % 2 == 0 ? Face : Amber);
        }
    }

    private static void DrawWater(
        Canvas canvas,
        int w,
        int h,
        int horizon,
        float waveTime,
        float rootWater,
        float rootLight,
        Rect stackPx,
        Rect logoPx,
        Rect hintsPx,
        int moonCx,
        float mascotCx)
    {
        int waterH = h - horizon;
        if (waterH <= 0)
        {
            return;
        }

        FillCelVerticalBands(canvas, new Rect(0, horizon, w, waterH), SeaCel, 0f, 0f);
        for (int k = 0; k < WaveBase.Length; k++)
        {
            float baseY = horizon + (WaveBase[k] * waterH);
            float amp = WaveAmp[k] * h;
            float cycles = WaveCycles[k];
            float phase = (waveTime * WaveSpeedMs[k]) + (k * 1.37f);
            float phase2 = (waveTime * WaveSpeedMs[k] * 1.32f) + (k * 2.11f);
            FillWaterBand(canvas, baseY, amp, cycles, phase, phase2, WaveColors[k], Blend.ScaleRgb(WaveColors[k], 0.74f));
        }

        int hazeH = Math.Max(2, waterH / 6);
        uint warm = Blend.Argb(120, 0xC9, 0x8E, 0x5A);
        Span<uint> waterPixels = canvas.Pixels;
        for (int y = horizon; y < horizon + hazeH && y < h; y++)
        {
            float t = 1f - ((y - horizon) / (float)hazeH);
            int level = Math.Clamp((int)MathF.Round(t * 0.40f * 16f * rootLight), 0, 16);
            if (level <= 0)
            {
                continue;
            }

            int row = y * w;
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y) < level)
                {
                    mask |= 1 << k;
                }
            }

            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                for (int x = r; x < w; x += 4)
                {
                    int index = row + x;
                    waterPixels[index] = Blend.Over(waterPixels[index], warm);
                }
            }
        }

        int lineH = Math.Max(1, h / 420);
        Shapes.FillRect(canvas, new Rect(0, horizon, w, lineH), Blend.WithAlpha(InkNoir, 175));
        Shapes.FillRect(canvas, new Rect(0, horizon + lineH, w, Math.Max(1, lineH / 2)),
            Blend.WithAlpha(Foam, ByteOf(165f * rootWater)));

        for (int k = 0; k < WaveBase.Length; k++)
        {
            float baseY = horizon + (WaveBase[k] * waterH);
            float amp = WaveAmp[k] * h;
            float cycles = WaveCycles[k];
            float phase = (waveTime * WaveSpeedMs[k]) + (k * 1.37f);
            float phase2 = (waveTime * WaveSpeedMs[k] * 1.32f) + (k * 2.11f);

            int troughThickness = Math.Max(1, (int)MathF.Round(h / 380f));
            PaintCrest(canvas, baseY, amp, cycles, phase, phase2, Math.Max(1, h / 300), troughThickness,
                Blend.WithAlpha(InkNoir, (byte)Math.Min(220, 125 + (k * 12))));
            int crestThickness = Math.Max(1, (int)MathF.Round((h / 400f) + (k * 0.35f)));
            uint crestColor = k < 2
                ? Blend.WithAlpha(Foam, ByteOf(205f * rootWater))
                : Blend.WithAlpha(0xFF7FBFCAu, ByteOf(165f * rootWater));
            PaintCrest(canvas, baseY, amp, cycles, phase, phase2, 0, crestThickness, crestColor);

            int dashCount = k < 2 ? 4 : 5;
            int dashH = Math.Max(1, (int)MathF.Round(h / 420f));
            for (int i = 0; i < dashCount; i++)
            {
                float n = Grain.Noise01(i + (k * 19), k, 0x5EA1u);
                float dir = (k % 2 == 0) ? 1f : -1f;
                float travel = waveTime * WaveSpeedMs[k] * 0.030f * dir;
                float u = Frac(((i + 0.30f + (n * 0.55f)) / dashCount) + travel + (k * 0.173f));
                float sx = u * w;
                float y = WaveY(u, baseY, amp, cycles, phase, phase2) - (dashH * 1.1f);
                int dashW = Math.Max(3, (int)MathF.Round((0.012f + (n * 0.022f)) * w));
                int dashX = (int)MathF.Round(sx - (dashW * 0.5f));
                int dashY = (int)MathF.Round(y);
                if (stackPx.Contains(dashX, dashY) || stackPx.Contains(dashX + dashW, dashY)
                    || logoPx.Contains(dashX, dashY) || hintsPx.Contains(dashX, dashY)
                    || hintsPx.Contains(dashX + dashW, dashY))
                {
                    continue;
                }

                bool isWarm = sx > w * 0.60f;
                uint color = isWarm
                    ? (n > 0.55f ? 0xFFF4C97Au : 0xFFD9964Fu)
                    : (n > 0.50f ? Foam : 0xFF93C4CFu);
                float alpha = (0.58f + (0.34f * n)) * (1f - (k * 0.075f)) * rootWater * (isWarm ? 0.86f : 1f);
                Shapes.FillCapsule(canvas, new Rect(dashX, dashY + Math.Max(1, dashH), dashW, Math.Max(1, dashH)),
                    Blend.WithAlpha(InkNoir, ByteOf(95f * rootWater)));
                Shapes.FillCapsule(canvas,
                    new Rect(dashX, dashY, dashW, Math.Max(2, dashH * 2)),
                    Blend.WithAlpha(color, ByteOf(alpha * 255f)));
            }
        }

        int pathStart = horizon + Math.Max(2, waterH / 22);
        int pathCount = 20;
        for (int i = 0; i < pathCount; i++)
        {
            float v = (i + 0.5f) / pathCount;
            int y = pathStart + (int)MathF.Round(waterH * 0.60f * v);
            if (y >= h - 1)
            {
                break;
            }

            float n = Grain.Noise01(i, 37, 0xA11CEu);
            float spread = (0.012f + (v * 0.030f)) * w;
            float wob = MathF.Sin((i * 1.17f) + (waveTime * 1.4f) + (n * 2f)) * spread * 0.5f;
            int segW = Math.Max(3, (int)MathF.Round((0.018f + (v * 0.036f) + (n * 0.018f)) * w));
            int segH = Math.Max(2, (int)MathF.Round((h / 320f) * (1f + v)));
            int cx = moonCx + (int)MathF.Round(wob + ((n - 0.5f) * spread));
            float shimmer = 0.76f + (0.24f * MathF.Sin((waveTime * 1.9f) + (i * 1.7f)));
            float alpha = (0.72f - (v * 0.34f)) * rootWater * shimmer;
            if (alpha <= 0.02f)
            {
                continue;
            }

            uint color = n > 0.65f ? 0xFFE8F0DFu : n > 0.35f ? 0xFFB9D8D8u : 0xFF7FB4BEu;
            Shapes.FillCapsule(canvas, new Rect(cx - (segW / 2), y + segH, segW, Math.Max(1, segH)),
                Blend.WithAlpha(InkNoir, ByteOf(70f * rootWater)));
            Shapes.FillCapsule(canvas, new Rect(cx - (segW / 2), y, segW, segH), Blend.WithAlpha(color, ByteOf(alpha * 255f)));
            if (n > 0.45f)
            {
                int coreW = Math.Max(2, segW / 3);
                Shapes.FillCapsule(canvas, new Rect(cx - (coreW / 2), y, coreW, Math.Max(1, segH - 1)),
                    Blend.WithAlpha(0xFFF5F2DEu, ByteOf(Math.Min(1f, alpha + 0.15f) * 255f)));
            }
        }

        int baseWaterY = (int)MathF.Round(h * 0.705f);
        int poolX = (int)MathF.Round(mascotCx);
        FillStippleDisc(canvas, poolX, (int)MathF.Round(h * 0.795f), Math.Max(8, (int)MathF.Round(w * 0.135f)),
            Blend.Argb(ByteOf(38f * rootLight), 0xF2, 0xA9, 0x4C), 0.38f);

        int warmStart = baseWaterY + Math.Max(2, h / 120);
        int warmCount = 22;
        for (int i = 0; i < warmCount; i++)
        {
            float v = (i + 0.5f) / warmCount;
            int y = warmStart + (int)MathF.Round((h - warmStart) * v);
            if (y >= h)
            {
                break;
            }

            float n = Grain.Noise01(i, 71, 0xA3B1u);
            float halfSpread = (0.014f + (v * 0.062f)) * w;
            float wobble = MathF.Sin((i * 0.91f) + (waveTime * 1.65f) + (n * 2.8f)) * halfSpread * 0.55f;
            int cx = poolX + (int)MathF.Round(wobble + ((n - 0.5f) * halfSpread * 0.5f));
            int segW = Math.Max(4, (int)MathF.Round((0.030f + (v * 0.055f) + (n * 0.040f)) * w));
            int segH = Math.Max(2, (int)MathF.Round(h * (0.005f + (v * 0.003f))));
            if (stackPx.Contains(cx, y) || stackPx.Contains(cx - (segW / 2), y))
            {
                continue;
            }

            float shimmer = 0.78f + (0.22f * MathF.Sin((waveTime * 2.1f) + (i * 1.31f)));
            float alpha = (0.72f - (v * 0.36f)) * shimmer * rootWater * rootLight;
            if (alpha <= 0.02f)
            {
                continue;
            }

            uint color = n > 0.72f ? 0xFFFFE2A2u : n > 0.42f ? Face : n > 0.20f ? Amber : 0xFFD98E3Eu;
            Shapes.FillCapsule(canvas, new Rect(cx - (segW / 2), y + segH, segW, Math.Max(1, segH)),
                Blend.WithAlpha(InkNoir, ByteOf(65f * rootLight * rootWater)));
            Shapes.FillCapsule(canvas, new Rect(cx - (segW / 2), y, segW, segH), Blend.WithAlpha(color, ByteOf(alpha * 255f)));
            if (n > 0.35f)
            {
                int coreW = Math.Max(2, segW / 3);
                Shapes.FillCapsule(canvas, new Rect(cx - (coreW / 2), y, coreW, Math.Max(1, segH - 1)),
                    Blend.WithAlpha(0xFFFFF0C0u, ByteOf(Math.Min(1f, alpha + 0.12f) * 255f)));
            }
        }

        for (int i = 0; i < ShoreLightX.Length; i++)
        {
            int lx = (int)MathF.Round(w * ShoreLightX[i]);
            float flick = 0.74f + (0.26f * MathF.Sin((waveTime * 1.6f) + (i * 1.9f)));
            for (int k = 0; k < 4; k++)
            {
                int y = horizon + (int)MathF.Round(waterH * (0.04f + (k * 0.035f))) + (k * 2);
                int segW = Math.Max(2, (int)MathF.Round((0.018f - (k * 0.003f)) * w));
                int cx = lx + (int)MathF.Round(MathF.Sin((k * 1.4f) + (waveTime * 1.2f) + i) * (w * 0.006f));
                Shapes.FillCapsule(canvas,
                    new Rect(cx - (segW / 2), y, segW, Math.Max(1, (int)MathF.Round(h / 400f))),
                    Blend.WithAlpha((k & 1) == 0 ? Face : Amber,
                        ByteOf((0.68f - (k * 0.11f)) * flick * rootWater * rootLight * 255f)));
            }
        }

        int lanternX = (int)MathF.Round(w * ForegroundLanternX);
        for (int i = 0; i < 5; i++)
        {
            int y = horizon + (int)MathF.Round(waterH * (0.38f + (i * 0.035f)));
            if (y >= h)
            {
                break;
            }

            int segW = Math.Max(3, (int)MathF.Round((0.016f + (i * 0.006f)) * w));
            int cx = lanternX + (int)MathF.Round(MathF.Sin((i * 1.3f) + (waveTime * 1.8f)) * (w * 0.008f));
            float alpha = (0.72f - (i * 0.08f)) * rootWater * rootLight;
            Shapes.FillCapsule(canvas,
                new Rect(cx - (segW / 2), y, segW, Math.Max(1, (int)MathF.Round(h / 380f))),
                Blend.WithAlpha((i & 1) == 0 ? Face : Amber, ByteOf(alpha * 255f)));
        }

        DrawRipples(canvas, w, h, poolX, baseWaterY, waveTime, rootWater, rootLight);
    }

    private static void FillWaterBand(
        Canvas canvas,
        float baseY,
        float amp,
        float cycles,
        float phase,
        float phase2,
        uint color,
        uint shade)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        Span<uint> pixels = canvas.Pixels;
        int ditherSpan = Math.Max(2, height / 30);
        int thirdInt = ditherSpan / 3;
        float thirdFloat = ditherSpan / 3f;
        float ditherDenom = ditherSpan * (2f / 3f);
        Span<int> tops = stackalloc int[Canvas.MaxWidth];
        int minY = height;
        for (int x = 0; x < width; x++)
        {
            float u = width <= 1 ? 0f : x / (float)(width - 1);
            int y0 = (int)MathF.Round(WaveY(u, baseY, amp, cycles, phase, phase2));
            if (y0 < 0)
            {
                y0 = 0;
            }

            if (y0 >= height)
            {
                tops[x] = height;
                continue;
            }

            tops[x] = y0;
            if (y0 < minY)
            {
                minY = y0;
            }
        }

        for (int y = minY; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int depth = y - tops[x];
                if (depth < 0)
                {
                    continue;
                }

                uint c = color;
                if (depth >= ditherSpan)
                {
                    c = shade;
                }
                else if (depth > thirdInt)
                {
                    float t = (depth - thirdFloat) / ditherDenom;
                    int b = Dither.Bayer4(x, y);
                    if (t > ((b + 0.5f) / 16f))
                    {
                        c = shade;
                    }
                }

                pixels[row + x] = c;
            }
        }
    }

    private static void PaintCrest(
        Canvas canvas,
        float baseY,
        float amp,
        float cycles,
        float phase,
        float phase2,
        int offsetY,
        int thickness,
        uint color)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        Span<uint> pixels = canvas.Pixels;
        bool opaque = Blend.AlphaOf(color) == 255;
        int span = Math.Max(1, thickness);
        for (int x = 0; x < width; x++)
        {
            float u = width <= 1 ? 0f : x / (float)(width - 1);
            int y0 = (int)MathF.Round(WaveY(u, baseY, amp, cycles, phase, phase2)) + offsetY;
            int from = Math.Max(0, y0);
            int to = Math.Min(height, y0 + span);
            for (int y = from; y < to; y++)
            {
                int index = (y * width) + x;
                pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
            }
        }
    }

    private static float WaveY(float u, float baseY, float amp, float cycles, float phase, float phase2) =>
        baseY
        + (MathF.Sin((u * cycles * MathF.Tau) + phase) * amp)
        + (MathF.Sin((u * cycles * 2.37f * MathF.Tau) - phase2) * amp * 0.34f);

    private static void DrawRipples(
        Canvas canvas,
        int w,
        int h,
        int cx,
        int cy,
        float waveTime,
        float rootWater,
        float rootLight)
    {
        const int ArcPoints = 9;
        Span<ShapePoint> arc = stackalloc ShapePoint[ArcPoints];
        for (int k = 0; k < 3; k++)
        {
            float cycle = Frac((waveTime * 0.20f) + (k / 3f));
            float rx = (0.065f + (cycle * 0.085f)) * w;
            float ry = Math.Max(1.5f, rx * 0.22f);
            uint baseColor = k == 0 ? Foam : 0xFFE0A45Au;
            float alpha = (1f - cycle) * 0.70f * rootWater * (0.55f + (0.45f * rootLight));
            if (alpha <= 0.02f)
            {
                continue;
            }

            for (int part = 0; part < 2; part++)
            {
                float a0 = part == 0 ? MathF.PI * 0.10f : MathF.PI * 1.10f;
                float a1 = part == 0 ? MathF.PI * 0.90f : MathF.PI * 1.90f;
                for (int i = 0; i < ArcPoints; i++)
                {
                    float a = a0 + ((a1 - a0) * (i / (float)(ArcPoints - 1)));
                    arc[i] = new ShapePoint(cx + (MathF.Cos(a) * rx), (cy + (MathF.Sin(a) * ry)) + 1f);
                }

                Shapes.StrokePolyline(canvas, arc, Blend.WithAlpha(InkNoir, ByteOf(alpha * 170f)), Math.Max(1.5f, h / 320f));
                for (int i = 0; i < ArcPoints; i++)
                {
                    float a = a0 + ((a1 - a0) * (i / (float)(ArcPoints - 1)));
                    arc[i] = new ShapePoint(cx + (MathF.Cos(a) * rx), cy + (MathF.Sin(a) * ry));
                }

                Shapes.StrokePolyline(canvas, arc, Blend.WithAlpha(baseColor, ByteOf(alpha * 255f)), Math.Max(1f, h / 420f));
            }
        }
    }

    private static void DrawForeground(Canvas canvas, int w, int h, float animTime, float rootLight)
    {
        Span<ShapePoint> pts = stackalloc ShapePoint[10];
        pts[0] = new ShapePoint(0f, h * 0.815f);
        pts[1] = new ShapePoint(w * 0.025f, h * 0.800f);
        pts[2] = new ShapePoint(w * 0.062f, h * 0.815f);
        pts[3] = new ShapePoint(w * 0.098f, h * 0.808f);
        pts[4] = new ShapePoint(w * 0.138f, h * 0.833f);
        pts[5] = new ShapePoint(w * 0.182f, h * 0.848f);
        pts[6] = new ShapePoint(w * 0.225f, h * 0.882f);
        pts[7] = new ShapePoint(w * 0.268f, h * 0.925f);
        pts[8] = new ShapePoint(w * 0.312f, h);
        pts[9] = new ShapePoint(0f, h);
        Shapes.FillPolygon(canvas, pts, 0xFF040D18u);

        pts[0] = new ShapePoint(0f, h * 0.824f);
        pts[1] = new ShapePoint(w * 0.028f, h * 0.808f);
        pts[2] = new ShapePoint(w * 0.062f, h * 0.820f);
        pts[3] = new ShapePoint(w * 0.098f, h * 0.814f);
        pts[4] = new ShapePoint(w * 0.138f, h * 0.840f);
        pts[5] = new ShapePoint(w * 0.110f, h * 0.858f);
        pts[6] = new ShapePoint(w * 0.050f, h * 0.846f);
        pts[7] = new ShapePoint(0f, h * 0.850f);
        Shapes.FillPolygon(canvas, pts[..8], 0xFF0B2234u);

        pts[0] = new ShapePoint(w * 0.182f, h * 0.848f);
        pts[1] = new ShapePoint(w * 0.225f, h * 0.882f);
        pts[2] = new ShapePoint(w * 0.268f, h * 0.925f);
        pts[3] = new ShapePoint(w * 0.312f, h);
        pts[4] = new ShapePoint(w * 0.238f, h);
        pts[5] = new ShapePoint(w * 0.205f, h * 0.902f);
        pts[6] = new ShapePoint(w * 0.168f, h * 0.872f);
        Shapes.FillPolygon(canvas, pts[..7], 0xFF1B2530u);

        pts[0] = new ShapePoint(0f, h * 0.900f);
        pts[1] = new ShapePoint(w * 0.070f, h * 0.870f);
        pts[2] = new ShapePoint(w * 0.150f, h * 0.896f);
        pts[3] = new ShapePoint(w * 0.225f, h);
        pts[4] = new ShapePoint(0f, h);
        Shapes.FillPolygon(canvas, pts[..5], 0xFF020812u);

        pts[0] = new ShapePoint(w * 0.010f, h * 0.808f);
        pts[1] = new ShapePoint(w * 0.034f, h * 0.802f);
        pts[2] = new ShapePoint(w * 0.064f, h * 0.817f);
        pts[3] = new ShapePoint(w * 0.100f, h * 0.811f);
        pts[4] = new ShapePoint(w * 0.140f, h * 0.836f);
        pts[5] = new ShapePoint(w * 0.184f, h * 0.851f);
        pts[6] = new ShapePoint(w * 0.227f, h * 0.885f);
        pts[7] = new ShapePoint(w * 0.270f, h * 0.928f);
        Shapes.StrokePolyline(canvas, pts[..8], Blend.WithAlpha(InkNoir, 220), Math.Max(1.6f, w / 600f));
        Shapes.StrokePolyline(canvas, pts[..8], Blend.WithAlpha(0xFF4E8A96u, 160), Math.Max(1f, w / 900f));
        Shapes.StrokePolyline(canvas, pts[4..8], Blend.WithAlpha(Amber, 120), Math.Max(1f, w / 820f));

        float crackW = Math.Max(1f, w / 900f);
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.085f, h * 0.842f), new ShapePoint(w * 0.120f, h * 0.870f), Blend.WithAlpha(InkNoir, 190), Math.Max(1f, crackW * 1.2f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.152f, h * 0.870f), new ShapePoint(w * 0.188f, h * 0.905f), Blend.WithAlpha(InkNoir, 180), Math.Max(1f, crackW * 1.2f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.210f, h * 0.912f), new ShapePoint(w * 0.255f, h * 0.958f), Blend.WithAlpha(0xFF345A66u, 130), crackW);
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.030f, h * 0.812f), new ShapePoint(w * 0.095f, h * 0.812f), Blend.WithAlpha(0xFF4E8A96u, 140), Math.Max(1f, w / 1000f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.125f, h * 0.838f), new ShapePoint(w * 0.172f, h * 0.855f), Blend.WithAlpha(0xFF4E8A96u, 130), Math.Max(1f, w / 1000f));

        float postW = Math.Max(2f, w / 180f);
        pts[0] = new ShapePoint(w * 0.050f, h * 0.690f);
        pts[1] = new ShapePoint(w * 0.063f, h * 0.694f);
        pts[2] = new ShapePoint(w * 0.060f, h * 0.845f);
        pts[3] = new ShapePoint(w * 0.046f, h * 0.842f);
        Shapes.FillPolygon(canvas, pts[..4], 0xFF07141Fu);
        Span<ShapePoint> postEdge = stackalloc ShapePoint[3];
        postEdge[0] = new ShapePoint(w * 0.050f, h * 0.690f);
        postEdge[1] = new ShapePoint(w * 0.063f, h * 0.694f);
        postEdge[2] = new ShapePoint(w * 0.060f, h * 0.845f);
        Shapes.StrokePolyline(canvas, postEdge, Blend.WithAlpha(InkNoir, 220), Math.Max(1.4f, postW / 2f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.060f, h * 0.697f), new ShapePoint(w * 0.057f, h * 0.840f), Blend.WithAlpha(0xFF5E8E98u, 155), Math.Max(1f, postW / 3f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.062f, h * 0.705f), new ShapePoint(w * 0.059f, h * 0.838f), Blend.WithAlpha(Amber, 115), Math.Max(1f, postW / 4f));

        pts[0] = new ShapePoint(w * 0.098f, h * 0.752f);
        pts[1] = new ShapePoint(w * 0.109f, h * 0.756f);
        pts[2] = new ShapePoint(w * 0.106f, h * 0.855f);
        pts[3] = new ShapePoint(w * 0.095f, h * 0.850f);
        Shapes.FillPolygon(canvas, pts[..4], 0xFF06121Du);
        postEdge[0] = new ShapePoint(w * 0.098f, h * 0.752f);
        postEdge[1] = new ShapePoint(w * 0.109f, h * 0.756f);
        postEdge[2] = new ShapePoint(w * 0.106f, h * 0.855f);
        Shapes.StrokePolyline(canvas, postEdge, Blend.WithAlpha(InkNoir, 210), Math.Max(1.2f, postW / 2.5f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.106f, h * 0.759f), new ShapePoint(w * 0.104f, h * 0.850f), Blend.WithAlpha(0xFF5E8E98u, 140), Math.Max(1f, postW / 4f));

        Shapes.StrokeQuadraticBezier(canvas,
            new ShapePoint(w * 0.060f, h * 0.712f),
            new ShapePoint(w * 0.082f, h * 0.742f),
            new ShapePoint(w * 0.104f, h * 0.772f),
            Blend.WithAlpha(0xFF8C7A5Bu, 170), Math.Max(1f, w / 700f));

        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.058f, h * 0.694f), new ShapePoint(w * 0.092f, h * 0.708f), 0xFF06121Du, Math.Max(2f, w / 320f));
        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.090f, h * 0.708f), new ShapePoint(w * ForegroundLanternX, h * (ForegroundLanternY - 0.016f)), 0xFF06121Du, Math.Max(1f, w / 500f));

        int lx = (int)MathF.Round(w * ForegroundLanternX);
        int ly = (int)MathF.Round(h * ForegroundLanternY);
        float flick = 0.84f + (0.16f * MathF.Sin((animTime * 2.2f) + 0.7f) * MathF.Sin((animTime * 1.1f) + 1.9f));
        float glow = Math.Clamp(flick * rootLight, 0f, 1f);
        int glowOuter = Math.Max(5, (int)MathF.Round(w * 0.070f));
        FillStippleDisc(canvas, lx, ly, glowOuter, Blend.Argb(ByteOf(38f * glow), 0xF2, 0xB8, 0x4B), 0.36f);
        FillStippleDisc(canvas, lx, ly, Math.Max(3, (int)MathF.Round(w * 0.026f)), Blend.Argb(ByteOf(62f * glow), 0xFF, 0xD6, 0x86), 0.50f);

        int halfW = Math.Max(2, (int)MathF.Round(w * 0.0085f));
        int halfH = Math.Max(3, (int)MathF.Round(h * 0.019f));
        int lampInk = Math.Max(1, (int)MathF.Round(w / 640f)) + 1;
        Shapes.FillRoundedRect(canvas, new Rect(lx - halfW - lampInk, ly - halfH - lampInk, (halfW * 2) + (lampInk * 2), (halfH * 2) + (lampInk * 2)), 2, InkNoir);
        Shapes.FillRoundedRect(canvas, new Rect(lx - halfW, ly - halfH, halfW * 2, halfH * 2), 2, 0xFFE99636u);
        Shapes.FillRect(canvas, new Rect(lx - halfW + 1, ly - halfH + 1, Math.Max(1, (halfW * 2) - 2), Math.Max(1, halfH)), 0xFFFFDF96u);
        Shapes.FillRect(canvas, new Rect(lx - halfW + 1, ly + (halfH / 3), Math.Max(1, (halfW * 2) - 2), Math.Max(1, (halfH * 2) / 3 - 1)), Amber);
        Shapes.FillCircle(canvas, lx, ly, Math.Max(1, halfW / 2), Blend.WithAlpha(0xFFFFF1C4u, ByteOf(165f + (85f * glow))));
        int capH = Math.Max(1, h / 120);
        Shapes.FillRect(canvas, new Rect(lx - halfW - lampInk, ly - halfH - capH, (halfW * 2) + (lampInk * 2), capH), 0xFF07141Fu);
        Shapes.FillRect(canvas, new Rect(lx - halfW - lampInk, ly + halfH, (halfW * 2) + (lampInk * 2), Math.Max(1, h / 140)), 0xFF07141Fu);
        Shapes.FillRect(canvas, new Rect(lx - 1, ly - halfH - capH, Math.Max(1, w / 700), capH), 0xFF3C4E55u);
        Shapes.FillRect(canvas, new Rect(lx - halfW + 1, ly - halfH + 1, Math.Max(1, w / 700), Math.Max(1, halfH)), 0xFFFFF0C0u);

        Shapes.StrokeLine(canvas, new ShapePoint(w * 0.052f, h * 0.704f), new ShapePoint(w * 0.066f, h * 0.708f), Blend.WithAlpha(0xFF6E8B94u, 90), Math.Max(1f, postW / 4f));
    }

    private static void DrawAtmosphere(Canvas canvas, int w, int h)
    {
        Span<uint> pixels = canvas.Pixels;
        int topH = Math.Max(1, h / 7);
        uint topShade = Blend.Argb(78, 0x02, 0x06, 0x12);
        for (int y = 0; y < topH; y++)
        {
            float t = 1f - (y / (float)topH);
            int level = Math.Clamp((int)MathF.Round(t * 9f), 0, 16);
            if (level <= 0)
            {
                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y) < level)
                {
                    mask |= 1 << k;
                }
            }

            int row = y * w;
            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                for (int x = r; x < w; x += 4)
                {
                    int index = row + x;
                    pixels[index] = Blend.Over(pixels[index], topShade);
                }
            }
        }

        int bottomH = Math.Max(2, h / 8);
        uint bottomShade = Blend.Argb(122, 0x01, 0x05, 0x0F);
        for (int y = h - bottomH; y < h; y++)
        {
            float t = (y - (h - bottomH)) / (float)bottomH;
            int level = Math.Clamp((int)MathF.Round(t * 13f), 0, 16);
            if (level <= 0)
            {
                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y) < level)
                {
                    mask |= 1 << k;
                }
            }

            int row = y * w;
            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                for (int x = r; x < w; x += 4)
                {
                    int index = row + x;
                    pixels[index] = Blend.Over(pixels[index], bottomShade);
                }
            }
        }

        int leftW = Math.Max(1, w / 12);
        uint leftShade = Blend.Argb(84, 0x02, 0x06, 0x12);
        for (int x = 0; x < leftW; x++)
        {
            float t = 1f - (x / (float)leftW);
            int level = Math.Clamp((int)MathF.Round(t * 9f), 0, 16);
            if (level <= 0)
            {
                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(x, k) < level)
                {
                    mask |= 1 << k;
                }
            }

            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                for (int y = r; y < h; y += 4)
                {
                    int index = (y * w) + x;
                    pixels[index] = Blend.Over(pixels[index], leftShade);
                }
            }
        }

        int rightW = Math.Max(1, w / 14);
        uint rightShade = Blend.Argb(74, 0x02, 0x06, 0x12);
        for (int x = w - rightW; x < w; x++)
        {
            float t = (x - (w - rightW)) / (float)rightW;
            int level = Math.Clamp((int)MathF.Round(t * 8f), 0, 16);
            if (level <= 0)
            {
                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(x, k) < level)
                {
                    mask |= 1 << k;
                }
            }

            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                for (int y = r; y < h; y += 4)
                {
                    int index = (y * w) + x;
                    pixels[index] = Blend.Over(pixels[index], rightShade);
                }
            }
        }
    }

    private void FinishBackground(Canvas canvas, int w, int h, float rootLight)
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

        int radius = Math.Clamp(w / 230, 2, 7);
        Glow.Bloom(canvas, _bloomScratch, radius, 184, (0.26f * rootLight) + 0.03f, _bloomRows!);
    }

    private static void DrawCalmPockets(Canvas canvas, int w, int h, Rect stackPx, Rect logoPx, Rect hintsPx)
    {
        SoftPocket(canvas, stackPx, 150, w, h);
        SoftPocket(canvas, logoPx, 84, w, h);
        SoftPocket(canvas, hintsPx, 66, w, h);
    }

    private static void SoftPocket(Canvas canvas, Rect core, int coreAlpha, int w, int h)
    {
        if (core.Width <= 0 || core.Height <= 0)
        {
            return;
        }

        int cx = core.X + (core.Width / 2);
        int cy = core.Y + (core.Height / 2);
        int radius = Math.Max(8, Math.Max((core.Width * 4) / 5, core.Height * 2));
        int maxRadius = Math.Max(1, Math.Max(w, h));
        if (radius > maxRadius)
        {
            radius = maxRadius;
        }

        byte alpha = (byte)Math.Clamp(coreAlpha, 0, 255);
        FillStippleDisc(canvas, cx, cy, radius, Blend.Argb((byte)(alpha * 0.42f), 0x05, 0x0C, 0x18), 0.45f);
        FillStippleDisc(canvas, cx, cy, Math.Max(2, (radius * 3) / 4), Blend.Argb((byte)(alpha * 0.72f), 0x05, 0x0C, 0x18), 0.48f);
        FillStippleDisc(canvas, cx, cy, Math.Max(1, radius / 2), Blend.Argb(alpha, 0x05, 0x0C, 0x18), 0.52f);
        FillStippleDisc(canvas, cx, cy, Math.Max(1, radius / 4), Blend.Argb(alpha, 0x05, 0x0C, 0x18), 0.58f);
    }

    private void DrawMascot(Canvas canvas, WelcomeSceneFrame frame, Rect dest, Rect stackPx, float animTime)
    {
        MascotHiResScene scene = new(
            frame.MascotCandidate,
            frame.MascotState,
            animTime,
            LookX: -0.22f,
            LookY: 0.08f,
            ReducedMotion: frame.ReducedMotion,
            ArtStyle: frame.MascotStyle);
        _mascot.Render(canvas, scene, dest, stackPx);
    }

    private static Rect GetMascotDestinationRect(int w, int h)
    {
        float destH = Math.Max(24f, h * MascotHeightFraction);
        float destW = destH * MascotAspect;
        float cx = w * MascotCenterFraction;
        float bottom = h * MascotBaseFraction;
        int x = (int)MathF.Round(cx - (destW * 0.5f));
        int y = (int)MathF.Round(bottom - destH);
        return new Rect(x, y, Math.Max(1, (int)MathF.Round(destW)), Math.Max(1, (int)MathF.Round(destH)));
    }

    private static void FillCelVerticalBands(Canvas canvas, Rect bounds, uint[] tones, float wobbleAmp, float time)
    {
        if (tones.Length == 0)
        {
            return;
        }

        Rect clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        if (tones.Length == 1)
        {
            Shapes.FillRect(canvas, clipped, tones[0]);
            return;
        }

        int maxIndex = tones.Length - 1;
        float bandH = Math.Max(1f, clipped.Height / (float)maxIndex);
        Span<uint> pixels = canvas.Pixels;
        int width = canvas.Width;
        int clipW = clipped.Width;
        Span<float> wobble = stackalloc float[Canvas.MaxWidth];
        if (wobbleAmp == 0f)
        {
            wobble[..clipW].Clear();
        }
        else
        {
            for (int i = 0; i < clipW; i++)
            {
                int x = clipped.X + i;
                wobble[i] = MathF.Sin((time * 0.35f) + (x * 0.035f)) * wobbleAmp;
            }
        }

        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = y * width;
            int dy = y - clipped.Y;
            for (int i = 0; i < clipW; i++)
            {
                int x = clipped.X + i;
                float f = (dy + wobble[i]) / bandH;
                uint color;
                if (f <= 0f)
                {
                    color = tones[0];
                }
                else
                {
                    int idx = (int)f;
                    if (idx >= maxIndex)
                    {
                        color = tones[maxIndex];
                    }
                    else
                    {
                        color = tones[idx];
                        float frac = f - idx;
                        if (frac > 0.68f)
                        {
                            float d = (frac - 0.68f) / 0.32f;
                            int b = Dither.Bayer4(x, y);
                            if (d > ((b + 0.5f) / 16f))
                            {
                                color = tones[idx + 1];
                            }
                        }
                    }
                }

                pixels[row + x] = color;
            }
        }
    }

    private static void FillStippleDisc(Canvas canvas, int cx, int cy, int radius, uint color, float density)
    {
        if (radius <= 0 || density <= 0f || (color >> 24) == 0)
        {
            return;
        }

        int level = Math.Clamp((int)MathF.Round(density * 16f), 1, 16);
        int width = canvas.Width;
        int height = canvas.Height;
        int y0 = Math.Max(0, cy - radius);
        int y1 = Math.Min(height - 1, cy + radius);
        long r2 = (long)radius * radius;
        Span<uint> pixels = canvas.Pixels;
        bool opaque = (color >> 24) == 0xFFu;
        uint sa = color >> 24;
        uint inv = 255u - sa;
        uint sr = (color >> 16) & 0xFFu;
        uint sg = (color >> 8) & 0xFFu;
        uint sb = color & 0xFFu;
        for (int y = y0; y <= y1; y++)
        {
            long dy = y - cy;
            long rem = r2 - (dy * dy);
            if (rem < 0)
            {
                continue;
            }

            int maxDx = (int)Math.Sqrt(rem);
            while ((long)(maxDx + 1) * (maxDx + 1) <= rem)
            {
                maxDx++;
            }

            while ((long)maxDx * maxDx > rem)
            {
                maxDx--;
            }

            int x0 = Math.Max(0, cx - maxDx);
            int x1 = Math.Min(width - 1, cx + maxDx);
            if (x0 > x1)
            {
                continue;
            }

            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y) < level)
                {
                    mask |= 1 << k;
                }
            }

            int row = y * width;
            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                int start = x0 + ((r - (x0 & 3)) & 3);
                for (int x = start; x <= x1; x += 4)
                {
                    int index = row + x;
                    if (opaque)
                    {
                        pixels[index] = color;
                    }
                    else
                    {
                        uint dst = pixels[index];
                        if ((dst >> 24) == 0xFFu)
                        {
                            pixels[index] = (0xFFu << 24)
                                | (((sr * sa) + (((dst >> 16) & 0xFFu) * inv)) / 255u << 16)
                                | (((sg * sa) + (((dst >> 8) & 0xFFu) * inv)) / 255u << 8)
                                | (((sb * sa) + ((dst & 0xFFu) * inv)) / 255u);
                        }
                        else
                        {
                            pixels[index] = Blend.Over(dst, color);
                        }
                    }
                }
            }
        }
    }

    private static void FillStippleRect(Canvas canvas, Rect bounds, uint color, float density)
    {
        if (density <= 0f || (color >> 24) == 0)
        {
            return;
        }

        Rect clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        int level = Math.Clamp((int)MathF.Round(density * 16f), 1, 16);
        Span<uint> pixels = canvas.Pixels;
        int width = canvas.Width;
        bool opaque = (color >> 24) == 0xFFu;
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int mask = 0;
            for (int k = 0; k < 4; k++)
            {
                if (Dither.Bayer4(k, y) < level)
                {
                    mask |= 1 << k;
                }
            }

            int row = y * width;
            for (int r = 0; r < 4; r++)
            {
                if ((mask & (1 << r)) == 0)
                {
                    continue;
                }

                int start = clipped.X + ((r - (clipped.X & 3)) & 3);
                for (int x = start; x < clipped.Right; x += 4)
                {
                    int index = row + x;
                    pixels[index] = opaque ? color : Blend.Over(pixels[index], color);
                }
            }
        }
    }

    private static int X(int width, float fraction) => (int)MathF.Round(fraction * width);

    private static int Y(int height, float fraction) => (int)MathF.Round(fraction * height);

    private static byte ByteOf(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);

    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    private static float Frac(float value) => value - MathF.Floor(value);

    private static Rect CellToPixel(Rect cell, int pixelWidth, int pixelHeight)
    {
        int x = X(pixelWidth, cell.X / 150f);
        int y = Y(pixelHeight, cell.Y / 40f);
        int width = Math.Max(1, X(pixelWidth, cell.Width / 150f));
        int height = Math.Max(1, Y(pixelHeight, cell.Height / 40f));
        return new Rect(x, y, width, height);
    }
}
