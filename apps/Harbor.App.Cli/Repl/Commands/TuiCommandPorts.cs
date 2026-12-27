using Harbor.Ui.App.Commands;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     TUI adapter implementation of <see cref="ICommandPorts" />. Every method
///     forwards to the CellForge runner or one of its focused collaborators; a
///     host without a capability reports <see langword="false" /> so the app
///     command renders its documented unavailable line.
/// </summary>
internal sealed class TuiCommandPorts(ITuiCommandSurface host) : ICommandPorts
{
    public void OpenSlashPalette() => host.OpenSlashPalette();

    public void ToggleVimMode() => host.ToggleVimMode();

    public bool CycleTheme()
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        runner.SettingsFlow.CycleTheme();
        return true;
    }

    public bool ToggleSidebar()
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        runner.Shell.ToggleSidebar();
        return true;
    }

    public bool BoopMascot()
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        runner.BoopCommand();
        return true;
    }

    public bool OpenQueueDock()
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        runner.Overlays.QueuedDock.Open();
        return true;
    }

    public bool OpenContextBreakdown()
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        runner.Overlays.ContextBreakdown.Open();
        return true;
    }

    public async Task<bool> OpenExternalEditorAsync(CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        await runner.OpenExternalEditorAsync(ct).ConfigureAwait(false);
        return true;
    }

    public void HidePalette() => host.Palette.Model.Hide();

    public bool HasSettingsOverlay => host.HasSettingsOverlay;

    public void OpenSettings() => host.OpenSettings();

    public void RequestQuit(int exitCode) => host.RequestQuit(exitCode);

    public void WakeUp() => host.WakeUp();

    public bool HasPanel(string panelId) => host.PanelRegistry?.Get(panelId) is not null;

    public bool IsPanelEnabled(string panelId) =>
        host is CellForgeReplRunner runner ? runner.Panels.IsPanelEnabled(panelId) : true;

    public Task SwitchToSessionAsync(string sessionId, CancellationToken ct) =>
        host.SwitchToSessionAsync(sessionId, ct);
}
