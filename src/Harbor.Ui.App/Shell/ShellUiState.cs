using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Shell;

/// <summary>
///     Renderer-neutral shell chrome state (ADR-088 S9): sidebar mode, collapse,
///     width/dock geometry inputs, session-list focus/search/selection, inline
///     rename/delete arming, activity rail icon and the status hint. Stored in
///     <c>HarborUiState.Shell</c> and folded only by <see cref="ShellReducer" />.
///     Viewport geometry and the clock bucket are inputs to the cached row
///     projection (<see cref="ShellProjectionCache" />); the TUI only applies
///     the resolved geometry to its layout tree and paints the projected rows.
/// </summary>
public sealed record ShellUiState
{
    /// <summary>Empty shell state before the host applies settings.</summary>
    public static readonly ShellUiState Empty = new();

    /// <summary>Applied shell chrome configuration (from settings, before resize previews).</summary>
    public ShellChromeConfig Config { get; init; } = ShellChromeConfig.None;

    /// <summary>Last sidebar mode observed from settings; drives the rail collapse transition.</summary>
    public SidebarMode LastMode { get; init; } = SidebarMode.Auto;

    /// <summary>True while the expanded sidebar is collapsed to its icon rail.</summary>
    public bool Collapsed { get; init; }

    /// <summary>True while keyboard focus owns the shell sidebar.</summary>
    public bool SidebarFocused { get; init; }

    /// <summary>True while the sidebar search box owns typed characters.</summary>
    public bool SearchFocused { get; init; }

    /// <summary>Current sidebar session filter query.</summary>
    public string Query { get; init; } = string.Empty;

    /// <summary>Selected sidebar navigation index, or -1 when nothing is selected.</summary>
    public int SelectedIndex { get; init; } = -1;

    /// <summary>Session id whose inline rename is open; empty when no rename is open.</summary>
    public string RenameSessionId { get; init; } = string.Empty;

    /// <summary>Current inline rename draft while <see cref="RenameSessionId" /> is set.</summary>
    public string RenameDraft { get; init; } = string.Empty;

    /// <summary>Session id whose delete confirmation is armed; empty when disarmed.</summary>
    public string DeleteArmedSessionId { get; init; } = string.Empty;

    /// <summary>Shell status hint painted in the sidebar/status chrome.</summary>
    public string Hint { get; init; } = string.Empty;

    /// <summary>Active activity-rail icon id.</summary>
    public string ActiveIcon { get; init; } = "sessions";

    /// <summary>Last viewport columns reported by the renderer.</summary>
    public int Cols { get; init; }

    /// <summary>Last viewport rows reported by the renderer.</summary>
    public int Rows { get; init; }

    /// <summary>Live sidebar resize preview width, or 0 when not dragging.</summary>
    public int SidebarWidthPreview { get; init; }

    /// <summary>Live context-sidebar resize preview width, or 0 when not dragging.</summary>
    public int ContextWidthPreview { get; init; }

    /// <summary>Live panel-dock resize preview width, or 0 when not dragging.</summary>
    public int PanelWidthPreview { get; init; }

    /// <summary>Current clock bucket used to key row projections (relative ages).</summary>
    public long ClockBucket { get; init; }

    /// <summary>True when this configuration asks for the W16 shell layout.</summary>
    public bool SupportsShell => Config.UsesShellChrome;

    /// <summary>True while an inline session rename is open.</summary>
    public bool IsSessionRenaming => RenameSessionId.Length > 0;

    /// <summary>True while a session delete confirmation is armed.</summary>
    public bool HasArmedSessionDelete => DeleteArmedSessionId.Length > 0;

    /// <summary>True while the sidebar or its search box owns keyboard focus.</summary>
    public bool HasSidebarFocus => SidebarFocused || SearchFocused;

    /// <summary>Applied configuration with any live resize previews clamped.</summary>
    public ShellChromeConfig EffectiveConfig
    {
        get
        {
            ShellChromeConfig config = Config;
            if (SidebarWidthPreview > 0)
            {
                config = config with { Width = ShellChromeLayout.ClampWidth(SidebarWidthPreview) };
            }

            if (ContextWidthPreview > 0)
            {
                config = config with { ContextWidth = ShellChromeLayout.ClampWidth(ContextWidthPreview) };
            }

            if (PanelWidthPreview > 0)
            {
                config = config with { PanelWidth = ShellChromeLayout.ClampPanelWidth(PanelWidthPreview) };
            }

            return config;
        }
    }
}
