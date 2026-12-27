using Harbor.Ui.App.Commands;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     TUI adapter implementation of <see cref="ICommandPorts" />. Every method
///     forwards to the CellForge runner or one of its focused collaborators.
/// </summary>
internal sealed class TuiCommandPorts(CellForgeReplRunner host) : ICommandPorts
{
    public void OpenSlashPalette() => host.Commands.OpenSlashPalette();

    public void ToggleVimMode() => host.Commands.ToggleVimMode();

    public bool CycleTheme()
    {
        host.SettingsFlow.CycleTheme();
        return true;
    }

    public bool ToggleSidebar()
    {
        host.Shell.ToggleSidebar();
        return true;
    }

    public bool BoopMascot()
    {
        host.BoopCommand();
        return true;
    }

    public bool OpenQueueDock()
    {
        host.Overlays.QueuedDock.Open();
        return true;
    }

    public bool OpenContextBreakdown()
    {
        host.Overlays.ContextBreakdown.Open();
        return true;
    }

    public async Task<bool> OpenExternalEditorAsync(CancellationToken ct)
    {
        await host.OpenExternalEditorAsync(ct).ConfigureAwait(false);
        return true;
    }

    public void HidePalette() => host.Palette.Model.Hide();

    public void RequestQuit(int exitCode) => host.RequestQuitForCommands(exitCode);

    public void WakeUp() => ((ITuiCommandSurface)host).WakeUp();

    public bool HasPanel(string panelId) => host.Panels.Registry?.Get(panelId) is not null;

    public bool IsPanelEnabled(string panelId) => host.Panels.IsPanelEnabled(panelId);

    public Task SwitchToSessionAsync(string sessionId, CancellationToken ct) =>
        host.Sessions.SwitchToSessionAsync(sessionId, ct);
}
