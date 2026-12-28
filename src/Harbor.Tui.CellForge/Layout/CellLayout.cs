using System.Text;

namespace Harbor.Tui.CellForge.Layout;

/// <summary>One committed text run on a layout-local row.</summary>
public readonly record struct CellTextSpan(int X, int Y, string Text, CellStyle Style, int StyleRole);

/// <summary>A filled rune rectangle (separator, rail, rule) in layout-local cells.</summary>
public readonly record struct CellRail(int X, int Y, int Width, int Height, Rune Rune, CellStyle Style, int StyleRole);

/// <summary>A direct background fill drawn beneath spans and rails in layout-local cells.</summary>
public readonly record struct CellFill(int X, int Y, int Width, int Height, Rune Rune, CellStyle Style, int StyleRole);

/// <summary>One semantic hit target in layout-local coordinates.</summary>
public readonly record struct CellHitRegion<TAction>(Rect Bounds, TAction Action)
    where TAction : struct;

/// <summary>Optional paint-time style override keyed by a span/rail style role.</summary>
public interface ICellStyleResolver
{
    CellStyle Resolve(int styleRole, in CellStyle style);
}

internal enum CellPaintOpKind : byte
{
    Span = 0,
    Rail = 1,
    Custom = 2,
}

internal readonly record struct CellPaintOp(CellPaintOpKind Kind, int Index);

/// <summary>
/// Immutable, width-tuned layout of one cell component: text spans, rails,
/// hit regions and custom paint hooks. Geometry is the single source for
/// height, painting and hit testing; styles may be rebound per-paint through
/// an <see cref="ICellStyleResolver" /> for time-driven accents.
/// </summary>
public sealed class CellLayout<TAction>
    where TAction : struct
{
    private readonly CellTextSpan[] _spans;
    private readonly CellRail[] _rails;
    private readonly CellFill[] _fills;
    private readonly CellHitRegion<TAction>[] _hits;
    private readonly CellPaintOp[] _ops;
    private readonly Action<CellCanvas>[]? _customs;
    private CellCanvas? _canvas;

    internal CellLayout(
        int width,
        int height,
        CellTextSpan[] spans,
        CellRail[] rails,
        CellFill[] fills,
        CellHitRegion<TAction>[] hits,
        CellPaintOp[] ops,
        Action<CellCanvas>[]? customs)
    {
        Width = width;
        Height = height;
        _spans = spans;
        _rails = rails;
        _fills = fills;
        _hits = hits;
        _ops = ops;
        _customs = customs;
    }

    public int Width { get; }

    public int Height { get; }

    public IReadOnlyList<CellTextSpan> Spans => _spans;

    public IReadOnlyList<CellRail> Rails => _rails;

    public IReadOnlyList<CellFill> Fills => _fills;

    public IReadOnlyList<CellHitRegion<TAction>> HitRegions => _hits;

    /// <summary>Paints the layout into <paramref name="target" /> (origin and clip).</summary>
    public void Paint(ScreenBuffer buffer, Rect target, ICellStyleResolver? resolver = null) =>
        Paint(buffer, target, 0, resolver);

    /// <summary>
    /// Paints the layout into <paramref name="target" /> starting at layout row
    /// <paramref name="skipRows" /> (viewport scrolling in one cached layout).
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect target, int skipRows, ICellStyleResolver? resolver = null)
    {
        if (target.Width <= 0 || target.Height <= 0)
        {
            return;
        }

        var targetLocal = new Rect(0, 0, target.Width, target.Height);
        for (int i = 0; i < _fills.Length; i++)
        {
            CellFill fill = _fills[i];
            if (fill.Width <= 0 || fill.Height <= 0)
            {
                continue;
            }

            Rect local = new Rect(fill.X, fill.Y - skipRows, fill.Width, fill.Height).Intersect(targetLocal);
            if (local.Width <= 0 || local.Height <= 0)
            {
                continue;
            }

            CellStyle fillStyle = fill.Style;
            if (resolver is not null)
            {
                fillStyle = resolver.Resolve(fill.StyleRole, in fillStyle);
            }

            buffer.Fill(
                new Rect(target.X + local.X, target.Y + local.Y, local.Width, local.Height),
                Cell.From(fill.Rune, fillStyle));
        }

        CellCanvas? canvas = null;
        for (int i = 0; i < _ops.Length; i++)
        {
            CellPaintOp op = _ops[i];
            switch (op.Kind)
            {
                case CellPaintOpKind.Span:
                    PaintSpan(_spans[op.Index], buffer, target, skipRows, resolver);
                    break;
                case CellPaintOpKind.Rail:
                    PaintRail(_rails[op.Index], buffer, target, skipRows, resolver);
                    break;
                case CellPaintOpKind.Custom:
                    if (_customs is not null)
                    {
                        if (canvas is null)
                        {
                            _canvas ??= new CellCanvas();
                            canvas = _canvas;
                        }

                        canvas.SetTarget(buffer, target, skipRows);
                        _customs[op.Index](canvas);
                    }

                    break;
            }
        }
    }

    private static void PaintSpan(
        CellTextSpan span,
        ScreenBuffer buffer,
        Rect target,
        int skipRows,
        ICellStyleResolver? resolver)
    {
        int row = span.Y - skipRows;
        if ((uint)row >= (uint)target.Height || span.X >= target.Width)
        {
            return;
        }

        ReadOnlySpan<char> text = span.Text.AsSpan();
        int maxWidth = target.Width - span.X;
        if (text.Length > maxWidth)
        {
            text = text[..maxWidth];
        }

        if (text.IsEmpty)
        {
            return;
        }

        CellStyle style = span.Style;
        if (resolver is not null)
        {
            style = resolver.Resolve(span.StyleRole, in style);
        }

        buffer.SetText(target.X + span.X, target.Y + row, text, style);
    }

    private static void PaintRail(
        CellRail rail,
        ScreenBuffer buffer,
        Rect target,
        int skipRows,
        ICellStyleResolver? resolver)
    {
        CellStyle style = rail.Style;
        if (resolver is not null)
        {
            style = resolver.Resolve(rail.StyleRole, in style);
        }

        for (int y = 0; y < rail.Height; y++)
        {
            int row = rail.Y + y - skipRows;
            if ((uint)row >= (uint)target.Height)
            {
                continue;
            }

            for (int x = 0; x < rail.Width; x++)
            {
                int col = rail.X + x;
                if (col < 0 || col >= target.Width)
                {
                    continue;
                }

                buffer.SetRune(target.X + col, target.Y + row, rail.Rune, in style);
            }
        }
    }

    /// <summary>Layout-local hit test over the region table.</summary>
    public bool TryHit(int x, int y, out TAction action)
    {
        for (int i = 0; i < _hits.Length; i++)
        {
            CellHitRegion<TAction> hit = _hits[i];
            if (hit.Bounds.Contains(x, y))
            {
                action = hit.Action;
                return true;
            }
        }

        action = default;
        return false;
    }
}
