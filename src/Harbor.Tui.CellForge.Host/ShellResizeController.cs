using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Rect = Harbor.Ui.Framework.Rendering.Rect;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns sidebar, context sidebar and panel dock border-resize gestures:
///     hit-testing, drag preview widths, clamping, release persistence and
///     border double-click toggles. <see cref="ReplClickRouter" /> only routes
///     mouse events here.
/// </summary>
internal sealed class ShellResizeController(CellForgeReplRunner host)
{
    private bool _sidebarResizing;
    private bool _sidebarResizeRight;
    private bool _sidebarResizeShell;
    private bool _sidebarResizeContext;
    private int _sidebarResizeStartCol;
    private int _sidebarResizeStartWidth;
    private int _sidebarResizeWidth;
    private bool _panelResizing;
    private bool _panelResizeRight = true;
    private int _panelResizeStartCol;
    private int _panelResizeStartWidth;
    private int _panelResizeWidth;

    private int _shellPreviewWidth;
    private int _contextPreviewWidth;
    private int _panelPreviewWidth;
    private long _lastShellBorderPressMs = long.MinValue;
    private int _lastShellBorderCol = -1;
    private long _lastContextBorderPressMs = long.MinValue;
    private int _lastContextBorderCol = -1;

    internal bool IsResizing => _sidebarResizing;

    internal int ShellWidthPreview => _shellPreviewWidth;

    internal int ContextWidthPreview => _contextPreviewWidth;

    internal int PanelWidthPreview => _panelPreviewWidth;

    internal bool TryBegin(in MouseEvent mouse)
    {
        if (host.Screen.Shell.SupportsShell)
        {
            if (host.Screen.ShellSidebar is { } shellSidebar
                && IsOnResizeBorder(
                    shellSidebar.Rect,
                    mouse,
                    host.Screen.Shell.Config.Side == SidebarSide.Right
                        ? shellSidebar.Rect.X
                        : shellSidebar.Rect.Right - 1))
            {
                if (ShellBorderDoubleClick(mouse.Column))
                {
                    return true;
                }

                _sidebarResizeShell = true;
                _sidebarResizeContext = false;
                _sidebarResizing = true;
                _sidebarResizeRight = false;
                _sidebarResizeStartCol = host.Screen.Shell.Config.Side == SidebarSide.Right
                    ? shellSidebar.Rect.X
                    : shellSidebar.Rect.Right - 1;
                int expanded = ShellChromeLayout.ClampWidth(host.SettingsFlow.Current.SidebarWidth);
                _sidebarResizeStartWidth = host.Screen.Shell.Collapsed ? expanded : shellSidebar.Rect.Width;
                _sidebarResizeWidth = host.Screen.Shell.Collapsed ? ShellChromeConfig.RailWidth : shellSidebar.Rect.Width;
                return true;
            }

            if (host.Screen.Shell.FindSideDock() is { } dock
                && dock.Rect.Width > 0
                && IsOnResizeBorder(
                    dock.Rect,
                    mouse,
                    dock.Placement == TuiPanelPlacement.Right ? dock.Rect.X : dock.Rect.Right - 1))
            {
                _panelResizing = true;
                _sidebarResizeShell = false;
                _sidebarResizeContext = false;
                _sidebarResizing = true;
                _sidebarResizeRight = false;
                _panelResizeRight = dock.Placement == TuiPanelPlacement.Right;
                _panelResizeStartCol = mouse.Column;
                _panelResizeStartWidth = dock.Rect.Width;
                _panelResizeWidth = dock.Rect.Width;
                return true;
            }

            if (host.Screen.Sidebar is { IsVisible: true } contextSidebar
                && IsOnResizeBorder(contextSidebar.Rect, mouse, contextSidebar.Rect.X))
            {
                if (ContextBorderDoubleClick(mouse.Column))
                {
                    return true;
                }

                bool collapsed = host.Screen.Shell.Config.ContextCollapsed;
                int expanded = ShellChromeLayout.ClampWidth(host.SettingsFlow.Current.ContextSidebarWidth);
                _sidebarResizeShell = false;
                _sidebarResizeContext = true;
                _sidebarResizing = true;
                _sidebarResizeRight = false;
                _sidebarResizeStartCol = contextSidebar.Rect.X;
                _sidebarResizeStartWidth = collapsed ? expanded : contextSidebar.Rect.Width;
                _sidebarResizeWidth = collapsed ? ShellChromeConfig.ContextRailWidth : contextSidebar.Rect.Width;
                return true;
            }

            return false;
        }

        if (host.Screen.Sidebar is not { } sidebar)
        {
            return false;
        }

        Rect rect = sidebar.Rect;
        bool right = host.Screen.Shell.SidebarSide == SidebarSide.Right;
        int divider = right ? rect.X : rect.Right - 1;
        if (!IsOnResizeBorder(rect, mouse, divider))
        {
            return false;
        }

        _sidebarResizeShell = false;
        _sidebarResizeContext = false;
        _sidebarResizing = true;
        _sidebarResizeRight = right;
        _sidebarResizeStartCol = mouse.Column;
        _sidebarResizeStartWidth = rect.Width;
        _sidebarResizeWidth = rect.Width;
        return true;
    }

    private static bool IsOnResizeBorder(Rect rect, in MouseEvent mouse, int divider) =>
        rect.Width > 0
        && rect.Height > 0
        && mouse.Row >= rect.Y
        && mouse.Row < rect.Bottom
        && mouse.Column >= divider - 1
        && mouse.Column <= divider + 1;

    internal void Update(in MouseEvent mouse)
    {
        if (_panelResizing)
        {
            int rawPanel = _panelResizeStartWidth + (_panelResizeRight
                ? _panelResizeStartCol - mouse.Column
                : mouse.Column - _panelResizeStartCol);
            int panelCols = host.ScreenSession.CurrentCols;
            int panelRows = host.ScreenSession.CurrentRows;
            int leftSidebar = host.Screen.ShellSidebar is { IsVisible: true } visibleSide
                ? visibleSide.Rect.Width
                : ShellChromeLayout.ResolveSidebarColumns(host.Screen.Shell.Config, panelCols, host.Screen.Shell.Collapsed);
            int maxForChat = panelCols - leftSidebar - ShellChromeConfig.MinChatColumns;
            int maxPanel = Math.Min(
                ShellChromeConfig.MaxPanelWidth,
                Math.Max(ShellChromeConfig.MinPanelWidth, maxForChat));
            int panelWidth = Math.Clamp(rawPanel, ShellChromeConfig.MinPanelWidth, maxPanel);
            if (panelWidth == _panelResizeWidth)
            {
                return;
            }

            _panelResizeWidth = panelWidth;
            _panelPreviewWidth = panelWidth;
            host.Shell.Sync(panelCols, panelRows);
            host.Screen.Tree.Solve(panelCols, panelRows);
            return;
        }

        if (_sidebarResizeContext)
        {
            int raw = _sidebarResizeStartWidth + (_sidebarResizeStartCol - mouse.Column);
            if (raw < ShellChromeConfig.MinWidth)
            {
                if (!host.Screen.Shell.Config.ContextCollapsed)
                {
                    host.Shell.SetContextSidebarCollapsed(true);
                    _contextPreviewWidth = 0;
                    _sidebarResizeWidth = ShellChromeConfig.ContextRailWidth;
                    host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
                    host.Screen.Tree.Solve(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
                }

                return;
            }

            int width = ShellChromeLayout.ClampWidth(raw);
            if (width == _sidebarResizeWidth && !host.Screen.Shell.Config.ContextCollapsed)
            {
                return;
            }

            _sidebarResizeWidth = width;
            host.Shell.SetContextSidebarCollapsed(false);
            _contextPreviewWidth = width;
            host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host.Screen.Tree.Solve(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            return;
        }

        if (_sidebarResizeShell)
        {
            bool shellRight = host.Screen.Shell.Config.Side == SidebarSide.Right;
            int raw = _sidebarResizeStartWidth + (shellRight
                ? _sidebarResizeStartCol - mouse.Column
                : mouse.Column - _sidebarResizeStartCol);
            if (raw < ShellChromeConfig.MinWidth)
            {
                if (!host.Screen.Shell.Collapsed)
                {
                    host.Shell.SetCollapsed(true);
                    _shellPreviewWidth = 0;
                    _sidebarResizeWidth = ShellChromeConfig.RailWidth;
                    host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
                    host.Screen.Tree.Solve(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
                }

                return;
            }

            int width = ShellChromeLayout.ClampWidth(raw);
            if (!host.Screen.Shell.Collapsed
                && host.Screen.Shell.FindSideDock() is { } dock
                && dock.Rect.Width > 0)
            {
                int maxForChat = host.ScreenSession.CurrentCols - dock.Rect.Width - ShellChromeConfig.MinChatColumns;
                if (maxForChat >= ShellChromeConfig.MinWidth)
                {
                    width = Math.Min(width, maxForChat);
                }
            }

            if (width == _sidebarResizeWidth && !host.Screen.Shell.Collapsed)
            {
                return;
            }

            _sidebarResizeWidth = width;
            host.Shell.SetCollapsed(false);
            _shellPreviewWidth = width;
            host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host.Screen.Tree.Solve(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            return;
        }

        int delta = _sidebarResizeRight
            ? _sidebarResizeStartCol - mouse.Column
            : mouse.Column - _sidebarResizeStartCol;
        int legacyWidth = SideBarLayout.ClampWidth(_sidebarResizeStartWidth + delta);
        if (legacyWidth == _sidebarResizeWidth)
        {
            return;
        }

        _sidebarResizeWidth = legacyWidth;
        host.Screen.Sidebar?.SetWidthFloor(legacyWidth);
        host.Screen.Tree.SetFixedSize(SideBarPanel.DefaultId, legacyWidth, SplitDir.Horizontal);
    }

    internal void Finish()
    {
        _sidebarResizing = false;
        if (_panelResizing)
        {
            _panelResizing = false;
            UiSettings current = host.SettingsFlow.Current;
            int width = ShellChromeLayout.ClampPanelWidth(_panelResizeWidth);
            if (current.PanelWidth != width)
            {
                _ = host.SettingsFlow.Controller.Update(current with { PanelWidth = width });
            }

            _panelPreviewWidth = 0;
            host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host.Screen.Tree.Solve(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (_sidebarResizeContext)
        {
            _sidebarResizeContext = false;
            if (!host.Screen.Shell.Config.ContextCollapsed)
            {
                UiSettings current = host.SettingsFlow.Current;
                int width = ShellChromeLayout.ClampWidth(_sidebarResizeWidth);
                if (current.ContextSidebarWidth != width)
                {
                    _ = host.SettingsFlow.Controller.Update(current with { ContextSidebarWidth = width });
                }
            }

            _contextPreviewWidth = 0;
            host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host.Screen.Tree.Solve(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (_sidebarResizeShell)
        {
            _sidebarResizeShell = false;
            if (!host.Screen.Shell.Collapsed)
            {
                UiSettings current = host.SettingsFlow.Current;
                int width = ShellChromeLayout.ClampWidth(_sidebarResizeWidth);
                if (current.SidebarWidth != width)
                {
                    _ = host.SettingsFlow.Controller.Update(current with { SidebarWidth = width });
                }
            }

            _shellPreviewWidth = 0;
            host.Shell.Sync(host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);
            host._wake.Writer.TryWrite(null);
            return;
        }

        UiSettings legacyCurrent = host.SettingsFlow.Current;
        if (legacyCurrent.SidebarWidth != _sidebarResizeWidth)
        {
            _ = host.SettingsFlow.Controller.Update(legacyCurrent with { SidebarWidth = _sidebarResizeWidth });
        }

        host._wake.Writer.TryWrite(null);
    }

    private bool ShellBorderDoubleClick(int col)
    {
        long now = Environment.TickCount64;
        bool doubleClick = _lastShellBorderCol >= 0
            && Math.Abs(col - _lastShellBorderCol) <= 1
            && now - _lastShellBorderPressMs <= 400;
        _lastShellBorderCol = col;
        _lastShellBorderPressMs = now;
        if (doubleClick)
        {
            _lastShellBorderCol = -1;
            _lastShellBorderPressMs = long.MinValue;
            host.Shell.ToggleCollapsed();
            return true;
        }

        return false;
    }

    private bool ContextBorderDoubleClick(int col)
    {
        long now = Environment.TickCount64;
        bool doubleClick = _lastContextBorderCol >= 0
            && Math.Abs(col - _lastContextBorderCol) <= 1
            && now - _lastContextBorderPressMs <= 400;
        _lastContextBorderCol = col;
        _lastContextBorderPressMs = now;
        if (doubleClick)
        {
            _lastContextBorderCol = -1;
            _lastContextBorderPressMs = long.MinValue;
            host.Shell.ToggleContextSidebar();
            return true;
        }

        return false;
    }
}
