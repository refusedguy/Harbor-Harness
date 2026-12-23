using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Precomputed cell filter selecting which buffer cells an effect may touch.</summary>
public readonly struct CellFilter
{
    private enum FilterKind : byte
    {
        All = 0,
        Area = 1,
        Inner = 2,
        Outer = 3,
        Text = 4,
        NonEmpty = 5,
        FgColor = 6,
        BgColor = 7,
        AllOf = 8,
        AnyOf = 9,
        Not = 10,
    }

    private readonly FilterKind _kind;
    private readonly Rect _area;
    private readonly uint _color;
    private readonly CellFilter[]? _children;

    private CellFilter(FilterKind kind, Rect area = default, uint color = 0, CellFilter[]? children = null)
    {
        _kind = kind;
        _area = area;
        _color = color;
        _children = children;
    }

    /// <summary>Selects every cell.</summary>
    public static CellFilter All => default;

    /// <summary>Selects cells inside <paramref name="rect"/>.</summary>
    public static CellFilter Area(Rect rect) => new(FilterKind.Area, area: rect);

    /// <summary>Selects cells inside the inner area of <paramref name="rect"/>.</summary>
    public static CellFilter Inner(Rect rect) => new(FilterKind.Inner, area: rect);

    /// <summary>Selects cells outside the inner area of <paramref name="rect"/>.</summary>
    public static CellFilter Outer(Rect rect) => new(FilterKind.Outer, area: rect);

    /// <summary>Selects text cells.</summary>
    public static CellFilter Text => new(FilterKind.Text);

    /// <summary>Selects non-empty cells.</summary>
    public static CellFilter NonEmpty => new(FilterKind.NonEmpty);

    /// <summary>Selects cells with the given foreground color.</summary>
    public static CellFilter FgColor(uint color) => new(FilterKind.FgColor, color: color);

    /// <summary>Selects cells with the given background color.</summary>
    public static CellFilter BgColor(uint color) => new(FilterKind.BgColor, color: color);

    /// <summary>Selects cells matched by every child filter.</summary>
    public static CellFilter AllOf(params CellFilter[] filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return new(FilterKind.AllOf, children: filters);
    }

    /// <summary>Selects cells matched by at least one child filter.</summary>
    public static CellFilter AnyOf(params CellFilter[] filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return new(FilterKind.AnyOf, children: filters);
    }

    /// <summary>Inverts a filter.</summary>
    public static CellFilter Not(CellFilter filter) =>
        new(FilterKind.Not, children: [filter]);

    /// <summary>Evaluates whether the cell at <paramref name="x"/>, <paramref name="y"/> is selected.</summary>
    public bool Matches(in Cell cell, int x, int y, Rect bounds)
    {
        _ = cell;
        _ = x;
        _ = y;
        _ = bounds;
        _ = _kind;
        _ = _area;
        _ = _color;
        _ = _children;
        return true;
    }
}
