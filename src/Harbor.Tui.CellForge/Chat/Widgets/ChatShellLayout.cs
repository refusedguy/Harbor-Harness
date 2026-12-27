using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Owns the live shell and dock layout state of a <see cref="ChatScreen"/>:
///     the W16 chrome config, collapse/page state, sidebar edge and side
///     order, welcome-sidebar visibility, dock width and the geometry queries
///     the host and renderer read every frame. Pure geometry math lives in
///     <see cref="ShellChromeLayout" /> and this type applies it to the layout
///     tree. <see cref="ChatScreen"/> keeps composition and painting from this
///     state; callers mutate the layout here instead of syncing fields through
///     the screen.
/// </summary>
internal sealed class ChatShellLayout
{
    private readonly ChatScreen _screen;

    private ShellChromeConfig _shell = ShellChromeConfig.None;
    private int _shellCols;
    private int _shellRows;
    private int _shellSidebarWidth;
    private SidebarSide _shellAppliedSide = SidebarSide.Left;
    private bool _welcomeSidebarHidden;

    public ChatShellLayout(ChatScreen screen)
    {
        _screen = screen;
    }

    /// <summary>Active W16 shell config (<see cref="ShellChromeConfig.None"/> for the legacy layout).</summary>
    public ShellChromeConfig Config => _shell;

    /// <summary>True when this screen was built with (or switched to) the W16 shell chrome.</summary>
    public bool SupportsShell => _shell.UsesShellChrome;

    /// <summary>True while a panel page owns the main area.</summary>
    public bool PageActive { get; private set; }

    /// <summary>True while the expanded sidebar is collapsed to the icon rail.</summary>
    public bool Collapsed { get; private set; }

    /// <summary>Active top-level screen mode; see <see cref="SetMode"/>.</summary>
    public ChatScreenMode Mode { get; private set; } = ChatScreenMode.Workspace;

    /// <summary>Edge the sidebar is currently docked to.</summary>
    public SidebarSide SidebarSide { get; private set; } = SidebarSide.Right;

    /// <summary>True while the Welcome splash hides the sidebar and its mascot.</summary>
    public bool WelcomeSidebarHidden => _welcomeSidebarHidden;

    internal void Initialize(SidebarSide sidebarSide, ShellChromeConfig? shell)
    {
        SidebarSide = sidebarSide;
        if (shell is not null)
        {
            _shell = shell;
            _shellAppliedSide = shell.Side;
            Collapsed = shell.Mode == SidebarMode.Rail;
            ApplyLayout(120, 30);
        }
    }

    /// <summary>
    ///     Swaps the sidebar to the other edge at runtime without rebuilding
    ///     panels: the root horizontal split keeps its children and fixed
    ///     sidebar width, only their left/right order and ratio flip.
    /// </summary>
    public void SetSidebarSide(SidebarSide side)
    {
        if (SupportsShell)
        {
            if (SidebarSide == side && _shell.Side == side)
            {
                return;
            }

            _shell = _shell with { Side = side };
            if (_screen.ShellSidebar is { } shellSidebar)
            {
                shellSidebar.Shell = _shell;
            }

            SyncShellSideOrder(side);
            SidebarSide = side;
            ApplyLayout(_shellCols, _shellRows);
            return;
        }

        if (_screen.Sidebar is null || SidebarSide == side)
        {
            return;
        }

        if (_screen.Tree.SwapRootChildren())
        {
            SidebarSide = side;
        }
    }

    private void SyncShellSideOrder(SidebarSide side)
    {
        if (_shellAppliedSide == side)
        {
            return;
        }

        if (_screen.ShellSidebar is not null && _screen.Tree.SwapChildren(SideBarPanel.ShellSidebarId))
        {
            _shellAppliedSide = side;
        }
    }

    /// <summary>
    ///     Hides the sidebar and its embedded mascot while the empty Welcome
    ///     Splash owns the screen, so the splash shows one centered mascot and
    ///     no dead sidebar chrome. In shell mode this also hides the left
    ///     sessions sidebar (and keeps the welcome stage full-width); the
    ///     context sidebar is already hidden by Welcome mode. Restores the
    ///     panels after the first prompt.
    /// </summary>
    public void SetWelcomeSidebarHidden(bool hidden)
    {
        _welcomeSidebarHidden = hidden;
        if (SupportsShell)
        {
            ApplyLayout(_shellCols, _shellRows);
            return;
        }

        if (_screen.Sidebar is { })
        {
            _screen.Tree.SetVisible(SideBarPanel.DefaultId, !hidden);
        }

        if (_screen.Mascot is { })
        {
            _screen.Tree.SetVisible(MascotPanel.DefaultId, !hidden);
        }
    }

    /// <summary>
    /// Keeps the status footer mascot as the fallback when the sidebar dock
    /// has no painted area (collapsed or hidden), and suppresses it while the
    /// Welcome stage owns the screen.
    /// </summary>
    public void SyncMascotFooter(bool welcomeActive)
    {
        if (_screen.Mascot is { } mascot)
        {
            _screen.Status.FooterMascotEnabled = !welcomeActive
                && (mascot.Rect.Width <= 0 || mascot.Rect.Height <= 0);
        }
    }

    /// <summary>
    /// Switches the top-level mode. Welcome hides every workspace panel so the
    /// full-viewport stage owns the screen; Workspace restores the chrome.
    /// The W16 shell keeps its sidebar/header/status around the welcome scene.
    /// </summary>
    public void SetMode(ChatScreenMode mode)
    {
        if (Mode == mode)
        {
            return;
        }

        Mode = mode;
        if (SupportsShell)
        {
            ApplyVisibility();
            return;
        }

        bool visible = mode == ChatScreenMode.Workspace;
        _screen.Tree.SetVisible(ChatTimelinePanel.DefaultId, visible);
        _screen.Tree.SetVisible(ComposerPanel.DefaultId, visible);
        _screen.Tree.SetVisible(StatusPanel.DefaultId, visible);
        if (_screen.Tabs is not null)
        {
            _screen.Tree.SetVisible(SessionTabStripPanel.DefaultId, visible);
        }

        if (_screen.Sidebar is not null)
        {
            _screen.Tree.SetVisible(SideBarPanel.DefaultId, visible);
        }

        if (_screen.Mascot is not null)
        {
            _screen.Tree.SetVisible(MascotPanel.DefaultId, visible);
        }
    }

    /// <summary>Updates the live W16 shell config without rebuilding panels.</summary>
    public void SetConfig(ShellChromeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (_shell == config)
        {
            if (SupportsShell)
            {
                SyncShellSideOrder(config.Side);
                SidebarSide = config.Side;
            }

            return;
        }

        bool wasShell = SupportsShell;
        _shell = config;
        if (_screen.ShellSidebar is { } sidebar && SupportsShell)
        {
            sidebar.Shell = config;
        }

        if (_screen.Header is { } header && SupportsShell)
        {
            header.Shell = config;
        }

        if (SupportsShell)
        {
            SyncShellSideOrder(config.Side);
            SidebarSide = config.Side;
        }

        if (SupportsShell && !wasShell && Collapsed == false && config.Mode == SidebarMode.Rail)
        {
            Collapsed = true;
        }
    }

    /// <summary>Sets whether the expanded sidebar is collapsed to the icon rail.</summary>
    public void SetCollapsed(bool collapsed) => Collapsed = collapsed;

    /// <summary>Marks whether a panel page currently replaces the main area.</summary>
    public void SetPageActive(bool active)
    {
        if (PageActive == active)
        {
            return;
        }

        PageActive = active;
        if (SupportsShell)
        {
            ApplyVisibility();
        }
    }

    /// <summary>
    /// Applies the responsive W16 shell layout for the current viewport:
    /// 80×24 collapses to the compact header, 108×34 shows the 28-col sidebar,
    /// 140×40 leaves room for sidebar + chat + right dock (or the right
    /// context sidebar when no right dock is open).
    /// </summary>
    public void ApplyLayout(int cols, int rows)
    {
        if (!SupportsShell)
        {
            return;
        }

        _shellCols = cols;
        _shellRows = rows;
        bool narrow = ShellChromeLayout.IsNarrow(cols);
        ShellChromeConfig config = _shell;
        bool showHeader = ShellChromeLayout.ShouldShowHeader(config, cols);
        if (_screen.Header is { } header)
        {
            header.Shell = config;
            header.DisplayMode = ShellSidebarDisplayMode.Header;
            if (header.HeaderState.Mode != config.Mode || header.HeaderState.IsCompact != narrow)
            {
                header.HeaderState = header.HeaderState with
                {
                    Mode = config.Mode,
                    IsCompact = narrow,
                };
            }
            _screen.Tree.SetVisible(SideBarPanel.HeaderId, showHeader);
            if (showHeader)
            {
                _screen.Tree.SetFixedSize(SideBarPanel.HeaderId, 1, SplitDir.Vertical);
            }
        }

        bool showSidebar = !_welcomeSidebarHidden
            && ShellChromeLayout.ShouldShowSidebar(config, cols, _screen.ShellSidebar is not null);
        _shellSidebarWidth = 0;
        if (_screen.ShellSidebar is { } sidebar)
        {
            sidebar.Shell = config;
            if (showSidebar)
            {
                int width = ShellChromeLayout.ResolveShellSidebarColumns(
                    config, cols, Collapsed, FindSideDock() is not null);
                _shellSidebarWidth = width;
                sidebar.DisplayMode = Collapsed
                    ? ShellSidebarDisplayMode.Rail
                    : ShellSidebarDisplayMode.Expanded;
                sidebar.SetMinWidth(width);
                _screen.Tree.SetVisible(SideBarPanel.ShellSidebarId, true);
                _screen.Tree.SetFixedSize(SideBarPanel.ShellSidebarId, width, SplitDir.Horizontal);
            }
            else
            {
                _screen.Tree.SetVisible(SideBarPanel.ShellSidebarId, false);
            }
        }

        if (FindSideDock() is { } dock)
        {
            int dockWidth = ShellChromeLayout.ResolvePanelDockColumns(config, cols, Collapsed);
            _screen.Tree.SetFixedSize(dock.Id, dockWidth, SplitDir.Horizontal);
        }

        ApplyVisibility();
    }

    /// <summary>Finds the visible shell dock leaf (left or right placement), if any.</summary>
    public CellForgeDockPanel? FindSideDock() => ChatScreenPanelDock.FindVisibleSideDock(_screen);

    /// <summary>Applies Workspace/Welcome/page visibility for the W16 shell panels.</summary>
    public void ApplyVisibility()
    {
        if (!SupportsShell)
        {
            return;
        }

        bool page = PageActive;
        bool welcome = Mode == ChatScreenMode.Welcome;

        // Timeline visible on Welcome reserves the chat column; the stage is
        // painted over the chat rect (timeline + composer band) afterwards.
        // In page mode the dock replaces the timeline band and the composer
        // stays visible below so the status row keeps its exact 1-row geometry.
        _screen.Tree.SetVisible(ChatTimelinePanel.DefaultId, !page);
        _screen.Tree.SetVisible(ComposerPanel.DefaultId, true);
        _screen.Tree.SetVisible(StatusPanel.DefaultId, true);
        if (_screen.Tabs is not null)
        {
            _screen.Tree.SetVisible(SessionTabStripPanel.DefaultId, false);
        }

        // The right context sidebar shares the main row with the chat (or
        // panel page) column. It hides on Welcome, while a side panel dock is
        // open, and whenever the viewport cannot keep the 60-column chat floor.
        bool sideDock = FindSideDock() is not null;
        ShellContextSidebarLayout context = welcome || sideDock
            ? ShellContextSidebarLayout.Hidden
            : ShellChromeLayout.ResolveContextSidebar(_shell, _shellCols, _shellRows, _shellSidebarWidth);
        bool contextVisible = context.Visible;
        bool contextCollapsed = context.Collapsed;
        int contextWidth = context.Width;
        if (_screen.Sidebar is { } sidebar)
        {
            sidebar.DisplayMode = contextCollapsed
                ? ShellSidebarDisplayMode.ContextRail
                : ShellSidebarDisplayMode.Context;
            sidebar.SetMinWidth(Math.Max(ShellChromeConfig.ContextRailWidth, contextWidth));
            _screen.Tree.SetFixedSize(SideBarPanel.DefaultId, contextVisible ? contextWidth : 0, SplitDir.Horizontal);
            _screen.Tree.SetVisible(SideBarPanel.DefaultId, contextVisible);
        }

        if (_screen.Mascot is { })
        {
            // The shell mascot is docked at the bottom of the expanded context
            // sidebar; hiding it (rail or responsive hide) lets SyncMascotFooter
            // fall back to the status footer.
            _screen.Tree.SetVisible(MascotPanel.DefaultId, contextVisible && !contextCollapsed);
        }
    }

    /// <summary>Chat-column rectangle used for the Welcome stage and mascot reservation.</summary>
    public Rect ChatRect
    {
        get
        {
            if (!SupportsShell || PageActive || !_screen.Timeline.IsVisible)
            {
                return default;
            }

            Rect timeline = _screen.Timeline.Rect;
            if (timeline.Width <= 0 || timeline.Height <= 0)
            {
                return default;
            }

            int bottom = _screen.Status.Rect.Width > 0 && _screen.Status.Rect.Height > 0
                ? _screen.Status.Rect.Y
                : timeline.Bottom;
            int height = Math.Max(0, bottom - timeline.Y);
            return height > 0 ? new Rect(timeline.X, timeline.Y, timeline.Width, height) : timeline;
        }
    }

    /// <summary>Mascot rectangle reserved by the Welcome scene, or empty when parked.</summary>
    public Rect WelcomeMascotRect
    {
        get
        {
            if (!SupportsShell || PageActive)
            {
                return default;
            }

            Rect area = ChatRect;
            if (area.Width <= 0 || area.Height <= 0)
            {
                return default;
            }

            return _screen.Timeline.Stage.ComputeMascotRect(area, _screen.Timeline.Stage.SceneId);
        }
    }
}
