using System.Text;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Generic one-to-two-line speech bubble primitive. It owns wrapped lines,
/// paint geometry and inline accent coloring; callers supply the text, so
/// this widget stays free of application vocabulary.
/// </summary>
public sealed class SpeechBubble
{
    /// <summary>Maximum text rows a bubble may display.</summary>
    public const int MaxLines = 2;

    /// <summary>Minimum bubble width including the frame.</summary>
    public const int MinWidth = 12;

    private static readonly PackedColor CardSurface = PackedColor.Rgb(0x0B, 0x10, 0x18);
    private static readonly PackedColor BevelWarm = PackedColor.Rgb(0x8A, 0x4B, 0x12);
    private static readonly PackedColor BevelCool = PackedColor.Rgb(0x15, 0x5A, 0x6E);
    private static readonly PackedColor TextBright = PackedColor.Rgb(0xF8, 0xFA, 0xFC);
    private static readonly PackedColor AccentGold = PackedColor.Rgb(0xFB, 0xBF, 0x24);
    private static readonly PackedColor AccentCoral = PackedColor.Rgb(0xFB, 0x71, 0x85);
    private static readonly PackedColor AccentCyan = PackedColor.Rgb(0x38, 0xBD, 0xF8);

    private static readonly string[] CommandTokens =
    [
        "bash", "sh", "zsh", "shell", "rm", "rg", "git", "grep", "ls", "cat",
        "sed", "awk", "make", "npm", "dotnet", "go", "curl", "wget", "python",
        "python3", "cargo", "node", "docker", "kubectl", "ssh", "chmod", "mv",
        "cp", "find", "pwd", "cd", "echo",
    ];

    private string[] _lines = Array.Empty<string>();

    /// <summary>Wrapped lines currently displayed; empty when hidden.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>True while the bubble has text to paint.</summary>
    public bool IsVisible => _lines.Length > 0;

    /// <summary>Rectangle painted by the last <see cref="Paint"/> call.</summary>
    public Rect LastRect { get; private set; }

    /// <summary>Sets bubble text wrapped into at most two lines.</summary>
    public void Set(string text, int maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text) || maxWidth <= 2)
        {
            _lines = Array.Empty<string>();
            return;
        }

        string[] wrapped = PanelChrome.WrapOverlayText(text, Math.Max(1, maxWidth - 2));
        if (wrapped.Length == 0)
        {
            _lines = Array.Empty<string>();
            return;
        }

        if (wrapped.Length <= MaxLines)
        {
            _lines = wrapped;
            return;
        }

        _lines = [wrapped[0], wrapped[1]];
    }

    /// <summary>Hides the bubble.</summary>
    public void Clear() => _lines = Array.Empty<string>();

    /// <summary>Returns the box size needed for <paramref name="text"/> within <paramref name="maxWidth"/>.</summary>
    public static Rect Measure(string text, int maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text) || maxWidth < 4)
        {
            return default;
        }

        int inner = Math.Max(1, maxWidth - 2);
        string[] wrapped = PanelChrome.WrapOverlayText(text, inner);
        int lines = Math.Min(MaxLines, Math.Max(1, wrapped.Length));
        int boxWidth = Math.Max(4, maxWidth);
        return new Rect(0, 0, boxWidth, lines + 2);
    }

    /// <summary>
    /// Paints the dark tooltip card inside <paramref name="rect"/>. The card
    /// keeps the full supplied rect so its geometry does not bounce with the
    /// wrapped text length; the rect clips through the grid bounds.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        LastRect = default;
        if (_lines.Length == 0 || rect.Width < 4 || rect.Height < 3)
        {
            return;
        }

        Rect box = rect;
        LastRect = box;
        buffer.Fill(box, Cell.From(new Rune(' '), new CellStyle(bg: CardSurface)));
        PaintFrame(buffer, box);

        int textX = box.X + 1;
        int textWidth = Math.Max(1, box.Width - 2);
        PackedColor textColor = ResolveTextColor(CardSurface);
        var baseStyle = new CellStyle(textColor, CardSurface, StyleAttr.Bold);
        var goldStyle = new CellStyle(AccentGold, CardSurface, StyleAttr.Bold);
        var coralStyle = new CellStyle(AccentCoral, CardSurface, StyleAttr.Bold);
        var cyanStyle = new CellStyle(AccentCyan, CardSurface, StyleAttr.Bold);
        for (int i = 0; i < _lines.Length && i + 1 < box.Height - 1; i++)
        {
            int y = box.Y + 1 + i;
            if (y < 0 || y >= buffer.Rows || textX < 0 || textX >= buffer.Cols)
            {
                continue;
            }

            PaintStyledLine(
                buffer,
                textX,
                y,
                _lines[i].AsSpan(),
                textWidth,
                in baseStyle,
                in goldStyle,
                in coralStyle,
                in cyanStyle);
        }
    }

    private static void PaintFrame(ScreenBuffer buffer, Rect box)
    {
        if (box.Width < 2 || box.Height < 2)
        {
            return;
        }

        int x1 = box.X;
        int y1 = box.Y;
        int x2 = box.Right - 1;
        int y2 = box.Bottom - 1;
        PaintGlyph(buffer, x1, y1, '╭', BevelWarm);
        PaintGlyph(buffer, x2, y1, '╮', BevelWarm);
        PaintGlyph(buffer, x1, y2, '╰', BevelCool);
        PaintGlyph(buffer, x2, y2, '╯', BevelCool);
        for (int x = x1 + 1; x < x2; x++)
        {
            PaintGlyph(buffer, x, y1, '─', BevelWarm);
            PaintGlyph(buffer, x, y2, '─', BevelCool);
        }

        for (int y = y1 + 1; y < y2; y++)
        {
            PaintGlyph(buffer, x1, y, '│', BevelWarm);
            PaintGlyph(buffer, x2, y, '│', BevelCool);
        }
    }

    private static void PaintGlyph(ScreenBuffer buffer, int x, int y, char glyph, PackedColor foreground)
    {
        if (x < 0 || x >= buffer.Cols || y < 0 || y >= buffer.Rows)
        {
            return;
        }

        var style = new CellStyle(foreground, CardSurface);
        buffer.SetRune(x, y, new Rune(glyph), in style);
    }

    private enum AccentKind : byte
    {
        Default,
        Gold,
        Coral,
        Cyan,
    }

    private static void PaintStyledLine(
        ScreenBuffer buffer,
        int x,
        int y,
        ReadOnlySpan<char> line,
        int maxCells,
        in CellStyle baseStyle,
        in CellStyle goldStyle,
        in CellStyle coralStyle,
        in CellStyle cyanStyle)
    {
        int col = x;
        int remaining = maxCells;
        int index = 0;
        while (index < line.Length && remaining > 0)
        {
            int start = index;
            int end;
            AccentKind kind;
            char first = line[start];
            if (first == '`')
            {
                int close = line[(start + 1)..].IndexOf('`');
                end = close >= 0 ? start + 1 + close + 1 : line.Length;
                kind = AccentKind.Coral;
            }
            else if (first is >= '0' and <= '9')
            {
                int j = start;
                while (j < line.Length && line[j] is >= '0' and <= '9')
                {
                    j++;
                }

                if (j < line.Length && line[j] == '%')
                {
                    end = j + 1;
                    kind = AccentKind.Gold;
                }
                else if (j < line.Length && line[j] == ' ')
                {
                    int k = j + 1;
                    while (k < line.Length && char.IsLetter(line[k]))
                    {
                        k++;
                    }

                    if (k > j + 1)
                    {
                        end = k;
                        kind = AccentKind.Cyan;
                    }
                    else
                    {
                        end = j;
                        kind = AccentKind.Default;
                    }
                }
                else
                {
                    end = j;
                    kind = AccentKind.Default;
                }
            }
            else if (char.IsLetter(first))
            {
                int j = start;
                while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] is '_' or '-'))
                {
                    j++;
                }

                end = j;
                kind = IsCommandToken(line[start..end]) ? AccentKind.Coral : AccentKind.Default;
            }
            else
            {
                end = Rune.DecodeFromUtf16(line[start..], out _, out int consumed)
                    == System.Buffers.OperationStatus.Done && consumed > 0
                    ? start + consumed
                    : start + 1;
                kind = AccentKind.Default;
            }

            if (end <= start)
            {
                end = start + 1;
            }

            CellStyle style = kind switch
            {
                AccentKind.Gold => goldStyle,
                AccentKind.Coral => coralStyle,
                AccentKind.Cyan => cyanStyle,
                _ => baseStyle,
            };

            int cursor = start;
            while (cursor < end && remaining > 0)
            {
                int consumed = 1;
                Rune rune = Rune.ReplacementChar;
                if (Rune.DecodeFromUtf16(line[cursor..end], out Rune decoded, out int decodedConsumed)
                    == System.Buffers.OperationStatus.Done)
                {
                    rune = decoded;
                    consumed = decodedConsumed;
                }

                cursor += consumed;
                int width = UnicodeWidth.Width(rune);
                if (width <= 0)
                {
                    continue;
                }

                if (width > remaining)
                {
                    remaining = 0;
                    break;
                }

                if (!buffer.SetRune(col, y, rune, in style))
                {
                    remaining = 0;
                    break;
                }

                col += width;
                remaining -= width;
            }

            index = end;
        }
    }

    private static bool IsCommandToken(ReadOnlySpan<char> word)
    {
        for (int i = 0; i < CommandTokens.Length; i++)
        {
            if (word.Equals(CommandTokens[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static PackedColor ResolveTextColor(PackedColor background)
    {
        if (!background.IsDefault && background.IsRgb)
        {
            (byte r, byte g, byte b) = background.RgbChannels;
            float luminance = ((0.2126f * r) + (0.7152f * g) + (0.0722f * b)) / 255f;
            if (luminance >= 0.5f)
            {
                return CardSurface;
            }
        }

        return TextBright;
    }
}
