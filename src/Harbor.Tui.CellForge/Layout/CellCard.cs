using System.Text;
using Harbor.Abstractions.Extensions;

namespace Harbor.Tui.CellForge.Layout;

/// <summary>One button in a hint row: key cap, label and semantic action.</summary>
public readonly record struct CellButton<TAction>(string Key, string Label, TAction Action)
    where TAction : struct;

/// <summary>Layout-local paint surface handed to <see cref="CellCard{TAction}.Custom" />.</summary>
public sealed class CellCanvas
{
    private ScreenBuffer? _buffer;
    private Rect _target;
    private int _skipRows;

    internal void SetTarget(ScreenBuffer buffer, Rect target, int skipRows)
    {
        _buffer = buffer;
        _target = target;
        _skipRows = skipRows;
    }

    public void SetText(int x, int y, string text, in CellStyle style)
    {
        if (_buffer is null)
        {
            return;
        }

        int viewY = y - _skipRows;
        if (x < 0 || viewY < 0 || x >= _target.Width || viewY >= _target.Height)
        {
            return;
        }

        int screenX = _target.X + x;
        int screenY = _target.Y + viewY;
        if ((uint)screenY >= (uint)_buffer.Rows || (uint)screenX >= (uint)_buffer.Cols)
        {
            return;
        }

        int maxWidth = Math.Min(_target.Width - x, _buffer.Cols - screenX);
        if (maxWidth <= 0)
        {
            return;
        }

        ReadOnlySpan<char> slice = text.AsSpan();
        if (slice.Length > maxWidth)
        {
            slice = slice[..maxWidth];
        }

        if (!slice.IsEmpty)
        {
            _buffer.SetText(screenX, screenY, slice, style);
        }
    }

    public void SetRune(int x, int y, Rune rune, in CellStyle style)
    {
        if (_buffer is null)
        {
            return;
        }

        int viewY = y - _skipRows;
        if (x < 0 || viewY < 0 || x >= _target.Width || viewY >= _target.Height)
        {
            return;
        }

        int screenX = _target.X + x;
        int screenY = _target.Y + viewY;
        if ((uint)screenX < (uint)_buffer.Cols && (uint)screenY < (uint)_buffer.Rows)
        {
            _buffer.SetRune(screenX, screenY, rune, in style);
        }
    }

    public void Fill(int x, int y, int width, int height, in CellStyle style)
    {
        if (_buffer is null || width <= 0 || height <= 0)
        {
            return;
        }

        var rect = new Rect(_target.X + x, _target.Y + y - _skipRows, width, height)
            .Intersect(_target)
            .Intersect(new Rect(0, 0, _buffer.Cols, _buffer.Rows));
        if (rect.Width > 0 && rect.Height > 0)
        {
            _buffer.Fill(rect, Cell.From(new Rune(' '), style));
        }
    }
}

/// <summary>
/// Small vertical card builder over <see cref="CellLayout{TAction}" />. Builds
/// once per props/width; text/rows/hit regions are committed into the layout
/// instead of being recomputed in paint and hit-test code.
/// </summary>
public sealed class CellCard<TAction>
    where TAction : struct
{
    private readonly List<CellTextSpan> _spans = [];
    private readonly List<CellRail> _rails = [];
    private readonly List<CellFill> _fills = [];
    private readonly List<CellHitRegion<TAction>> _hits = [];
    private readonly List<CellPaintOp> _ops = [];
    private List<Action<CellCanvas>>? _customs;
    private readonly int _width;
    private int _row;

    public CellCard(int width)
    {
        _width = Math.Max(1, width);
    }

    public int Width => _width;

    public int Height => _row;

    private void AddSpan(CellTextSpan span)
    {
        _ops.Add(new CellPaintOp(CellPaintOpKind.Span, _spans.Count));
        _spans.Add(span);
    }

    private void AddRail(CellRail rail)
    {
        _ops.Add(new CellPaintOp(CellPaintOpKind.Rail, _rails.Count));
        _rails.Add(rail);
    }

    /// <summary>Adds one line at the current row and advances it.</summary>
    public CellCard<TAction> Text(
        string text,
        CellStyle style,
        int x = 0,
        int styleRole = 0,
        bool truncate = true,
        bool advance = true)
    {
        string line = truncate
            ? StringTruncation.Truncate(text, Math.Max(0, _width - x), string.Empty)
            : text;
        AddSpan(new CellTextSpan(x, _row, line, style, styleRole));
        if (advance)
        {
            _row++;
        }

        return this;
    }

    /// <summary>Adds one line at an explicit row (multi-column layouts) and raises the card height.</summary>
    public CellCard<TAction> TextAt(
        string text,
        CellStyle style,
        int x,
        int y,
        int styleRole = 0,
        bool truncate = true)
    {
        string line = truncate
            ? StringTruncation.Truncate(text, Math.Max(0, _width - x), string.Empty)
            : text;
        AddSpan(new CellTextSpan(x, y, line, style, styleRole));
        if (y >= _row)
        {
            _row = y + 1;
        }

        return this;
    }

    /// <summary>Word-wraps text at <paramref name="wrapWidth" />, one row per line.</summary>
    public CellCard<TAction> Wrapped(
        string text,
        int wrapWidth,
        CellStyle style,
        int x = 0,
        int styleRole = 0)
    {
        if (string.IsNullOrEmpty(text))
        {
            return this;
        }

        var lines = new List<string>(1);
        TextWrap.WrapTo(text, Math.Max(4, wrapWidth), lines);
        for (int i = 0; i < lines.Count; i++)
        {
            AddSpan(new CellTextSpan(x, _row, lines[i], style, styleRole));
            _row++;
        }

        return this;
    }

    /// <summary>
    /// Renders <c>[key] label</c> button hints joined by <paramref name="separator" />,
    /// registering one hit region per button up to the next button's marker.
    /// </summary>
    public CellCard<TAction> ButtonRow(
        CellButton<TAction>[] buttons,
        CellStyle style,
        int x = 0,
        string separator = "   ",
        int styleRole = 0)
    {
        if (buttons.Length == 0)
        {
            return this;
        }

        var parts = new string[buttons.Length];
        var starts = new int[buttons.Length];
        int offset = 0;
        for (int i = 0; i < buttons.Length; i++)
        {
            parts[i] = "[" + buttons[i].Key + "] " + buttons[i].Label;
            starts[i] = offset;
            offset += parts[i].Length;
            if (i + 1 < buttons.Length)
            {
                offset += separator.Length;
            }
        }

        string line = string.Join(separator, parts);
        AddSpan(new CellTextSpan(
            x,
            _row,
            StringTruncation.Truncate(line, Math.Max(0, _width - x), string.Empty),
            style,
            styleRole));

        for (int i = 0; i < buttons.Length; i++)
        {
            int start = Math.Min(_width, x + starts[i]);
            int end = i + 1 < buttons.Length
                ? Math.Min(_width, x + starts[i + 1])
                : Math.Min(_width, x + line.Length);
            if (end > start)
            {
                _hits.Add(new CellHitRegion<TAction>(new Rect(start, _row, end - start, 1), buttons[i].Action));
            }
        }

        _row++;
        return this;
    }

    /// <summary>Adds a label + value line with an optional trailing cursor and no wrapping.</summary>
    public CellCard<TAction> Input(
        string label,
        string value,
        CellStyle style,
        int x = 0,
        bool cursor = true,
        int styleRole = 0)
    {
        string text = label + value + (cursor ? "_" : string.Empty);
        return Text(text, style, x, styleRole, truncate: true);
    }

    /// <summary>Adds a horizontal rule row.</summary>
    public CellCard<TAction> Separator(
        CellStyle style,
        Rune? rune = null,
        int x = 0,
        int length = -1,
        int styleRole = 0)
    {
        int len = length > 0 ? Math.Min(length, _width - x) : _width - x;
        if (len > 0)
        {
            AddRail(new CellRail(x, _row, len, 1, rune ?? new Rune('─'), style, styleRole));
        }

        _row++;
        return this;
    }

    /// <summary>Advances the cursor to at least <paramref name="row" /> (bottom-anchored rows).</summary>
    public CellCard<TAction> PadTo(int row)
    {
        if (row > _row)
        {
            _row = row;
        }

        return this;
    }

    /// <summary>Adds a vertical rail starting at <paramref name="y" />.</summary>
    public CellCard<TAction> Rail(
        Rune rune,
        CellStyle style,
        int height,
        int x,
        int y = 0,
        int styleRole = 0)
    {
        if (height > 0 && x >= 0 && x < _width)
        {
            AddRail(new CellRail(x, y, 1, height, rune, style, styleRole));
        }

        return this;
    }

    /// <summary>Adds a direct fill rectangle drawn beneath spans and rails.</summary>
    public CellCard<TAction> Fill(
        int x,
        int y,
        int width,
        int height,
        Rune rune,
        CellStyle style,
        int styleRole = 0)
    {
        if (width > 0 && height > 0)
        {
            _fills.Add(new CellFill(x, y, width, height, rune, style, styleRole));
        }

        return this;
    }

    /// <summary>Registers a semantic hit region in layout-local coordinates.</summary>
    public CellCard<TAction> Hit(int x, int y, int width, int height, TAction action)
    {
        if (width > 0 && height > 0)
        {
            _hits.Add(new CellHitRegion<TAction>(new Rect(x, y, width, height), action));
        }

        return this;
    }

    /// <summary>Escape hatch for custom paint (markdown, tables, images, mascot).</summary>
    public CellCard<TAction> Custom(Action<CellCanvas> paint, int rows = 1)
    {
        _customs ??= [];
        _ops.Add(new CellPaintOp(CellPaintOpKind.Custom, _customs.Count));
        _customs.Add(paint);
        _row += Math.Max(0, rows);
        return this;
    }

    public CellLayout<TAction> Build(int? height = null) =>
        new(
            _width,
            height ?? _row,
            _spans.ToArray(),
            _rails.ToArray(),
            _fills.ToArray(),
            _hits.ToArray(),
            _ops.ToArray(),
            _customs?.ToArray());
}
