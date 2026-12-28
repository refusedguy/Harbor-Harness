using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Shell;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Stateful, allocation-light painter and hit-tester for the W16 shell
///     chrome (expanded sidebar, icon rail, top strip/header). Layouts, spans,
///     rails and hit regions live in <see cref="ShellSidebarComponent" /> and
///     are cached per snapshot/theme/geometry; paint and hit-testing read the
///     same cached layout so steady frames allocate nothing.
/// </summary>
public sealed class ShellSidebarLayout
{
    private readonly ShellSidebarComponent _expanded = new();
    private readonly ShellSidebarComponent _rail = new();
    private readonly ShellSidebarComponent _header = new();

    internal int LayoutBuildsForTests =>
        _expanded.LayoutBuilds + _rail.LayoutBuilds + _header.LayoutBuilds;

    /// <summary>Paints the expanded sidebar, activity rail, header or context sidebar.</summary>
    public void Paint(
        ScreenBuffer buffer,
        Rect rect,
        ShellSidebarDisplayMode mode,
        ShellSidebarState state,
        ShellHeaderState header,
        ShellChromeConfig config)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(config);
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        HarborTheme theme = TerminalColorPalette.Current;
        switch (mode)
        {
            case ShellSidebarDisplayMode.Expanded:
            {
                var props = new ShellSidebarProps(
                    ShellSidebarDisplayMode.Expanded,
                    state,
                    ShellHeaderState.Empty,
                    config.ShowHints,
                    config.Side,
                    rect.Height,
                    theme);
                _expanded.Layout(in props, rect.Width).Paint(buffer, rect);
                break;
            }
            case ShellSidebarDisplayMode.Rail:
            {
                var props = new ShellSidebarProps(
                    ShellSidebarDisplayMode.Rail,
                    state,
                    ShellHeaderState.Empty,
                    false,
                    config.Side,
                    rect.Height,
                    theme);
                _rail.Layout(in props, rect.Width).Paint(buffer, rect);
                break;
            }
            case ShellSidebarDisplayMode.Header:
            {
                var props = new ShellSidebarProps(
                    ShellSidebarDisplayMode.Header,
                    ShellSidebarState.Empty,
                    header,
                    false,
                    SidebarSide.Left,
                    rect.Height,
                    theme);
                _header.Layout(in props, rect.Width).Paint(buffer, rect);
                break;
            }
            default:
                SideBarView.Paint(buffer, rect, SideBarState.Empty);
                break;
        }
    }

    /// <summary>Hit-tests a cell in the expanded sidebar or rail using the cached layout.</summary>
    public ShellSidebarHit HitTest(
        Rect rect,
        ShellSidebarDisplayMode mode,
        ShellSidebarState state,
        int col,
        int row,
        bool showHints = true,
        SidebarSide side = SidebarSide.Left)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(col, row))
        {
            return default;
        }

        HarborTheme theme = TerminalColorPalette.Current;
        if (mode == ShellSidebarDisplayMode.Rail)
        {
            if (rect.Width < 2)
            {
                return default;
            }

            var props = new ShellSidebarProps(
                ShellSidebarDisplayMode.Rail,
                state,
                ShellHeaderState.Empty,
                false,
                side,
                rect.Height,
                theme);
            CellLayout<ShellSidebarHit> layout = _rail.Layout(in props, rect.Width);
            return layout.TryHit(col - rect.X, row - rect.Y, out ShellSidebarHit hit) ? hit : default;
        }

        if (mode != ShellSidebarDisplayMode.Expanded)
        {
            return default;
        }

        var expandedProps = new ShellSidebarProps(
            ShellSidebarDisplayMode.Expanded,
            state,
            ShellHeaderState.Empty,
            showHints,
            side,
            rect.Height,
            theme);
        CellLayout<ShellSidebarHit> expanded = _expanded.Layout(in expandedProps, rect.Width);
        return expanded.TryHit(col - rect.X, row - rect.Y, out ShellSidebarHit expandedHit)
            ? expandedHit
            : default;
    }

    /// <summary>Hit-tests the top strip/header using the cached layout.</summary>
    public ShellSidebarHit HitTestHeader(Rect rect, ShellHeaderState state, int col, int row)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(col, row))
        {
            return default;
        }

        var props = new ShellSidebarProps(
            ShellSidebarDisplayMode.Header,
            ShellSidebarState.Empty,
            state,
            false,
            SidebarSide.Left,
            rect.Height,
            TerminalColorPalette.Current);
        CellLayout<ShellSidebarHit> layout = _header.Layout(in props, rect.Width);
        return layout.TryHit(col - rect.X, row - rect.Y, out ShellSidebarHit hit) ? hit : default;
    }
}
