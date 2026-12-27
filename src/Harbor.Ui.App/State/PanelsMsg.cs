namespace Harbor.Ui.App.State;

/// <summary>Builtin panel view-state messages folded into <see cref="HarborUiState.Panels" />.</summary>
public abstract record PanelsMsg
{
    /// <summary>Advance the todo-list filter to the next bucket.</summary>
    public sealed record CycleTodoFilter : PanelsMsg;

    /// <summary>Toggle the diagnostics errors-only filter.</summary>
    public sealed record ToggleDiagnosticsErrorsOnly : PanelsMsg;

    /// <summary>Toggle the diagnostics detail pane.</summary>
    public sealed record ToggleDiagnosticsDetails : PanelsMsg;

    /// <summary>Advance the tools status filter to the next bucket.</summary>
    public sealed record CycleToolsFilter : PanelsMsg;

    /// <summary>Toggle the tools detail pane.</summary>
    public sealed record ToggleToolsDetails : PanelsMsg;

    /// <summary>Set the tools detail scroll offset.</summary>
    /// <param name="Offset">New offset (clamped to ≥ 0).</param>
    public sealed record SetToolsDetailScroll(int Offset) : PanelsMsg;

    /// <summary>Advance the logs minimum-level filter to the next bucket.</summary>
    public sealed record CycleLogsFilter : PanelsMsg;

    /// <summary>Set the logs scroll offset.</summary>
    /// <param name="Offset">New offset (clamped to ≥ 0).</param>
    public sealed record SetLogsOffset(int Offset) : PanelsMsg;

    /// <summary>Toggle the logs detail pane.</summary>
    public sealed record ToggleLogsDetails : PanelsMsg;

    /// <summary>Clear the logs offset and detail pane after the buffer is cleared.</summary>
    public sealed record ClearLogsView : PanelsMsg;

    /// <summary>Set the diff-preview detail open flag and scroll offset.</summary>
    /// <param name="Open">Whether the detail view is open.</param>
    /// <param name="Scroll">Detail scroll offset (clamped to ≥ 0).</param>
    public sealed record SetDiffDetail(bool Open, int Scroll) : PanelsMsg;

    /// <summary>Toggle the PR comment code-context expansion.</summary>
    public sealed record TogglePrCommentsExpanded : PanelsMsg;

    /// <summary>Set the terminal panel scrollback offset.</summary>
    /// <param name="Scroll">New offset (clamped to ≥ 0).</param>
    public sealed record SetTerminalScroll(int Scroll) : PanelsMsg;
}
