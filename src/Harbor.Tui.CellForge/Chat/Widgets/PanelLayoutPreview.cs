namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Compact ASCII schematic of where the single active panel opens at the
///     three reference viewports (80, 108, 140 columns) for the current shell
///     and panel placement settings. Pure; used by the Settings -> Panels
///     preview and its tests.
/// </summary>
public static class PanelLayoutPreview
{
    private static readonly (int Cols, int Rows)[] Sizes = [(80, 24), (108, 34), (140, 40)];

    /// <summary>One preview line per reference viewport.</summary>
    public static IReadOnlyList<string> Build(UiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var lines = new List<string>(Sizes.Length);
        foreach ((int cols, int rows) in Sizes)
        {
            lines.Add($"{cols}x{rows} {BuildLine(settings, cols, rows)}");
        }

        return lines;
    }

    /// <summary>Returns the schematic segment string for one viewport.</summary>
    public static string BuildLine(UiSettings settings, int cols, int rows)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ShellChromeConfig config = settings.ToShellChrome();
        bool header = ShellChromeLayout.ShouldShowHeader(config, cols);
        bool collapsed = config.Mode == SidebarMode.Rail;
        int sidebarWidth = ShellChromeLayout.ResolveSidebarColumns(config, cols, collapsed);
        ShellPanelsPlacement effective = ShellChromeLayout.ResolvePanelsPlacement(config, cols);
        bool dock = effective == ShellPanelsPlacement.Dock;
        int dockWidth = dock ? ShellChromeLayout.ResolvePanelDockColumns(config, cols, collapsed) : 0;
        ShellContextSidebarLayout context = ShellChromeLayout.ResolveContextSidebar(
            config, cols, rows, sidebarWidth, rightDockOpen: dock);
        int contextWidth = context.Visible ? context.Width : 0;
        int mainWidth = Math.Max(0, cols - sidebarWidth - dockWidth - contextWidth);

        var segments = new List<string>(5);
        if (header)
        {
            segments.Add("[HDR]");
        }

        if (sidebarWidth > 0 && config.Side == SidebarSide.Left)
        {
            segments.Add(config.Mode == SidebarMode.Rail ? "[RAIL 5]" : $"[SID {sidebarWidth}]");
        }

        if (dock && config.PanelsSide == SidebarSide.Left)
        {
            segments.Add($"[DOCK {dockWidth}]");
        }

        segments.Add(effective == ShellPanelsPlacement.Page
            ? $"[PAGE {mainWidth}]"
            : $"[CHAT {mainWidth}]");
        if (dock && config.PanelsSide != SidebarSide.Left)
        {
            segments.Add($"[DOCK {dockWidth}]");
        }

        if (context.Visible)
        {
            segments.Add($"[CTX {contextWidth}]");
        }

        if (sidebarWidth > 0 && config.Side == SidebarSide.Right)
        {
            segments.Add(config.Mode == SidebarMode.Rail ? "[RAIL 5]" : $"[SID {sidebarWidth}]");
        }

        return string.Join(string.Empty, segments);
    }
}
