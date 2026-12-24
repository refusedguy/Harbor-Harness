using System.Buffers;
using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Overlay rectangles derived from the stage <paramref name="Area"/>: the
/// HARBOR logo row, the input card, and the model and hints lines below it.
/// </summary>
public readonly record struct WelcomeOverlayLayout(
    Rect Area,
    Rect Logo,
    Rect Card,
    Rect PromptContent,
    Rect ModelLine,
    Rect Hints)
{
    /// <summary>Union box covering logo, card and the lines below it.</summary>
    public Rect Stack =>
        new(Logo.X, Logo.Y, Card.Right - Logo.X, Hints.Bottom - Logo.Y);

    /// <summary>True when the layout has a usable card.</summary>
    public bool IsValid => Card.Width > 0 && Card.Height > 0;
}

/// <summary>
/// The centered welcome input overlay: HARBOR logo above, one translucent
/// card with a left accent rail and padding, then the model/mode line and
/// basic hints below. No tagline and no extra welcome copy. The card paints
/// the live <see cref="ComposerController"/> buffer, so typing, caret,
/// placeholder, dictation and queue state stay shared with the workspace
/// composer. Layout follows the approved reference stack proportions
/// (150 by 40 cells: logo 30 wide at row 21, card 42 wide at row 26) scaled
/// to the stage area, which keeps the overlay inside every scene keep-out.
/// </summary>
public sealed class WelcomeInputCard
{
    /// <summary>Reference design width the stack proportions come from.</summary>
    public const int ReferenceWidth = 150;

    /// <summary>Reference design height the stack proportions come from.</summary>
    public const int ReferenceHeight = 40;

    /// <summary>Default placeholder shown when the composer buffer is empty.</summary>
    public const string DefaultPlaceholder = "Ask anything...";

    /// <summary>Default hints line under the model line.</summary>
    public const string DefaultHints = "@file attach · !cmd shell · /settings";

    private static readonly CellStyle LogoStyle = new(ChatPalette.Accent, attrs: StyleAttr.Bold);
    private static readonly CellStyle ModelStyle = new(ChatPalette.Text);
    private static readonly CellStyle HintStyle = new(ChatPalette.Muted);

    /// <summary>Placeholder for the empty prompt.</summary>
    public string Placeholder { get; set; } = DefaultPlaceholder;

    /// <summary>Model and mode line painted below the card.</summary>
    public string ModelLine { get; set; } = string.Empty;

    /// <summary>Basic hints line painted below the model line.</summary>
    public string Hints { get; set; } = DefaultHints;

    /// <summary>Layout from the last paint.</summary>
    public WelcomeOverlayLayout LastLayout { get; private set; }

    /// <summary>True when the last paint produced a card.</summary>
    public bool Visible { get; private set; }

    /// <summary>Exact cells painted by the HARBOR wordmark on the last frame.</summary>
    public Rect LastLogoPaint { get; private set; }

    /// <summary>Exact cells painted by the model line on the last frame.</summary>
    public Rect LastModelPaint { get; private set; }

    /// <summary>Exact cells painted by the hints line on the last frame.</summary>
    public Rect LastHintsPaint { get; private set; }

    /// <summary>
    /// Computes the overlay layout for <paramref name="area"/>. Without a
    /// composer the card keeps its reference height; with one, the card grows
    /// (capped) to hold its wrapped prompt rows.
    /// </summary>
    public static WelcomeOverlayLayout ComputeLayout(Rect area, ComposerController? composer = null)
    {
        if (area.Width < 8 || area.Height < 6)
        {
            return new WelcomeOverlayLayout(area, default, default, default, default, default);
        }

        int cardWidth = Math.Clamp(Scale(area.Width, 42, ReferenceWidth), 12, area.Width);
        int logoWidth = Math.Clamp(Scale(area.Width, 30, ReferenceWidth), Math.Min(6, cardWidth), cardWidth);
        int logoHeight = area.Height < 16
            ? 1
            : Math.Clamp(Scale(area.Height, 4, ReferenceHeight), 1, 4);
        int cardX = area.X + ((area.Width - cardWidth) / 2);
        int logoX = area.X + ((area.Width - logoWidth) / 2);
        int logoY = area.Y + Scale(area.Height, 21, ReferenceHeight);
        int gap = Math.Max(1, Scale(area.Height, 1, ReferenceHeight));
        int cardY = logoY + logoHeight + gap;

        var cardProbe = new Rect(cardX, cardY, cardWidth, 3);
        Rect contentProbe = ComposerCardPainter.ContentInset(cardProbe);
        int promptRows = composer is null ? 1 : CountWrappedRows(composer.Buffer.AsSpan(), Math.Max(1, contentProbe.Width));
        int defaultCardHeight = Math.Clamp(Scale(area.Height, 5, ReferenceHeight), 3, 5);
        int cardHeight = Math.Clamp(Math.Max(defaultCardHeight, promptRows + 2), 3, 8);

        int modelY = cardY + cardHeight;
        int hintsY = modelY + 1;
        int overflow = (hintsY + 1) - area.Bottom;
        if (overflow > 0)
        {
            int shift = Math.Min(overflow, Math.Max(0, cardY - area.Y));
            logoY -= shift;
            cardY -= shift;
            modelY -= shift;
            hintsY -= shift;
        }

        var card = new Rect(cardX, cardY, cardWidth, cardHeight);
        int lineWidth = Math.Min(area.Width, Math.Max(cardWidth, 56));
        int lineX = area.X + ((area.Width - lineWidth) / 2);
        return new WelcomeOverlayLayout(
            area,
            new Rect(logoX, logoY, logoWidth, logoHeight),
            card,
            ComposerCardPainter.ContentInset(card),
            new Rect(lineX, modelY, lineWidth, 1),
            new Rect(lineX, hintsY, lineWidth, 1));
    }

    /// <summary>Paints logo, card and lines into <paramref name="buffer"/> over the scene.</summary>
    public void Paint(ScreenBuffer buffer, Rect area, ComposerController composer, bool focused = true)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(composer);
        Visible = false;
        LastLogoPaint = default;
        LastModelPaint = default;
        LastHintsPaint = default;
        LastLayout = ComputeLayout(area, composer);
        if (!LastLayout.IsValid)
        {
            return;
        }

        LastLogoPaint = PaintLogo(buffer, LastLayout.Logo);
        ComposerCardPainter.PaintSurface(buffer, LastLayout.Card, focused);
        ComposerCardPainter.PaintPrompt(buffer, LastLayout.PromptContent, composer, Placeholder, focused);
        LastModelPaint = ModelLine.Length > 0
            ? PaintCenteredLine(buffer, LastLayout.ModelLine, ModelLine, ModelStyle)
            : default;
        LastHintsPaint = Hints.Length > 0
            ? PaintCenteredLine(buffer, LastLayout.Hints, Hints, HintStyle)
            : default;

        Visible = true;
    }

    private static readonly string[] BigWordmarkRows =
    [
        "10010011001110011100011001110",
        "10010100101001010010100101001",
        "11110111101110011100100101110",
        "10010100101010010010100101010",
        "10010100101001011100011001001",
    ];

    private static Rect PaintLogo(ScreenBuffer buffer, Rect logo)
    {
        if (logo.Width <= 0 || logo.Height <= 0)
        {
            return default;
        }

        if (logo.Width < 29 || logo.Height < 3)
        {
            const string wordmark = "HARBOR";
            int y = logo.Y + (logo.Height / 2);
            int x = logo.X + Math.Max(0, (logo.Width - wordmark.Length) / 2);
            if (x < 0 || x + wordmark.Length > buffer.Cols || y < 0 || y >= buffer.Rows)
            {
                return default;
            }

            for (int i = 0; i < wordmark.Length; i++)
            {
                var style = new CellStyle(LogoStyle.Fg, ChatPalette.Bg, LogoStyle.Attrs);
                buffer.SetRune(x + i, y, new Rune(wordmark[i]), in style);
            }

            return new Rect(x, y, wordmark.Length, 1);
        }

        int rowCount = BigWordmarkRows.Length;
        int pixelCols = BigWordmarkRows[0].Length;
        int cellRows = (rowCount + 1) / 2;
        int startX = logo.X + Math.Max(0, (logo.Width - pixelCols) / 2);
        int startY = logo.Y + Math.Max(0, (logo.Height - cellRows) / 2);
        if (startX < 0 || startX + pixelCols > buffer.Cols || startY < 0 || startY + cellRows > buffer.Rows)
        {
            return default;
        }

        for (int cr = 0; cr < cellRows; cr++)
        {
            int topRow = cr * 2;
            int bottomRow = topRow + 1;
            for (int cc = 0; cc < pixelCols; cc++)
            {
                bool top = BigWordmarkRows[topRow][cc] == '1';
                bool bottom = bottomRow < rowCount && BigWordmarkRows[bottomRow][cc] == '1';
                if (!top && !bottom)
                {
                    continue;
                }

                char glyph = top && bottom ? '█' : top ? '▀' : '▄';
                var fg = top && cr == 0 ? ChatPalette.Warning : ChatPalette.Accent;
                var style = new CellStyle(fg, ChatPalette.Bg);
                buffer.SetRune(startX + cc, startY + cr, new Rune(glyph), in style);
            }
        }

        return new Rect(startX, startY, pixelCols, cellRows);
    }

    private static Rect PaintCenteredLine(ScreenBuffer buffer, Rect row, string text, in CellStyle template)
    {
        if (row.Width <= 0 || row.Height <= 0 || text.Length == 0)
        {
            return default;
        }

        ReadOnlySpan<char> span = text.AsSpan();
        int chars = ComposerCardPainter.FitDisplayCells(span, Math.Max(1, row.Width - 2));
        if (chars <= 0)
        {
            return default;
        }

        ReadOnlySpan<char> shown = span[..chars];
        int width = PromptBuffer.DisplayCells(shown);
        int pillWidth = width + 2;
        int startX = row.X + Math.Max(0, (row.Width - pillWidth) / 2);
        if (startX < 0 || startX + pillWidth > buffer.Cols || row.Y < 0 || row.Y >= buffer.Rows)
        {
            return default;
        }

        var backdrop = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg));
        buffer.Fill(new Rect(startX, row.Y, pillWidth, 1), backdrop);
        var style = new CellStyle(template.Fg, ChatPalette.Bg, template.Attrs);
        int x = startX + 1;
        while (!shown.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(shown, out var rune, out int size) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                size = 1;
            }

            int w = UnicodeWidth.Width(rune);
            if (x + w > startX + 1 + width)
            {
                break;
            }

            buffer.SetRune(x, row.Y, rune, in style);
            x += w;
            shown = shown[size..];
        }

        return new Rect(startX, row.Y, pillWidth, 1);
    }

    private static int Scale(int value, int part, int whole) => (value * part + (whole / 2)) / whole;

    private static int CountWrappedRows(ReadOnlySpan<char> text, int width)
    {
        if (text.IsEmpty || width <= 0)
        {
            return 1;
        }

        int rows = 0;
        int lineStart = 0;
        while (true)
        {
            int nl = text[lineStart..].IndexOf('\n');
            int lineEnd = nl < 0 ? text.Length : lineStart + nl;
            int segStart = lineStart;
            while (true)
            {
                int pos = segStart;
                int cells = 0;
                while (pos < lineEnd)
                {
                    var rest = text[pos..lineEnd];
                    if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
                    {
                        rune = Rune.ReplacementChar;
                        size = 1;
                    }

                    int w = UnicodeWidth.Width(rune);
                    if (cells + w > width && pos > segStart)
                    {
                        break;
                    }

                    cells += w;
                    pos += size;
                }

                rows++;
                if (pos >= lineEnd)
                {
                    break;
                }

                segStart = pos;
            }

            if (nl < 0)
            {
                break;
            }

            lineStart = lineEnd + 1;
        }

        return Math.Max(1, rows);
    }
}

