namespace Harbor.Ui.App.State;

/// <summary>Pure reducer for <see cref="PanelsUiState" />.</summary>
public static class PanelsReducer
{
    /// <summary>Fold one panel view-state message into the slice.</summary>
    public static PanelsUiState Reduce(PanelsUiState state, PanelsMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);

        return msg switch
        {
            PanelsMsg.CycleTodoFilter => state with
            {
                TodoFilter = (PanelTodoFilter)(((int)state.TodoFilter + 1) % 4),
            },
            PanelsMsg.ToggleDiagnosticsErrorsOnly => state with
            {
                DiagnosticsErrorsOnly = !state.DiagnosticsErrorsOnly,
            },
            PanelsMsg.ToggleDiagnosticsDetails => state with
            {
                DiagnosticsDetails = !state.DiagnosticsDetails,
            },
            PanelsMsg.CycleToolsFilter => state with
            {
                ToolsFilter = (PanelToolFilter)(((int)state.ToolsFilter + 1) % 3),
                ToolsDetailScroll = 0,
            },
            PanelsMsg.ToggleToolsDetails => state with
            {
                ToolsDetails = !state.ToolsDetails,
                ToolsDetailScroll = 0,
            },
            PanelsMsg.SetToolsDetailScroll m => SetToolsDetailScroll(state, m.Offset),
            PanelsMsg.CycleLogsFilter => state with
            {
                LogsFilter = (PanelLogFilter)(((int)state.LogsFilter + 1) % 4),
                LogsOffset = 0,
            },
            PanelsMsg.SetLogsOffset m => SetLogsOffset(state, m.Offset),
            PanelsMsg.ToggleLogsDetails => state with
            {
                LogsDetails = !state.LogsDetails,
            },
            PanelsMsg.ClearLogsView => state with
            {
                LogsOffset = 0,
                LogsDetails = false,
            },
            PanelsMsg.SetDiffDetail m => state with
            {
                DiffDetailOpen = m.Open,
                DiffDetailScroll = Math.Max(0, m.Scroll),
            },
            PanelsMsg.TogglePrCommentsExpanded => state with
            {
                PrCommentsExpanded = !state.PrCommentsExpanded,
            },
            PanelsMsg.SetTerminalScroll m => SetTerminalScroll(state, m.Scroll),
            _ => state,
        };
    }

    private static PanelsUiState SetToolsDetailScroll(PanelsUiState state, int offset)
    {
        int next = Math.Max(0, offset);
        return state.ToolsDetailScroll == next ? state : state with { ToolsDetailScroll = next };
    }

    private static PanelsUiState SetLogsOffset(PanelsUiState state, int offset)
    {
        int next = Math.Max(0, offset);
        return state.LogsOffset == next ? state : state with { LogsOffset = next };
    }

    private static PanelsUiState SetTerminalScroll(PanelsUiState state, int scroll)
    {
        int next = Math.Max(0, scroll);
        return state.TerminalScroll == next ? state : state with { TerminalScroll = next };
    }
}
