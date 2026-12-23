using System.Text;
using Harbor.DesignSystem;
using Harbor.Ui.Framework.Projection;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Empty-session welcome surface painted inside the timeline rect: a stylized
/// HARBOR wordmark, live mascot canvas, local quip bubble, animated water
/// horizon and a compact cheat sheet. It disappears on the first timeline
/// block because the caller paints it only while the timeline is empty.
/// </summary>
public sealed class WelcomeSplashPanel
{
    private const int HeaderRows = 5;
    private const int CompactHeaderRows = 1;
    private const int BannerRows = 2;
    private const int CheatRows = 2;
    private const string WaterLevels = "▁▂▃▄▅▆▇█";
    private const string MatrixGlyphs = "01ABCDEF#%&*+=<>[]{}";
    private static readonly Rune[] ConfettiGlyphs = [new Rune('▄'), new Rune('▀'), new Rune('█'), new Rune('▄')];

    private static readonly string[] CheatLines =
    [
        "@file attach · !cmd shell · /settings appearance",
        "/sessions switch · Ctrl+X commands · /undo rewind",
    ];

    private static readonly MascotCanvasFrame FallbackFrame = BuildFallbackFrame();
    private static readonly MascotCanvasFrame Wordmark = BuildWordmark();

    private readonly SpeechBubble _bubble = new();
    private readonly MascotCanvas _canvas = new();
    private MascotSurface? _threeD;
    private string _lastBubbleText = string.Empty;
    private int _lastBubbleWidth = -1;

    /// <summary>True when the splash may paint on an empty session.</summary>
    public bool Enabled { get; set; }

    /// <summary>Selected baked pack used for the live mascot preview.</summary>
    public MascotPack Pack { get; set; } = MascotPack.BuiltIn;

    /// <summary>Selected art direction for the procedural mascot engine.</summary>
    public MascotArtStyle ArtStyle { get; set; } = MascotArtStyle.HarborMix;

    /// <summary>Welcome backdrop mode: swirl, waves or off.</summary>
    public WelcomeBackdropMode Backdrop { get; set; } = WelcomeBackdropMode.Swirl;

    /// <summary>Deterministic color-capability override; null detects from the environment.</summary>
    internal MascotColorMode? ColorModeOverride { get; set; }

    /// <summary>Terminal window focus; unfocused windows pause the 3D engine.</summary>
    public bool WindowFocused { get; set; } = true;

    /// <summary>Optional candidate override for the 3D splash when <see cref="Pack" /> is a shared built-in pack.</summary>
    public MascotCandidateId? CandidateOverride { get; set; }

    /// <summary>Optional inline-image sink used when Kitty hi-res rendering is enabled.</summary>
    public IInlineImageSink? Images { get; set; }

    /// <summary>When true and <see cref="Images" /> is enabled, place the hi-res PNG; otherwise paint hybrid cells.</summary>
    public bool KittyMode { get; set; }

    /// <summary>Deterministic visual-state pin for gallery/preview captures.</summary>
    internal MascotVisualState? StateOverride { get; set; }

    /// <summary>True when the selected pack renders with the procedural 3D engine.</summary>
    public bool IsThreeD => Pack.IsThreeD;

    /// <summary>Last rendered 3D frame hash, or null when the splash is 2D.</summary>
    internal ulong? FrameHash => _threeD?.Engine.FrameHash;

    /// <summary>Engine facade for tests and debug snapshots; null until 3D activates.</summary>
    internal MascotEngine? Engine => _threeD?.Engine;

    /// <summary>Local quip engine whose current text feeds the bubble.</summary>
    public MascotQuips Quips { get; set; } = MascotQuips.Disabled;

    /// <summary>Dim welcome line compatible with the legacy banner.</summary>
    public string Banner { get; set; } = "Harbor — modular AI coding agent [cellforge]";

    /// <summary>Model line shown under the banner.</summary>
    public string ModelLine { get; set; } = string.Empty;

    /// <summary>Clock used for frame selection (milliseconds).</summary>
    public long NowMs { get; set; } = -1;

    /// <summary>True when the last paint produced a splash.</summary>
    public bool Visible { get; private set; }

    /// <summary>Wordmark header rect from the last paint.</summary>
    public Rect HeaderRect { get; private set; }

    /// <summary>Live mascot rect from the last paint.</summary>
    public Rect MascotRect { get; private set; }

    /// <summary>Speech bubble rect from the last paint.</summary>
    public Rect BubbleRect { get; private set; }

    /// <summary>Water horizon rect from the last paint.</summary>
    public Rect WaterRect { get; private set; }

    /// <summary>Cheat sheet rect from the last paint.</summary>
    public Rect CheatSheetRect { get; private set; }

    /// <summary>Banner/model rect from the last paint.</summary>
    public Rect BannerRect { get; private set; }

    /// <summary>Bubble text painted on the last frame (empty when hidden).</summary>
    public string BubbleText { get; private set; } = string.Empty;

    /// <summary>Routes a click on the splash mascot to the 3D engine; returns true on hit.</summary>
    public bool HandleClick(int column, int row, long nowMs) =>
        _threeD is not null && _threeD.HandleClick(column, row, nowMs);

    /// <summary>Triggers the <c>/boop</c> glasses reaction on the splash engine.</summary>
    public void BoopCommand(long nowMs)
    {
        if (_threeD is not null)
        {
            _threeD.Engine.BoopCommand(nowMs);
        }
    }

    /// <summary>Paints the splash inside <paramref name="area"/> when enabled and not empty.</summary>
    public void Paint(ScreenBuffer buffer, Rect area, bool empty)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Visible = false;
        BubbleText = string.Empty;
        HeaderRect = default;
        MascotRect = default;
        BubbleRect = default;
        WaterRect = default;
        CheatSheetRect = default;
        BannerRect = default;
        if (!Enabled || !empty || area.Width < 24 || area.Height < 10)
        {
            return;
        }

        int contentWidth = Math.Min(area.Width - 2, 96);
        if (contentWidth < 20)
        {
            return;
        }

        int left = area.X + Math.Max(0, (area.Width - contentWidth) / 2);
        int top = area.Y;
        int bottom = area.Bottom;
        bool compact = area.Height < 20 || contentWidth < 48;
        int headerRows = compact ? CompactHeaderRows : HeaderRows;

        int y = top + Math.Max(0, (area.Height - (headerRows + BannerRows + CheatRows + 9)) / 4);
        PaintBackdrop(buffer, area);

        Rect header = new(left, y, contentWidth, headerRows);
        HeaderRect = Clip(header, area);
        PaintHeader(buffer, header, compact, area);
        y += headerRows + 1;

        int footerHeight = BannerRows + CheatRows;
        int footerTop = bottom - footerHeight;
        int waterRows = compact ? 1 : 3;
        int waterTop = footerTop - waterRows - 1;
        int waterRectY = waterTop >= y + 4 ? waterTop : -1;
        int compositionBottom = waterRectY >= 0 ? waterRectY - 1 : footerTop - 1;
        int middleHeight = Math.Max(4, compositionBottom - y);
        bool threeD = Pack.IsThreeD;
        if (threeD)
        {
            int desiredRows = Math.Min(compact ? 5 : 18, Math.Max(4, middleHeight));
            int desiredCols = Math.Min(contentWidth, Math.Min(64, Math.Max(8, 4 * (desiredRows - 2))));
            int mascotWidth3D = Math.Min(contentWidth, desiredCols + 2);
            int mascotX3D;
            int mascotY = y;
            bool sideBySide3D = contentWidth >= 56 && middleHeight >= desiredRows;
            if (sideBySide3D)
            {
                mascotX3D = left + 1;
                int bubbleX3D = left + mascotWidth3D + 3;
                int bubbleWidth3D = Math.Max(20, left + contentWidth - bubbleX3D);
                int mascotRows3D = Math.Min(desiredRows + 2, middleHeight);
                MascotRect = Clip(new Rect(mascotX3D, mascotY, mascotWidth3D, mascotRows3D), area);
                BubbleRect = Clip(new Rect(bubbleX3D, y, bubbleWidth3D, Math.Min(5, middleHeight)), area);
            }
            else
            {
                int stackedMascot = Math.Min(desiredRows, Math.Max(4, middleHeight - 4));
                mascotX3D = left + Math.Max(0, (contentWidth - mascotWidth3D) / 2);
                MascotRect = Clip(new Rect(mascotX3D, mascotY, mascotWidth3D, stackedMascot), area);
                int bubbleTop = mascotY + stackedMascot + 1;
                int availableBubble = Math.Max(0, compositionBottom - bubbleTop);
                BubbleRect = Clip(new Rect(left, bubbleTop, contentWidth, Math.Min(5, availableBubble)), area);
            }

            PaintThreeDMascot(buffer);
        }
        else
        {
            int mascotHeight = Math.Min(compact ? 4 : 6, Math.Max(3, middleHeight));
            var mascotFrame = ResolveFrame();
            int frameWidth = Math.Max(1, mascotFrame.Width);
            int mascotWidth = Math.Min(contentWidth, Math.Max(12, frameWidth + 2));
            int mascotX;
            int mascotY = y;
            bool sideBySide = contentWidth >= 52 && middleHeight >= 6;
            if (sideBySide)
            {
                mascotX = left + 2;
                int bubbleX = left + mascotWidth + 3;
                int bubbleWidth = Math.Max(20, left + contentWidth - bubbleX);
                MascotRect = Clip(new Rect(mascotX, mascotY, mascotWidth, Math.Min(mascotHeight, middleHeight)), area);
                BubbleRect = Clip(new Rect(bubbleX, y, bubbleWidth, Math.Min(5, middleHeight)), area);
            }
            else
            {
                mascotX = left + Math.Max(0, (contentWidth - mascotWidth) / 2);
                int stackedMascot = Math.Min(mascotHeight, Math.Max(3, middleHeight - 4));
                MascotRect = Clip(new Rect(mascotX, mascotY, mascotWidth, stackedMascot), area);
                int bubbleTop = mascotY + stackedMascot + 1;
                int availableBubble = Math.Max(0, compositionBottom - bubbleTop);
                BubbleRect = Clip(new Rect(left, bubbleTop, contentWidth, Math.Min(5, availableBubble)), area);
            }

            PaintMascot(buffer, mascotFrame);
        }

        PaintBubble(buffer);
        if (waterRectY >= 0)
        {
            WaterRect = Clip(new Rect(left, waterRectY, contentWidth, waterRows), area);
            if (Backdrop != WelcomeBackdropMode.Off)
            {
                PaintWater(buffer);
            }
        }

        BannerRect = Clip(new Rect(left, footerTop, contentWidth, BannerRows), area);
        CheatSheetRect = Clip(new Rect(left, footerTop + BannerRows, contentWidth, CheatRows), area);
        PaintBanner(buffer);
        PaintCheatSheet(buffer, compact);

        Visible = true;
    }

    private MascotCanvasFrame ResolveFrame()
    {
        MascotPackState state = StateForQuip(Quips.LastEvent);
        MascotCanvasTrack? track = Pack.TrackFor(state) ?? Pack.TrackFor(MascotPackState.Idle);
        if (track is not null && track.Frames.Length > 0)
        {
            return track.FrameAt(NowMs < 0 ? 0 : NowMs);
        }

        return FallbackFrame;
    }

    private static MascotPackState StateForQuip(MascotQuipEvent evt)
    {
        switch (evt)
        {
            case MascotQuipEvent.Welcome:
            case MascotQuipEvent.Idle:
            case MascotQuipEvent.Restored:
            case MascotQuipEvent.Undo:
                return MascotPackState.Idle;
            case MascotQuipEvent.Thinking:
                return MascotPackState.Thinking;
            case MascotQuipEvent.Working:
            case MascotQuipEvent.LongWait:
            case MascotQuipEvent.CacheHit:
            case MascotQuipEvent.ContextHigh:
                return MascotPackState.Working;
            case MascotQuipEvent.Approval:
            case MascotQuipEvent.Permission:
                return MascotPackState.Approval;
            case MascotQuipEvent.Subagents:
                return MascotPackState.Subagents;
            case MascotQuipEvent.Reconnecting:
                return MascotPackState.Reconnecting;
            case MascotQuipEvent.Error:
            case MascotQuipEvent.Abort:
                return MascotPackState.Error;
            case MascotQuipEvent.Sleep:
            case MascotQuipEvent.Night:
                return MascotPackState.Sleep;
            case MascotQuipEvent.Boop:
                return MascotPackState.Boop;
        }

        return MascotPackState.Idle;
    }

    private void PaintHeader(ScreenBuffer buffer, Rect rect, bool compact, Rect clip)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        if (compact || Wordmark.Width > rect.Width)
        {
            PaintCompactHeader(buffer, rect, clip);
            return;
        }

        int originX = rect.X + ((rect.Width - Wordmark.Width) / 2);
        for (int row = 0; row < Wordmark.Height && row < rect.Height; row++)
        {
            int y = rect.Y + row;
            if (y < clip.Y || y >= clip.Bottom || y < 0 || y >= buffer.Rows)
            {
                continue;
            }

            for (int col = 0; col < Wordmark.Width; col++)
            {
                MascotCanvasCell cell = Wordmark.CellAt(col, row);
                if (cell.Glyph.Value == 0 || cell.Glyph.Value == ' ')
                {
                    continue;
                }

                int x = originX + col;
                if (x < rect.X || x >= rect.Right || x < clip.X || x >= clip.Right || x < 0 || x >= buffer.Cols)
                {
                    continue;
                }

                var style = new CellStyle(ProjectColor(cell.Color), attrs: StyleAttr.Bold);
                buffer.SetRune(x, y, cell.Glyph, in style);
            }
        }
    }

    private static void PaintCompactHeader(ScreenBuffer buffer, Rect rect, Rect clip)
    {
        const int width = 6;
        int x = rect.X + Math.Max(0, (rect.Width - width) / 2);
        int y = rect.Y;
        if (y < clip.Y || y >= clip.Bottom)
        {
            return;
        }

        var left = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        var right = new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold);
        buffer.SetText(x, y, "HAR", left);
        buffer.SetText(x + 3, y, "BOR", right);
    }

    private void PaintBackdrop(ScreenBuffer buffer, Rect area)
    {
        switch (Backdrop)
        {
            case WelcomeBackdropMode.Swirl:
                if (!MotionPreference.ReducedMotion)
                {
                    PaintSwirl(buffer, area);
                }

                break;
            case WelcomeBackdropMode.Fireplace:
                PaintFireplace(buffer, area);
                break;
            case WelcomeBackdropMode.DoomFire:
                PaintDoomFire(buffer, area);
                break;
            case WelcomeBackdropMode.Matrix:
                PaintMatrix(buffer, area);
                break;
            case WelcomeBackdropMode.Confetti:
                PaintConfetti(buffer, area);
                break;
        }
    }

    private void PaintFireplace(ScreenBuffer buffer, Rect area)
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
        float time = reduced || NowMs < 0 ? 0f : NowMs * 0.001f;
        uint emberSalt = reduced || NowMs < 0 ? 0u : (uint)(NowMs / 160);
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

    private void PaintDoomFire(ScreenBuffer buffer, Rect area)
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
        palette[1] = MixRgb(canvas, theme.Error, 0.42f);
        palette[2] = MixRgb(canvas, theme.Error, 0.78f);
        palette[3] = theme.Error;
        palette[4] = MixRgb(theme.Error, theme.Warning, 0.52f);
        palette[5] = theme.Warning;
        palette[6] = MixRgb(theme.Warning, theme.Text, 0.55f);
        palette[7] = MixRgb(theme.Warning, theme.Text, 0.86f);
        bool reduced = MotionPreference.ReducedMotion;
        float time = reduced || NowMs < 0 ? 0f : NowMs * 0.001f;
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
                float grain = (Hash01((uint)rx, (uint)(ry / 2), 19u) - 0.5f) * 0.22f;
                float centerBias = 0.84f + (0.16f * MathF.Cos((nx - 0.5f) * 3.1f));
                float heat = Math.Clamp((0.98f - (up * 1.04f) + (tongue * (0.13f + (0.21f * up))) + grain) * centerBias, 0f, 1f);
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

    private void PaintMatrix(ScreenBuffer buffer, Rect area)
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
        float time = reduced || NowMs < 0 ? 0f : NowMs * 0.001f;
        uint glyphSalt = reduced || NowMs < 0 ? 0u : (uint)(NowMs / 120);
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

                float wash = 0.035f + (0.055f * Hash01((uint)cx, 4u, 17u));
                RgbColor color = MixRgb(canvas, green, Math.Clamp(wash + (intensity * 0.20f), 0f, 1f));
                bool drawGlyph = false;
                int glyphIndex = 0;
                if (intensity > 0f)
                {
                    color = MixRgb(color, green, Math.Clamp(intensity * 0.68f, 0f, 1f));
                    if (intensity > 0.82f)
                    {
                        color = MixRgb(color, bright, Math.Clamp((intensity - 0.82f) / 0.18f * 0.85f, 0f, 1f));
                    }

                    uint cellHash = Mix((uint)(cx * 31), (uint)(ry * 17), glyphSalt);
                    if (intensity > 0.22f && (cellHash & 0x3u) != 0u)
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
                    RgbColor glyphColor = MixRgb(bright, faded, 0.25f);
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

    private void PaintConfetti(ScreenBuffer buffer, Rect area)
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
        float time = reduced || NowMs < 0 ? 0f : NowMs * 0.001f;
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

    private static RgbColor MixRgb(RgbColor from, RgbColor to, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        return new RgbColor(
            LerpChannel(from.R, to.R, clamped),
            LerpChannel(from.G, to.G, clamped),
            LerpChannel(from.B, to.B, clamped));
    }

    private static float Hash01(uint x, uint y, uint z) => (Mix(x, y, z) & 0xFFFFu) / 65535f;

    private void PaintSwirl(ScreenBuffer buffer, Rect area)
    {
        Rect clip = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return;
        }

        bool reduced = MotionPreference.ReducedMotion;
        float phase = reduced || NowMs < 0 ? 0f : NowMs * 0.00045f;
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

    private void PaintWater(ScreenBuffer buffer)
    {
        Rect water = WaterRect;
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
        float phase = reduced || NowMs < 0 ? 0f : NowMs * 0.0017f;
        int baseCenter = water.X + (water.Width / 2);
        int mascotCenter = MascotRect.Width > 0 ? MascotRect.X + (MascotRect.Width / 2) : baseCenter;
        float beamOffset = reduced ? 0f : MathF.Sin(phase * 0.62f) * MathF.Min(6f, water.Width * 0.07f);
        float beamCenter = baseCenter + beamOffset;
        float maxRadius = MathF.Max(4f, water.Width * 0.42f);
        float rippleRadius = reduced ? MathF.Min(water.Width * 0.16f, 12f) : (phase * 7f) % maxRadius;
        uint sparkSalt = reduced || NowMs < 0 ? 0u : (uint)(NowMs / 170);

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

    private void PaintThreeDMascot(ScreenBuffer buffer)
    {
        if (MascotRect.Width <= 0 || MascotRect.Height <= 0 || !Pack.IsThreeD)
        {
            return;
        }

        int maxCols = Math.Clamp(MascotRect.Width, 8, 64);
        int maxRows = Math.Clamp(MascotRect.Height, 4, 32);
        int rows = Math.Clamp(Math.Min(maxRows, (maxCols / 4) + 2), 4, 32);
        int cols = Math.Min(maxCols, Math.Max(8, 4 * (rows - 2)));
        MascotColorMode colorMode = ColorModeOverride
            ?? _threeD?.Engine.ColorMode
            ?? MascotEnvironment.DetectColorMode();
        bool reduced = MotionPreference.ReducedMotion;
        MascotCandidateId candidate = CandidateOverride ?? Pack.ThreeDCandidate;
        if (_threeD is null)
        {
            _threeD = new MascotSurface(candidate, colorMode, reduced, Images, KittyMode);
        }

        _threeD.Images = Images;
        _threeD.KittyMode = KittyMode;
        _threeD.AnchorBottom = true;
        MascotVisualState state = StateOverride
            ?? (Quips.IsVisible
                ? MascotStateMap.FromQuipEvent(Quips.LastEvent)
                : MascotVisualState.Idle);
        MascotEngine engine = _threeD.Engine;
        engine.ArtStyle = ArtStyle;
        engine.HideWater = true;
        engine.SetCustomModel(Pack.SdfModel);
        engine.State = state;
        engine.SetActiveSubagents(
            Quips.IsVisible && Quips.LastEvent == MascotQuipEvent.Subagents ? Quips.LastCount : 0);
        _threeD.Configure(candidate, cols, rows, colorMode, reduced);
        _ = _threeD.Tick(NowMs >= 0 ? NowMs : 0, WindowFocused);
        _threeD.Paint(buffer, MascotRect);
    }

    private void PaintMascot(ScreenBuffer buffer, MascotCanvasFrame frame)
    {
        if (MascotRect.Width <= 0 || MascotRect.Height <= 0 || frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        _canvas.Frame = frame;
        _canvas.Center = true;
        _canvas.Paint(buffer, MascotRect);
    }

    private void PaintBubble(ScreenBuffer buffer)
    {
        string text = Quips.CurrentText;
        if (text.Length == 0)
        {
            text = "Welcome to Harbor.";
        }

        if (BubbleRect.Width <= 4 || BubbleRect.Height < 3)
        {
            return;
        }

        if (!string.Equals(text, _lastBubbleText, StringComparison.Ordinal) || BubbleRect.Width != _lastBubbleWidth)
        {
            _lastBubbleText = text;
            _lastBubbleWidth = BubbleRect.Width;
            _bubble.Set(text, BubbleRect.Width);
        }

        if (!_bubble.IsVisible)
        {
            return;
        }

        _bubble.Paint(buffer, BubbleRect);
        BubbleText = text;
    }

    private void PaintBanner(ScreenBuffer buffer)
    {
        if (BannerRect.Width <= 0 || BannerRect.Height <= 0)
        {
            return;
        }

        var dim = ChatPalette.Dim;
        string banner = PanelChrome.FitOverlayText(Banner, BannerRect.Width);
        buffer.SetText(BannerRect.X + Math.Max(0, (BannerRect.Width - UnicodeWidth.Width(banner.AsSpan())) / 2),
            BannerRect.Y, banner, dim);
        if (ModelLine.Length > 0 && BannerRect.Height >= 2)
        {
            string model = PanelChrome.FitOverlayText(ModelLine, BannerRect.Width);
            buffer.SetText(BannerRect.X + Math.Max(0, (BannerRect.Width - UnicodeWidth.Width(model.AsSpan())) / 2),
                BannerRect.Y + 1, model, dim);
        }
    }

    private void PaintCheatSheet(ScreenBuffer buffer, bool compact)
    {
        if (CheatSheetRect.Width <= 0 || CheatSheetRect.Height <= 0)
        {
            return;
        }

        var style = new CellStyle(ChatPalette.Text, attrs: StyleAttr.Dim);
        int rows = compact ? 1 : Math.Min(CheatLines.Length, CheatSheetRect.Height);
        for (int i = 0; i < rows; i++)
        {
            string line = i < CheatLines.Length ? CheatLines[i] : CheatLines[0];
            string fitted = PanelChrome.FitOverlayText(line, CheatSheetRect.Width);
            int x = CheatSheetRect.X + Math.Max(0, (CheatSheetRect.Width - UnicodeWidth.Width(fitted.AsSpan())) / 2);
            buffer.SetText(x, CheatSheetRect.Y + i, fitted, style);
        }
    }

    private static Rect Clip(Rect rect, Rect area) =>
        rect.Width <= 0 || rect.Height <= 0 ? default : rect.Intersect(area);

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

    private static MascotCanvasFrame BuildWordmark()
    {
        string[][] letters =
        [
            [
                "▐▌ ▐▌",
                "▐▌ ▐▌",
                "▐▛▀▜▌",
                "▐▌ ▐▌",
                "▀▘ ▝▀",
            ],
            [
                " ▛▀▜ ",
                "▐▌ ▐▌",
                "▐▛▀▜▌",
                "▐▌ ▐▌",
                "▀▘ ▝▀",
            ],
            [
                "▛▀▀▄ ",
                "▐▌ ▐▌",
                "▛▀▀▘ ",
                "▐▌▐▌ ",
                "▀▘ ▝▀",
            ],
            [
                "▛▀▀▄ ",
                "▐▌ ▐▌",
                "▛▀▀▘ ",
                "▐▌ ▐▌",
                "▀▀▀▘ ",
            ],
            [
                " ▛▀▜ ",
                "▐▌ ▐▌",
                "▐▌ ▐▌",
                "▐▌ ▐▌",
                "▀▘ ▝▀",
            ],
            [
                "▛▀▀▄ ",
                "▐▌ ▐▌",
                "▛▀▀▘ ",
                "▐▌▐▌ ",
                "▀▘ ▝▀",
            ],
        ];

        const int letterWidth = 5;
        const int letterHeight = 5;
        const int gap = 2;
        int width = (letters.Length * letterWidth) + ((letters.Length - 1) * gap);
        var cells = new MascotCanvasCell[width * letterHeight];
        for (int li = 0; li < letters.Length; li++)
        {
            string[] rows = letters[li];
            for (int y = 0; y < letterHeight; y++)
            {
                string row = rows[y];
                for (int cx = 0; cx < letterWidth; cx++)
                {
                    char ch = row[cx];
                    if (ch == ' ')
                    {
                        continue;
                    }

                    int x = (li * (letterWidth + gap)) + cx;
                    float t = (0.68f * (x / (float)(width - 1))) + (0.32f * (y / (float)(letterHeight - 1)));
                    byte r = LerpChannel(0x22, 0xF5, t);
                    byte g = LerpChannel(0xD3, 0x9E, t);
                    byte b = LerpChannel(0xEE, 0x0B, t);
                    if (cx <= 1 && y <= 2)
                    {
                        r = Brighten(r, 0.18f);
                        g = Brighten(g, 0.18f);
                        b = Brighten(b, 0.18f);
                    }

                    if (cx >= 4 || y >= 4)
                    {
                        r = (byte)(r * 0.70f);
                        g = (byte)(g * 0.70f);
                        b = (byte)(b * 0.70f);
                    }

                    if (((x + (y * 3)) % 17) == 0)
                    {
                        r = 0xFE;
                        g = 0xF3;
                        b = 0xC7;
                    }

                    cells[(y * width) + x] = new MascotCanvasCell(new Rune(ch), PackedColor.Rgb(r, g, b));
                }
            }
        }

        return new MascotCanvasFrame(width, letterHeight, cells);
    }

    private static byte Brighten(byte channel, float amount)
    {
        int value = channel + (int)((255 - channel) * amount);
        return (byte)Math.Clamp(value, 0, 255);
    }

    private static MascotCanvasFrame BuildFallbackFrame()
    {
        string[] lines =
        [
            "  ▄▄▄▄▄▄  ",
            " █ ●  ● █ ",
            " █  ᴥ   █ ",
            "  ▀▀▀▀▀▀  ",
        ];
        int width = 0;
        foreach (string line in lines)
        {
            int count = line.EnumerateRunes().Count();
            if (count > width)
            {
                width = count;
            }
        }
        var cells = new MascotCanvasCell[width * lines.Length];
        for (int y = 0; y < lines.Length; y++)
        {
            int x = 0;
            foreach (Rune rune in lines[y].EnumerateRunes())
            {
                PackedColor color = rune.Value == '●' || rune.Value == 'ᴥ'
                    ? PackedColor.Rgb(0xE2, 0xE8, 0xF0)
                    : PackedColor.Rgb(0x38, 0xBD, 0xF8);
                cells[(y * width) + x] = new MascotCanvasCell(rune, color);
                x++;
            }
        }
        return new MascotCanvasFrame(width, lines.Length, cells);
    }
}
