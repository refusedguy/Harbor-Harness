using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     Behavior-only TUI adapter command (ADR-088 S1). All metadata lives in
///     <c>Harbor.Ui.App.Commands.SlashCommandCatalog</c>; this interface carries only
///     the interactive behavior for a command that needs the TUI adapter surface.
/// </summary>
internal interface ITuiCommand
{
    Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct);
}
