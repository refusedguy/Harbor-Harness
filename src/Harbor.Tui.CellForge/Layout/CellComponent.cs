namespace Harbor.Tui.CellForge.Layout;

/// <summary>Pure props-to-layout component contract: <see cref="Build" /> never mutates state.</summary>
public interface ICellComponent<TProps, TAction>
    where TProps : struct
    where TAction : struct
{
    CellLayout<TAction> Build(in TProps props, int width);
}

/// <summary>
/// Base component with a last-layout cache keyed by props value equality and
/// width. Callers use <see cref="Layout" /> for paint/measure/hit consistency;
/// <see cref="Build" /> stays the pure layout function.
/// </summary>
public abstract class CellComponent<TProps, TAction> : ICellComponent<TProps, TAction>
    where TProps : struct
    where TAction : struct
{
    private TProps _cachedProps;
    private int _cachedWidth = -1;
    private CellLayout<TAction>? _cachedLayout;

    public abstract CellLayout<TAction> Build(in TProps props, int width);

    /// <summary>Builds once per (props, width) pair; repeated frames reuse the layout.</summary>
    public CellLayout<TAction> Layout(in TProps props, int width)
    {
        if (_cachedLayout is not null
            && _cachedWidth == width
            && EqualityComparer<TProps>.Default.Equals(_cachedProps, props))
        {
            return _cachedLayout;
        }

        CellLayout<TAction> layout = Build(in props, width);
        _cachedProps = props;
        _cachedWidth = width;
        _cachedLayout = layout;
        LayoutBuilds++;
        return layout;
    }

    public int MeasureHeight(in TProps props, int width) => Layout(in props, width).Height;

    internal int LayoutBuilds { get; private set; }
}
