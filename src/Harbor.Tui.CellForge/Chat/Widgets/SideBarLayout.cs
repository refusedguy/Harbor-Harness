using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Sidebar placement policy (Kilo/OpenCode pattern).</summary>
public static class SideBarLayout
{
    /// <summary>Default sidebar width in columns.</summary>
    public const int DefaultWidth = 42;

    /// <summary>Narrowest sidebar the IDE-style divider allows.</summary>
    public const int MinWidth = 24;

    /// <summary>Widest sidebar the IDE-style divider allows.</summary>
    public const int MaxWidth = 70;

    /// <summary>Columns added or removed by one keyboard/mouse settings step.</summary>
    public const int ResizeStep = 4;

    /// <summary>Auto-show threshold: terminals narrower than this keep the single column.</summary>
    public const int AutoShowMinWidth = 120;

    /// <summary>Compact-chrome height threshold: shorter terminals drop the sidebar.</summary>
    public const int AutoShowMinHeight = 30;

    /// <summary>Fixed bottom rows reserved for the sidebar mascot dock (bubble + art).</summary>
    public const int MascotDockRows = 14;

    /// <summary>Clamps a persisted or dragged sidebar width to the resizable range.</summary>
    public static int ClampWidth(int width) => Math.Clamp(width, MinWidth, MaxWidth);

    /// <summary>True when the terminal is wide enough to dock the sidebar.</summary>
    public static bool ShouldShow(int terminalWidth) => terminalWidth >= AutoShowMinWidth;

    /// <summary>True when the terminal clears both compact-layout thresholds (120×30).</summary>
    public static bool ShouldShow(int terminalWidth, int terminalHeight) =>
        terminalWidth >= AutoShowMinWidth && terminalHeight >= AutoShowMinHeight;

    /// <summary>42-column sidebar area docked to the left edge, full viewport height.</summary>
    public static Rect Area(int terminalWidth, int terminalHeight) =>
        new(0, 0, Math.Min(DefaultWidth, Math.Max(0, terminalWidth)), Math.Max(0, terminalHeight));
}
