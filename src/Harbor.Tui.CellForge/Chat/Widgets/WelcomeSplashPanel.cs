using System.Text;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Welcome;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Empty-session welcome surface painted inside the timeline rect: a stylized
/// HARBOR wordmark, live mascot canvas, local quip bubble, animated water
/// horizon and a compact cheat sheet. It disappears on the first timeline
/// block because the caller paints it only while the timeline is empty.
/// </summary>
public sealed class WelcomeSplashPanel
{
    private const int BannerRows = 2;
    private const int CheatRows = 2;

    private static readonly string[] CheatLines =
    [
        "@file attach · !cmd shell · Ctrl+P settings",
        "/sessions switch · Ctrl+X commands · /undo rewind",
    ];

    private static readonly MascotCanvasFrame FallbackFrame = BuildFallbackFrame();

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
        int headerRows = compact ? WelcomeSplashHeader.CompactHeaderRows : WelcomeSplashHeader.HeaderRows;

        int y = top + Math.Max(0, (area.Height - (headerRows + BannerRows + CheatRows + 9)) / 4);
        WelcomeBackdropPainter.Paint(buffer, area, Backdrop, NowMs);

        Rect header = new(left, y, contentWidth, headerRows);
        HeaderRect = Clip(header, area);
        WelcomeSplashHeader.Paint(buffer, header, compact, area);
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
                WelcomeBackdropPainter.PaintWater(buffer, WaterRect, MascotRect, NowMs);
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
