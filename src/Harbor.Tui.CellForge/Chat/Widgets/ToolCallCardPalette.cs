using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     CellForge palette mapping for <see cref="ToolCallState" /> (the semantic
///     lifecycle state lives in <c>Harbor.Ui.App.Streaming.ToolCallCardState</c>;
///     cell styles stay in the TUI adapter).
/// </summary>
internal static class ToolCallCardPalette
{
    internal static CellStyle StatusGlyphStyle(ToolCallState status) => status switch
    {
        ToolCallState.Pending or ToolCallState.Running => ChatPalette.ToolRunning,
        ToolCallState.Success => ChatPalette.ToolOk,
        ToolCallState.Error or ToolCallState.TimedOut => ChatPalette.ToolError,
        ToolCallState.Cancelled => ChatPalette.Dim,
        _ => throw ToolCallStateExtensions.Undeclared(status)
    };

    internal static CellStyle PillStyle(ToolCallState status) => status switch
    {
        ToolCallState.Pending or ToolCallState.Running => ChatPalette.ToolPillRunning,
        ToolCallState.Success => ChatPalette.ToolPillOk,
        ToolCallState.Error or ToolCallState.TimedOut => ChatPalette.ToolPillError,
        ToolCallState.Cancelled => ChatPalette.Dim,
        _ => throw ToolCallStateExtensions.Undeclared(status)
    };
}
