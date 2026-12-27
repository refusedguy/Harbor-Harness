using Harbor.Ui.Framework.Panels;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>How sessions are presented by the shell chrome.</summary>
public enum ShellSessionsStyle : byte
{
    /// <summary>Vertical list in the expanded left sidebar.</summary>
    List = 0,

    /// <summary>Compact single-line strip on top (L2).</summary>
    Strip = 1,

    /// <summary>Sessions live behind the picker/header buttons (L4).</summary>
    Overlay = 2,
}

/// <summary>Where shell panels open.</summary>
public enum ShellPanelsPlacement : byte
{
    /// <summary>Legacy alias for <see cref="Dock" />; kept readable from old configs.</summary>
    Auto = 0,

    /// <summary>Legacy wire name for <see cref="Dock" />.</summary>
    Sidebar = Auto,

    /// <summary>Explicit right dock at every viewport width (never switches to page on resize).</summary>
    Dock = 1,

    /// <summary>Explicit full page replacing the main area.</summary>
    Page = 2,
}

/// <summary>
/// Configuration snapshot for the W16 shell chrome. Derived from the persisted
/// sidebar/preset fields, but kept as one immutable value the screen can apply
/// live without rebuilding panels. Layout math lives in
/// <see cref="ShellChromeLayout" /> and live per-screen state in
/// <see cref="ChatShellLayout" />.
/// </summary>
public sealed record ShellChromeConfig(
    SidebarMode Mode = SidebarMode.Always,
    SidebarSide Side = SidebarSide.Left,
    int Width = 28,
    ShellSessionsStyle Sessions = ShellSessionsStyle.List,
    ShellPanelsPlacement Panels = ShellPanelsPlacement.Sidebar)
{
    /// <summary>Sidebar width floor (columns) in the W16 shell.</summary>
    public const int MinWidth = 22;

    /// <summary>Sidebar width ceiling (columns) in the W16 shell.</summary>
    public const int MaxWidth = 40;

    /// <summary>Default expanded sidebar width (L1).</summary>
    public const int DefaultWidth = 28;

    /// <summary>Icon-only rail width (L3 / collapsed L1).</summary>
    public const int RailWidth = 5;

    /// <summary>Panel dock width floor (columns) when resized by drag or config.</summary>
    public const int MinPanelWidth = 22;

    /// <summary>Panel dock width ceiling (columns) when resized by drag or config.</summary>
    public const int MaxPanelWidth = 80;

    /// <summary>Chat columns kept free when a panel dock or sidebar expands.</summary>
    public const int MinChatColumns = 40;

    /// <summary>Default right context sidebar width (columns) in the W16 shell.</summary>
    public const int ContextSidebarWidth = 36;

    /// <summary>Compact right context rail width (columns) when collapsed.</summary>
    public const int ContextRailWidth = 5;

    /// <summary>Minimum rows for the compact context rail handle.</summary>
    public const int ContextRailMinRows = 6;

    /// <summary>Minimum main-column width kept when the context sidebar is shown.</summary>
    public const int ContextSidebarMinChatColumns = 60;

    /// <summary>Legacy W15 compact-chrome height floor for the expanded context sidebar.</summary>
    public const int ContextSidebarMinRows = 30;

    /// <summary>Default W16 shell config (L1 Left Rail).</summary>
    public static readonly ShellChromeConfig Default = new();

    /// <summary>Sentinel that keeps the legacy pre-W16 layout path.</summary>
    public static readonly ShellChromeConfig None = new(
        Mode: SidebarMode.Auto,
        Side: SidebarSide.Right,
        Width: 42,
        Sessions: ShellSessionsStyle.List,
        Panels: ShellPanelsPlacement.Auto);

    /// <summary>Whether the shell paints its inline keyboard hints.</summary>
    public bool ShowHints { get; init; } = true;

    /// <summary>Expanded right context sidebar width (22..40), default 36.</summary>
    public int ContextWidth { get; init; } = ContextSidebarWidth;

    /// <summary>True when the right context sidebar is folded to its compact rail.</summary>
    public bool ContextCollapsed { get; init; }

    /// <summary>Edge the W16 panel dock occupies: left or right of the main column.</summary>
    public SidebarSide PanelsSide { get; init; } = SidebarSide.Right;

    /// <summary>Explicit panel dock width (22..80); 0 keeps the responsive 36/40 default.</summary>
    public int PanelWidth { get; init; }

    /// <summary>True when this configuration asks for the W16 shell layout.</summary>
    public bool UsesShellChrome =>
        Mode != SidebarMode.Auto;
}
