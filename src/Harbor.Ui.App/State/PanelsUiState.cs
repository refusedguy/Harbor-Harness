namespace Harbor.Ui.App.State;

/// <summary>Todo panel status filter.</summary>
public enum PanelTodoFilter : byte
{
    All = 0,
    Pending = 1,
    Active = 2,
    Done = 3,
}

/// <summary>Tools panel status filter.</summary>
public enum PanelToolFilter : byte
{
    All = 0,
    Active = 1,
    Errors = 2,
}

/// <summary>Logs panel minimum level filter.</summary>
public enum PanelLogFilter : byte
{
    All = 0,
    Information = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>
///     Renderer-neutral builtin panel view state (ADR-088 S13): filters,
///     detail panes, scroll offsets and selection flags that used to live in
///     provider-local fields. Stored in <see cref="HarborUiState.Panels" /> and
///     folded only by <see cref="PanelsReducer" />. Workspace data such as
///     panel cursors, directories, file trees and PR comments stays in
///     <see cref="HarborWorkspaceState" />.
/// </summary>
public sealed record PanelsUiState
{
    /// <summary>Empty panel view state.</summary>
    public static readonly PanelsUiState Empty = new();

    /// <summary>Todo-list filter.</summary>
    public PanelTodoFilter TodoFilter { get; init; } = PanelTodoFilter.All;

    /// <summary>True when the diagnostics panel shows errors only.</summary>
    public bool DiagnosticsErrorsOnly { get; init; }

    /// <summary>True when the diagnostics panel shows the selected issue detail.</summary>
    public bool DiagnosticsDetails { get; init; }

    /// <summary>Tools panel status filter.</summary>
    public PanelToolFilter ToolsFilter { get; init; } = PanelToolFilter.All;

    /// <summary>True when the tools panel shows the selected call detail.</summary>
    public bool ToolsDetails { get; init; }

    /// <summary>Scroll offset inside the tools call detail.</summary>
    public int ToolsDetailScroll { get; init; }

    /// <summary>Logs panel minimum level filter.</summary>
    public PanelLogFilter LogsFilter { get; init; } = PanelLogFilter.All;

    /// <summary>Scroll offset (rows from the newest entry) in the logs list.</summary>
    public int LogsOffset { get; init; }

    /// <summary>True when the logs panel expands the selected entry detail.</summary>
    public bool LogsDetails { get; init; }

    /// <summary>True while the diff-preview panel shows a full-diff detail view.</summary>
    public bool DiffDetailOpen { get; init; }

    /// <summary>Scroll offset inside the diff-preview detail view.</summary>
    public int DiffDetailScroll { get; init; }

    /// <summary>True when the focused PR comment card shows its code context.</summary>
    public bool PrCommentsExpanded { get; init; }

    /// <summary>Scroll offset in the terminal panel scrollback, 0 at the live tail.</summary>
    public int TerminalScroll { get; init; }
}
