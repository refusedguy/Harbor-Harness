namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Top-level screen mode rendered by the CellForge chat layout.</summary>
public enum ChatScreenMode : byte
{
    /// <summary>Normal workspace with sidebar, timeline, composer and status.</summary>
    Workspace = 0,

    /// <summary>Full-viewport welcome stage with the centered input card.</summary>
    Welcome = 1,
}
