using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Paints the legacy welcome splash backdrop effects (swirl, fireplace, doom
/// fire, matrix, confetti) and the animated water horizon. Owns the phase
/// math, theme palettes and glyph noise; the splash panel only supplies the
/// clock, area and mascot rect.
/// </summary>
internal static class WelcomeBackdropPainter
{
    private const string WaterLevels = "▁▂▃▄▅▆▇█";
    private const string MatrixGlyphs = "01ABCDEF#%&*+=<>[]{}";
    private static readonly Rune[] ConfettiGlyphs = [new Rune('▄'), new Rune('▀'), new Rune('█'), new Rune('▄')];

    /// <summary>Paints the selected backdrop mode inside <paramref name="area"/>.</summary>
    internal static void Paint(ScreenBuffer buffer, Rect area, WelcomeBackdropMode mode, long nowMs)
    {
        switch (mode)
        {
            case WelcomeBackdropMode.Swirl:
                if (!MotionPreference.ReducedMotion)
                {
                    PaintSwirl(buffer, area, nowMs);
                }

                break;
            case WelcomeBackdropMode.Fireplace:
                PaintFireplace(buffer, area, nowMs);
                break;
            case WelcomeBackdropMode.DoomFire:
                PaintDoomFire(buffer, area, nowMs);
                break;
            case WelcomeBackdropMode.Matrix:
                PaintMatrix(buffer, area, nowMs);
                break;
            case WelcomeBackdropMode.Confetti:
                PaintConfetti(buffer, area, nowMs);
                break;
        }
    }

    /// <summary>Paints the water horizon rows for the given water and mascot rects.</summary>
    internal static void PaintWater(ScreenBuffer buffer, Rect water, Rect mascotRect, long nowMs)
    {
        if (water.Width <= 0 || water.Height <= 0)
        {
            return;
        }

        Rect clip = water.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        bool reduced = MotionPreference.ReducedMotion;
        float phase = reduced || nowMs < 0 ? 0f : nowMs * 0.0017f;
        int baseCenter = water.X + (water.Width / 2);
        int mascotCenter = mascotRect.Width > 0 ? mascotRect.X + (mascotRect.Width / 2) : baseCenter;
        float beamOffset = reduced ? 0f : MathF.Sin(phase * 0.62f) * MathF.Min(6f, water.Width * 0.07f);
        float beamCenter = baseCenter + beamOffset;
        float maxRadius = MathF.Max(4f, water.Width * 0.42f);
        float rippleRadius = reduced ? MathF.Min(water.Width * 0.16f, 12f) : (phase * 7f) % maxRadius;
        uint sparkSalt = reduced || nowMs < 0 ? 0u : (uint)(nowMs / 170);

        Span<PackedColor> crest = stackalloc PackedColor[8];
        for (int i = 0; i < crest.Length; i++)
        {
            float t = i / 7f;
            crest[i] = ProjectRgb(
                LerpChannel(0x1D, 0x9E, t),
                LerpChannel(0x6E, 0xEB, t),
                LerpChannel(0x8A, 0xFF, t));
        }

        PackedColor deepTop = ProjectRgb(0x0D, 0x3B, 0x52);
        PackedColor deepMid = ProjectRgb(0x0A, 0x2B, 0x3F);
        PackedColor deepBottom = ProjectRgb(0x06, 0x12, 0x1E);
        PackedColor beam = ProjectRgb(0xFB, 0xBF, 0x24);
        PackedColor beamBright = ProjectRgb(0xFD, 0xE6, 0x8A);
        PackedColor ring = ProjectRgb(0x67, 0xE8, 0xF9);
        PackedColor spark = ProjectRgb(0xD9, 0xF5, 0xFF);
        PackedColor canvasBg = ProjectColor(ChatPalette.Bg);
        int fadeCols = Math.Min(4, Math.Max(1, water.Width / 8));
        for (int row = 0; row < water.Height; row++)
        {
            int y = water.Y + row;
            if (y < clip.Y || y >= clip.Bottom)
            {
                continue;
            }

            float rowBias = row * 0.55f;
            for (int col = 0; col < water.Width; col++)
            {
                int x = water.X + col;
                if (x < clip.X || x >= clip.Right)
                {
                    continue;
                }

                float nx = col * 0.16f;
                float wave = (0.55f * MathF.Sin(nx + (phase * 1.7f) + rowBias))
                    + (0.30f * MathF.Sin((nx * 0.52f) - (phase * 1.4f) + (row * 0.4f)))
                    + (0.15f * MathF.Sin((nx * 2.0f) + (phase * 2.3f) + (row * 0.25f)));
                float crest01 = Math.Clamp((wave * 0.5f) + 0.5f, 0f, 1f);
                int level = (int)((crest01 * 7f) + 0.5f);
                level = Math.Clamp(level, 0, 7);

                if (reduced)
                {
                    if (row == 0)
                    {
                        var stillStyle = new CellStyle(crest[4], deepTop);
                        buffer.SetRune(x, y, new Rune(WaterLevels[level]), in stillStyle);
                    }
                    else
                    {
                        var stillStyle = new CellStyle(bg: row == 1 ? deepMid : deepBottom);
                        buffer.SetRune(x, y, new Rune(' '), in stillStyle);
                    }

                    continue;
                }

                PackedColor baseColor = row == 0 ? deepTop : row == 1 ? deepMid : deepBottom;
                PackedColor bg = baseColor;
                if (row > 0)
                {
                    bg = BlendColor(bg, crest[Math.Min(level, 4)], 0.08f + (0.12f * crest01 * (1f - (row * 0.3f))));
                }

                PackedColor fg = crest[level];
                float beamDistance = MathF.Abs(x - beamCenter);
                if (beamDistance <= 1.1f + (row * 0.45f))
                {
                    float beamMix = Math.Clamp(1f - (beamDistance / (1.6f + (row * 0.5f))), 0f, 1f);
                    if (row == 0)
                    {
                        fg = BlendColor(fg, beamBright, 0.85f * beamMix);
                        bg = BlendColor(bg, beam, 0.26f * beamMix);
                    }
                    else
                    {
                        bg = BlendColor(bg, beam, 0.30f * beamMix);
                    }
                }

                float mascotDistance = MathF.Abs(x - mascotCenter);
                if (MathF.Abs(mascotDistance - rippleRadius) <= 0.85f)
                {
                    if (row == 0)
                    {
                        fg = BlendColor(fg, ring, 0.72f);
                    }
                    else
                    {
                        bg = BlendColor(bg, ring, row == 1 ? 0.44f : 0.28f);
                    }
                }

                if (!reduced)
                {
                    uint hash = Mix((uint)x, (uint)(y + 1), sparkSalt);
                    if ((hash & 0x7Fu) == 0u)
                    {
                        if (row == 0)
                        {
                            fg = BlendColor(fg, spark, 0.80f);
                        }
                        else
                        {
                            bg = BlendColor(bg, (hash & 0x100u) != 0u ? beam : spark, 0.26f);
                        }
                    }
                }

                int edgeCol = Math.Min(col, water.Width - 1 - col);
                float edgeFade = Math.Clamp((edgeCol + 0.5f) / fadeCols, 0f, 1f);
                edgeFade = edgeFade * edgeFade * (3f - (2f * edgeFade));
                fg = BlendColor(canvasBg, fg, edgeFade);
                bg = BlendColor(canvasBg, bg, edgeFade);

                if (row == 0)
                {
                    var style = new CellStyle(fg, bg);
                    buffer.SetRune(x, y, new Rune(WaterLevels[level]), in style);
                }
                else
                {
                    var style = new CellStyle(bg: bg);
                    buffer.SetRune(x, y, new Rune(' '), in style);
                }
            }
        }
    }

    private static void PaintFireplace(ScreenBuffer buffer, Rect area, long nowMs)
    {
        Rect clip = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        HarborTheme theme = TerminalColorPalette.Current;
        RgbColor canvas = theme.Background;
        RgbColor deep = MixRgb(canvas, theme.Error, 0.34f);
        RgbColor mid = MixRgb(theme.Error, theme.Warning, 0.58f);
        RgbColor hot = MixRgb(theme.Warning, theme.Text, 0.48f);
        bool reduced = MotionPreference.ReducedMotion;
        float time = reduced || nowMs < 0 ? 0f : nowMs * 0.001f;
        uint emberSalt = reduced || nowMs < 0 ? 0u : (uint)(nowMs / 160);
        int fade = Math.Max(2, Math.Min(8, Math.Min(area.Width, area.Height) / 6));
        float width = Math.Max(1, area.Width - 1);
        float height = Math.Max(1, area.Height - 1);
        var space = new Rune(' ');
        for (int y = clip.Y; y < clip.Bottom; y++)
        {
            float ny = (y - area.Y) / height;
            float top = y - area.Y;
            float bottom = area.Bottom - 1 - y;
            for (int x = clip.X; x < clip.Right; x++)
            {
                float nx = (x - area.X) / width;
                float dx = (nx - 0.5f) * 1.55f;
                float dy = ny - 1.04f;
                float dist = MathF.Sqrt((dx * dx) + (dy * dy));
                float flicker = reduced
                    ? 0.74f
                    : 0.74f + (0.17f * MathF.Sin((time * 2.1f) + (nx * 7.5f)))
                        + (0.09f * MathF.Sin((time * 3.7f) + (ny * 5f) + (nx * 3.1f)));
                float heat = Math.Clamp((1f - (dist * 1.24f)) * flicker, 0f, 1f);
                float lift = Math.Clamp((ny * ny * 0.55f) + (heat * 0.62f), 0f, 1f);
                RgbColor color = MixRgb(canvas, deep, lift);
                color = MixRgb(color, mid, Math.Clamp(heat * 0.78f, 0f, 1f));
                color = MixRgb(color, hot, Math.Clamp(heat * heat * 0.72f * flicker, 0f, 1f));
                if (!reduced && heat > 0.18f)
                {
                    uint hash = Mix((uint)x, (uint)(y + 17), emberSalt);
                    if ((hash & 0x1FFu) == 0u)
                    {
                        color = MixRgb(color, hot, 0.82f);
                    }
                }

                int left = x - area.X;
                int right = area.Right - 1 - x;
                float edge = Math.Min(Math.Min(left, right), Math.Min(top, bottom)) / (float)fade;
                float blend = Math.Clamp(edge, 0f, 1f);
                blend = blend * blend * (3f - (2f * blend));
                color = MixRgb(canvas, color, blend);
                var style = new CellStyle(bg: ProjectRgb(color.R, color.G, color.B));
                buffer.SetRune(x, y, space, in style);
            }
        }
    }

    private static void PaintDoomFire(ScreenBuffer buffer, Rect area, long nowMs)
    {
        Rect clip = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        HarborTheme theme = TerminalColorPalette.Current;
        RgbColor canvas = theme.Background;
        Span<RgbColor> palette = stackalloc RgbColor[8];
        palette[0] = canvas;
        palette[1] = MixRgb(canvas, theme.Error, 0.30f);
        palette[2] = MixRgb(canvas, theme.Error, 0.58f);
        palette[3] = MixRgb(canvas, theme.Error, 0.86f);
        palette[4] = theme.Error;
        palette[5] = MixRgb(theme.Error, theme.Warning, 0.55f);
        palette[6] = theme.Warning;
        palette[7] = MixRgb(theme.Warning, theme.Text, 0.45f);
        bool reduced = MotionPreference.ReducedMotion;
        float time = reduced || nowMs < 0 ? 0f : nowMs * 0.001f;
        int fade = Math.Max(2, Math.Min(8, Math.Min(area.Width, area.Height) / 6));
        float width = Math.Max(1, area.Width - 1);
        float height = Math.Max(1, area.Height - 1);
        var space = new Rune(' ');
        for (int y = clip.Y; y < clip.Bottom; y++)
        {
            int ry = y - area.Y;
            float up = (area.Height - 1 - ry) / height;
            float top = ry;
            float bottom = area.Bottom - 1 - y;
            for (int x = clip.X; x < clip.Right; x++)
            {
                int rx = x - area.X;
                float nx = rx / width;
                float tongue = reduced
                    ? (0.55f * MathF.Sin(nx * 13.2f)) + (0.30f * MathF.Sin((nx * 5.7f) + (up * 2.4f))) + (0.15f * MathF.Sin((nx * 21f) + (up * 4f)))
                    : (0.55f * MathF.Sin((nx * 13.2f) + (time * 3.1f)))
                        + (0.30f * MathF.Sin((nx * 5.7f) - (time * 2.2f) + (up * 2.4f)))
                        + (0.15f * MathF.Sin((nx * 21f) + (time * 4.7f) + (up * 4f)));
                float grain = (Hash01((uint)rx, (uint)(ry / 2), 19u) - 0.5f) * 0.18f;
                float centerBias = 0.82f + (0.18f * MathF.Cos((nx - 0.5f) * 3.1f));
                float heat = Math.Clamp((0.95f - (up * 1.58f) + (tongue * (0.10f + (0.17f * up))) + grain) * centerBias, 0f, 1f);
                int index = Math.Clamp((int)((heat * 7.6f) + 0.5f), 0, 7);
                RgbColor color = palette[index];
                int left = rx;
                int right = area.Right - 1 - x;
                float edge = Math.Min(Math.Min(left, right), Math.Min(top, bottom)) / (float)fade;
                float blend = Math.Clamp(edge, 0f, 1f);
                blend = blend * blend * (3f - (2f * blend));
                color = MixRgb(canvas, color, blend);
                var style = new CellStyle(bg: ProjectRgb(color.R, color.G, color.B));
                buffer.SetRune(x, y, space, in style);
            }
        }
    }

    private static void PaintMatrix(ScreenBuffer buffer, Rect area, long nowMs)
    {
        Rect clip = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        HarborTheme theme = TerminalColorPalette.Current;
        RgbColor canvas = theme.Background;
        RgbColor green = MixRgb(theme.Success, theme.Accent, 0.12f);
        RgbColor bright = MixRgb(theme.Success, theme.Text, 0.55f);
        bool reduced = MotionPreference.ReducedMotion;
        float time = reduced || nowMs < 0 ? 0f : nowMs * 0.001f;
        uint glyphSalt = reduced || nowMs < 0 ? 0u : (uint)(nowMs / 120);
        int fade = Math.Max(2, Math.Min(8, Math.Min(area.Width, area.Height) / 6));
        float rows = Math.Max(1, area.Height);
        var space = new Rune(' ');
        for (int y = clip.Y; y < clip.Bottom; y++)
        {
            int ry = y - area.Y;
            float top = ry;
            float bottom = area.Bottom - 1 - y;
            for (int x = clip.X; x < clip.Right; x++)
            {
                int cx = x - area.X;
                float speed = 2.4f + (Hash01((uint)cx, 1u, 5u) * 4.5f);
                float phase = Hash01((uint)cx, 2u, 9u) * (rows + 10f);
                float head = reduced
                    ? (phase % (rows + 6f)) - 3f
                    : ((phase + (time * speed)) % (rows + 10f)) - 3f;
                int trail = 7 + (int)(Hash01((uint)cx, 3u, 13u) * 12f);
                float d = head - ry;
                float intensity = 0f;
                if (ry <= head && d <= trail)
                {
                    intensity = 1f - (d / trail);
                }

                float wash = 0.012f + (0.026f * Hash01((uint)cx, 4u, 17u));
                RgbColor color = MixRgb(canvas, green, Math.Clamp(wash + (intensity * 0.10f), 0f, 1f));
                bool drawGlyph = false;
                int glyphIndex = 0;
                if (intensity > 0f)
                {
                    color = MixRgb(color, green, Math.Clamp(intensity * 0.34f, 0f, 1f));
                    if (intensity > 0.88f)
                    {
                        color = MixRgb(color, bright, Math.Clamp((intensity - 0.88f) / 0.12f * 0.60f, 0f, 1f));
                    }

                    uint cellHash = Mix((uint)(cx * 31), (uint)(ry * 17), glyphSalt);
                    if (intensity > 0.30f && (cellHash & 0x3u) == 0u)
                    {
                        drawGlyph = true;
                        glyphIndex = (int)(Mix((uint)cx, (uint)ry, glyphSalt) % (uint)MatrixGlyphs.Length);
                    }
                }

                int left = cx;
                int right = area.Right - 1 - x;
                float edge = Math.Min(Math.Min(left, right), Math.Min(top, bottom)) / (float)fade;
                float blend = Math.Clamp(edge, 0f, 1f);
                blend = blend * blend * (3f - (2f * blend));
                RgbColor faded = MixRgb(canvas, color, blend);
                PackedColor bgProjected = ProjectRgb(faded.R, faded.G, faded.B);
                if (drawGlyph)
                {
                    RgbColor glyphColor = MixRgb(faded, bright, 0.45f);
                    var style = new CellStyle(ProjectRgb(glyphColor.R, glyphColor.G, glyphColor.B), bgProjected);
                    buffer.SetRune(x, y, new Rune(MatrixGlyphs[glyphIndex]), in style);
                }
                else
                {
                    var style = new CellStyle(bg: bgProjected);
                    buffer.SetRune(x, y, space, in style);
                }
            }
        }
    }

    private static void PaintConfetti(ScreenBuffer buffer, Rect area, long nowMs)
    {
        Rect clip = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 3 || clip.Height <= 3)
        {
            return;
        }

        HarborTheme theme = TerminalColorPalette.Current;
        Span<RgbColor> palette = stackalloc RgbColor[5];
        palette[0] = MixRgb(theme.Accent, theme.Text, 0.16f);
        palette[1] = MixRgb(theme.Warning, theme.Text, 0.16f);
        palette[2] = MixRgb(theme.Error, theme.Text, 0.16f);
        palette[3] = MixRgb(theme.Success, theme.Text, 0.16f);
        palette[4] = MixRgb(theme.Tool, theme.Text, 0.16f);
        bool reduced = MotionPreference.ReducedMotion;
        float time = reduced || nowMs < 0 ? 0f : nowMs * 0.001f;
        int count = Math.Clamp((area.Width * area.Height) / 55, 14, 64);
        float spanX = Math.Max(1, area.Width - 4);
        float spanY = Math.Max(1, area.Height - 2);
        for (int i = 0; i < count; i++)
        {
            float x = 2f + (Hash01((uint)i, 3u, 21u) * spanX);
            float speed = 2.2f + (Hash01((uint)i, 5u, 23u) * 4.4f);
            float phase = Hash01((uint)i, 7u, 29u) * (area.Height + 4f);
            float y = reduced
                ? phase % Math.Max(1f, area.Height - 2f)
                : ((phase + (time * speed)) % (area.Height + 4f)) - 2f;
            float sway = reduced ? 0f : MathF.Sin((time * 2.2f) + (i * 1.7f)) * 2.2f;
            int cx = area.X + (int)MathF.Round(x + sway);
            int cy = area.Y + (int)MathF.Round(y);
            if (cy < clip.Y || cy >= clip.Bottom || cx < clip.X + 1 || cx >= clip.Right - 1)
            {
                continue;
            }

            RgbColor flake = palette[i % palette.Length];
            var style = new CellStyle(fg: ProjectRgb(flake.R, flake.G, flake.B));
            buffer.SetRune(cx, cy, ConfettiGlyphs[i & 3], in style);
        }
    }

    private static void PaintSwirl(ScreenBuffer buffer, Rect area, long nowMs)
    {
        Rect clip = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        bool reduced = MotionPreference.ReducedMotion;
        float phase = reduced || nowMs < 0 ? 0f : nowMs * 0.00045f;
        PackedColor canvasBg = ProjectColor(ChatPalette.Bg);
        (byte bgR, byte bgG, byte bgB) = canvasBg.IsRgb ? canvasBg.RgbChannels : ((byte)11, (byte)19, (byte)28);
        int fade = Math.Max(2, Math.Min(8, Math.Min(area.Width, area.Height) / 6));
        var space = new Rune(' ');
        for (int y = clip.Y; y < clip.Bottom; y++)
        {
            float fy = y * 0.24f;
            int top = y - area.Y;
            int bottom = area.Bottom - 1 - y;
            for (int x = clip.X; x < clip.Right; x++)
            {
                float fx = x * 0.18f;
                float v = MathF.Sin(fx + (fy * 0.6f) + phase)
                    + MathF.Sin((fy * 1.35f) - (fx * 0.35f) - (phase * 0.7f))
                    + (0.5f * MathF.Sin(((fx + fy) * 0.8f) + (phase * 1.3f)));
                int index = (int)((v + 2.5f) * (15f / 5f));
                if (index < 0)
                {
                    index = 0;
                }
                else if (index > 15)
                {
                    index = 15;
                }

                int left = x - area.X;
                int right = area.Right - 1 - x;
                float edge = Math.Min(Math.Min(left, right), Math.Min(top, bottom)) / (float)fade;
                float blend = Math.Clamp(edge, 0f, 1f);
                blend = blend * blend * (3f - (2f * blend));
                byte r = LerpChannel(bgR, (byte)(7 + ((index * 8) / 15)), blend);
                byte g = LerpChannel(bgG, (byte)(11 + ((index * 14) / 15)), blend);
                byte b = LerpChannel(bgB, (byte)(18 + ((index * 17) / 15)), blend);
                var style = new CellStyle(bg: ProjectRgb(r, g, b));
                buffer.SetRune(x, y, space, in style);
            }
        }
    }

    private static RgbColor MixRgb(RgbColor from, RgbColor to, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        return new RgbColor(
            LerpChannel(from.R, to.R, clamped),
            LerpChannel(from.G, to.G, clamped),
            LerpChannel(from.B, to.B, clamped));
    }

    private static float Hash01(uint x, uint y, uint z) => (Mix(x, y, z) & 0xFFFFu) / 65535f;

    private static PackedColor BlendColor(PackedColor from, PackedColor to, float t)
    {
        if (!from.IsRgb || !to.IsRgb)
        {
            return from;
        }

        (byte fr, byte fg, byte fb) = from.RgbChannels;
        (byte tr, byte tg, byte tb) = to.RgbChannels;
        return ProjectRgb(
            LerpChannel(fr, tr, t),
            LerpChannel(fg, tg, t),
            LerpChannel(fb, tb, t));
    }

    private static PackedColor ProjectColor(PackedColor color)
    {
        if (!color.IsRgb)
        {
            return color;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        return ProjectRgb(r, g, b);
    }

    private static PackedColor ProjectRgb(byte r, byte g, byte b) =>
        TerminalColorOutput.Project(new RgbColor(r, g, b), TerminalColorPalette.ColorMode);

    private static byte LerpChannel(byte from, byte to, float t)
    {
        float value = from + ((to - from) * t);
        int rounded = (int)MathF.Round(value);
        return (byte)Math.Clamp(rounded, 0, 255);
    }

    private static uint Mix(uint x, uint y, uint z)
    {
        unchecked
        {
            uint h = (x * 374761393u) + (y * 668265263u) + (z * 2246822519u);
            h ^= h >> 13;
            h *= 1274126177u;
            h ^= h >> 16;
            return h;
        }
    }
}
