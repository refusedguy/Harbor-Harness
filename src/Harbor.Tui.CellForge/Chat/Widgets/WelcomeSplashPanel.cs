using System.Text;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Empty-session welcome surface painted inside the timeline rect: large
/// half-block HARBOR wordmark, live mascot canvas, local quip bubble and a
/// compact cheat sheet. It disappears on the first timeline block because
/// the caller paints it only while the timeline is empty.
/// </summary>
public sealed class WelcomeSplashPanel
{
    private const int HeaderRows = 5;
    private const int CompactHeaderRows = 1;
    private const int BannerRows = 2;
    private const int CheatRows = 2;

    private static readonly string[] LargeHeader =
    [
        "█  █  ██  ███  ███  ███  ███ ",
        "█  █ █  █ █  █ █  █ █  █ █  █",
        "████ ████ ███  ███  █  █ ███ ",
        "█  █ █  █ █ █  █  █ █  █ █ █ ",
        "█  █ █  █ █  █ ███  ███  █  █",
    ];

    private static readonly string[] CheatLines =
    [
        "@file attach · !cmd shell · /settings appearance",
        "/sessions switch · Ctrl+X commands · /undo rewind",
    ];

    private static readonly MascotCanvasFrame FallbackFrame = BuildFallbackFrame();

    /// <summary>True when the splash may paint on an empty session.</summary>
    public bool Enabled { get; set; }

    /// <summary>Selected baked pack used for the live mascot preview.</summary>
    public MascotPack Pack { get; set; } = MascotPack.BuiltIn;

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

    /// <summary>Cheat sheet rect from the last paint.</summary>
    public Rect CheatSheetRect { get; private set; }

    /// <summary>Banner/model rect from the last paint.</summary>
    public Rect BannerRect { get; private set; }

    /// <summary>Bubble text painted on the last frame (empty when hidden).</summary>
    public string BubbleText { get; private set; } = string.Empty;

    /// <summary>Paints the splash inside <paramref name="area"/> when enabled and not empty.</summary>
    public void Paint(ScreenBuffer buffer, Rect area, bool empty)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Visible = false;
        BubbleText = string.Empty;
        HeaderRect = default;
        MascotRect = default;
        BubbleRect = default;
        CheatSheetRect = default;
        BannerRect = default;
        if (!Enabled || !empty || area.Width < 24 || area.Height < 10)
        {
            return;
        }

        int contentWidth = Math.Min(area.Width - 2, 76);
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
        Rect header = new(left, y, contentWidth, headerRows);
        HeaderRect = Clip(header, area);
        PaintHeader(buffer, header, compact, area);
        y += headerRows + 1;

        int footerHeight = BannerRows + CheatRows;
        int middleHeight = Math.Max(4, bottom - y - footerHeight - 2);
        int mascotHeight = Math.Min(compact ? 4 : 6, Math.Max(3, middleHeight));
        var mascotFrame = ResolveFrame();
        int frameWidth = Math.Max(1, mascotFrame.Width);
        int frameHeight = Math.Max(1, mascotFrame.Height);
        int mascotWidth = Math.Min(contentWidth, Math.Max(12, frameWidth + 2));

        int mascotX;
        int mascotY = y;
        int bubbleX;
        int bubbleY;
        int bubbleWidth;
        bool sideBySide = contentWidth >= 52 && middleHeight >= 6;
        if (sideBySide)
        {
            mascotX = left + 2;
            bubbleX = left + mascotWidth + 3;
            bubbleWidth = Math.Max(20, left + contentWidth - bubbleX);
            bubbleY = y;
            MascotRect = Clip(new Rect(mascotX, mascotY, mascotWidth, Math.Min(mascotHeight, middleHeight)), area);
            BubbleRect = Clip(new Rect(bubbleX, bubbleY, bubbleWidth, Math.Min(5, middleHeight)), area);
        }
        else
        {
            mascotX = left + Math.Max(0, (contentWidth - mascotWidth) / 2);
            int stackedMascot = Math.Min(mascotHeight, Math.Max(3, middleHeight - 4));
            MascotRect = Clip(new Rect(mascotX, mascotY, mascotWidth, stackedMascot), area);
            int bubbleTop = mascotY + stackedMascot + 1;
            int availableBubble = Math.Max(0, bottom - bubbleTop - footerHeight - 1);
            BubbleRect = Clip(new Rect(left, bubbleTop, contentWidth, Math.Min(5, availableBubble)), area);
        }

        PaintMascot(buffer, mascotFrame);
        PaintBubble(buffer);

        int footerTop = bottom - footerHeight;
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
        if (compact)
        {
            int width = 6;
            int x = rect.X + Math.Max(0, (rect.Width - width) / 2);
            var style = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
            buffer.SetText(x, rect.Y, "HARBOR", style);
            return;
        }

        var primary = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        var secondary = new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold);
        for (int row = 0; row < LargeHeader.Length && row < rect.Height; row++)
        {
            string line = LargeHeader[row];
            int width = UnicodeWidth.Width(line.AsSpan());
            if (width > rect.Width)
            {
                continue;
            }

            int x = rect.X + ((rect.Width - width) / 2);
            int y = rect.Y + row;
            if (y < clip.Y || y >= clip.Bottom)
            {
                continue;
            }

            buffer.SetText(x, y, line, row is 1 or 3 ? secondary : primary);
        }
    }

    private void PaintMascot(ScreenBuffer buffer, MascotCanvasFrame frame)
    {
        if (MascotRect.Width <= 0 || MascotRect.Height <= 0 || frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        // Scale-free fallback: show the frame when it fits, otherwise clip it
        // through the generic canvas inside the reserved rect.
        var canvas = new MascotCanvas { Frame = frame, Center = true };
        canvas.Paint(buffer, MascotRect);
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

        var bubble = new SpeechBubble();
        bubble.Set(text, BubbleRect.Width);
        if (!bubble.IsVisible)
        {
            return;
        }

        bubble.Paint(buffer, BubbleRect);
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
