namespace Harbor.Ui.App.Settings;

/// <summary>
///     Pure layout math and responsive policy for the W16 shell chrome:
///     width/range clamps, panel placement, sidebar/header visibility, dock
///     width and context sidebar geometry. <see cref="ChatShellLayout" /> is
///     the one live state owner for a <see cref="ChatScreen" /> and applies
///     these decisions; the view widgets only paint the resolved state.
/// </summary>
public static class ShellChromeLayout
{
    /// <summary>
    /// Responsive rule for the right context sidebar: keep at least
    /// <see cref="ShellChromeConfig.ContextSidebarMinChatColumns"/> for the main column after the
    /// left shell sidebar and the context sidebar, and honor the legacy 30-row
    /// compact floor when expanded. With the 36-column context sidebar this
    /// shows the panel at 140 cols with the 28-column left sidebar expanded,
    /// hides it at 108 with that sidebar expanded (108 - 28 - 36 = 44), and
    /// shows it at 108 with the 5-column rail or Top/Off (108 - 5 - 36 = 67,
    /// 108 - 0 - 36 = 72). Collapsed mode keeps the same chat floor around the
    /// 5-column rail and only needs <see cref="ShellChromeConfig.ContextRailMinRows"/> rows.
    /// </summary>
    public static bool ShouldShowContextSidebar(
        int cols, int rows, int leftSidebarWidth, int contextWidth, bool collapsed) =>
        collapsed
            ? cols > 0
                && rows >= ShellChromeConfig.ContextRailMinRows
                && cols - leftSidebarWidth - ShellChromeConfig.ContextRailWidth >= ShellChromeConfig.ContextSidebarMinChatColumns
            : cols > 0
                && rows >= ShellChromeConfig.ContextSidebarMinRows
                && cols - leftSidebarWidth - contextWidth >= ShellChromeConfig.ContextSidebarMinChatColumns;

    /// <summary>Responsive rule for the default expanded 36-column context sidebar.</summary>
    public static bool ShouldShowContextSidebar(int cols, int rows, int leftSidebarWidth) =>
        ShouldShowContextSidebar(cols, rows, leftSidebarWidth, ShellChromeConfig.ContextSidebarWidth, collapsed: false);

    /// <summary>Columns added or removed by one keyboard/mouse settings step.</summary>
    public const int ResizeStep = 4;

    /// <summary>Clamps a width to the W16 shell range (22..40).</summary>
    public static int ClampWidth(int width) => Math.Clamp(width, ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth);

    /// <summary>
    /// Resolves whether panels open as a right dock or a main-area page.
    /// Placement is explicit and stable: <see cref="ShellPanelsPlacement.Page" />
    /// always pages, and <see cref="ShellPanelsPlacement.Dock" /> (including the
    /// legacy <see cref="ShellPanelsPlacement.Auto" /> alias) always docks right.
    /// A viewport resize never switches the placement.
    /// </summary>
    public static ShellPanelsPlacement ResolvePanelsPlacement(ShellChromeConfig config, int cols)
    {
        _ = cols;
        return config.Panels == ShellPanelsPlacement.Page
            ? ShellPanelsPlacement.Page
            : ShellPanelsPlacement.Dock;
    }

    /// <summary>Clamps a panel dock width to the W16 resize range (22..80).</summary>
    public static int ClampPanelWidth(int width) => Math.Clamp(width, ShellChromeConfig.MinPanelWidth, ShellChromeConfig.MaxPanelWidth);

    /// <summary>Right-dock width for the current viewport (40 at 140+, 36 below).</summary>
    public static int ResolveDockWidth(int cols) => cols >= 140 ? 40 : 36;

    /// <summary>
    ///     Effective dock width before the chat-floor clamp: an explicit
    ///     <see cref="ShellChromeConfig.PanelWidth" /> wins over the responsive default.
    /// </summary>
    public static int ResolvePanelDockWidth(ShellChromeConfig config, int cols) =>
        config.PanelWidth > 0 ? ClampPanelWidth(config.PanelWidth) : ResolveDockWidth(cols);

    /// <summary>
    ///     Effective dock width after keeping <see cref="ShellChromeConfig.MinChatColumns" /> free
    ///     beside the shell sidebar.
    /// </summary>
    public static int ResolvePanelDockWidth(ShellChromeConfig config, int cols, int shellSidebarWidth)
    {
        int desired = ResolvePanelDockWidth(config, cols);
        int maxForChat = cols - shellSidebarWidth - ShellChromeConfig.MinChatColumns;
        return Math.Min(desired, Math.Max(ShellChromeConfig.MinPanelWidth, maxForChat));
    }

    /// <summary>Expanded or rail sidebar columns for this viewport, without a dock.</summary>
    public static int ResolveSidebarColumns(ShellChromeConfig config, int cols, bool collapsed)
    {
        if (config.Mode is not (SidebarMode.Always or SidebarMode.Rail) || IsNarrow(cols))
        {
            return 0;
        }

        return collapsed ? ShellChromeConfig.RailWidth : ClampWidth(config.Width);
    }

    /// <summary>Dock width for this viewport and collapsed sidebar state.</summary>
    public static int ResolvePanelDockColumns(ShellChromeConfig config, int cols, bool collapsed) =>
        ResolvePanelDockWidth(config, cols, ResolveSidebarColumns(config, cols, collapsed));

    /// <summary>True when the shell collapses to the compact header at this width.</summary>
    public static bool IsNarrow(int cols) => cols < 100;

    /// <summary>True when the top strip/header is shown at this viewport.</summary>
    public static bool ShouldShowHeader(ShellChromeConfig config, int cols)
    {
        bool narrow = IsNarrow(cols);
        bool topStrip = config.Mode == SidebarMode.Top && !narrow;
        bool offHeader = config.Mode == SidebarMode.Hidden && !narrow;
        return narrow || topStrip || offHeader;
    }

    /// <summary>True when the expanded/rail shell sidebar is shown at this viewport.</summary>
    public static bool ShouldShowSidebar(ShellChromeConfig config, int cols, bool hasShellSidebar) =>
        (config.Mode is SidebarMode.Always or SidebarMode.Rail)
        && !IsNarrow(cols)
        && hasShellSidebar;

    /// <summary>
    ///     Applied shell sidebar columns for this viewport: the configured
    ///     width or rail, shrunk while a side dock is open so at least
    ///     <see cref="ShellChromeConfig.MinChatColumns" /> stay free for chat
    ///     (never below <see cref="ShellChromeConfig.MinWidth" />).
    /// </summary>
    public static int ResolveShellSidebarColumns(
        ShellChromeConfig config, int cols, bool collapsed, bool sideDockOpen)
    {
        int width = ResolveSidebarColumns(config, cols, collapsed);
        if (!collapsed && sideDockOpen)
        {
            int dockWidth = ResolvePanelDockColumns(config, cols, collapsed);
            int maxSide = cols - dockWidth - ShellChromeConfig.MinChatColumns;
            if (maxSide >= ShellChromeConfig.MinWidth)
            {
                width = Math.Min(width, maxSide);
            }
        }

        return width;
    }

    /// <summary>
    ///     Resolves the right context sidebar for the current viewport using
    ///     the 60-column chat floor and 30-row expanded floor. An explicit
    ///     compact preference fits the 5-column rail instead.
    /// </summary>
    public static ShellContextSidebarLayout ResolveContextSidebar(
        ShellChromeConfig config, int cols, int rows, int shellSidebarWidth, bool rightDockOpen = false)
    {
        if (rightDockOpen)
        {
            return ShellContextSidebarLayout.Hidden;
        }

        bool collapsed = config.ContextCollapsed;
        int width = collapsed ? ShellChromeConfig.ContextRailWidth : ClampWidth(config.ContextWidth);
        return ShouldShowContextSidebar(cols, rows, shellSidebarWidth, width, collapsed)
            ? new ShellContextSidebarLayout(true, collapsed, width)
            : ShellContextSidebarLayout.Hidden;
    }
}

/// <summary>Resolved right context sidebar geometry for one viewport.</summary>
public readonly record struct ShellContextSidebarLayout(
    bool Visible,
    bool Collapsed,
    int Width)
{
    /// <summary>No context sidebar slot.</summary>
    public static readonly ShellContextSidebarLayout Hidden = new(false, false, 0);
}
