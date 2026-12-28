using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     Connects the app-owned command palette controller to the CellForge host:
///     semantic root/slash/panel commits run through the TUI command surface,
///     while frame-local menu/input continuations stay registered on the
///     controller by the TUI command adapter.
/// </summary>
internal sealed class TuiPaletteActionPort(ITuiCommandSurface host) : ICommandPaletteActionPort
{
    public Task ExecuteCommitAsync(string actionId, CommandItem item, CancellationToken ct) =>
        string.Equals(actionId, CommandPaletteActions.ExecuteItem, StringComparison.Ordinal)
            ? host.ExecutePaletteItemAsync(item, ct)
            : Task.CompletedTask;

    public Task ExecuteInputAsync(string actionId, string value, CancellationToken ct) => Task.CompletedTask;
}
