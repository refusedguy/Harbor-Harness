namespace Harbor.Ui.App.Commands;

/// <summary>
///     Host capability ports for renderer-neutral UI commands (ADR-088 S1).
///     A renderer adapter implements these actions and hands the implementation to
///     every command through <see cref="CommandContext.Ports" />; commands never
///     reach into a renderer, terminal or palette type directly.
/// </summary>
public interface ICommandPorts
{
    /// <summary>Opens the slash-command palette.</summary>
    void OpenSlashPalette();

    /// <summary>Toggles the vim editing layer.</summary>
    void ToggleVimMode();

    /// <summary>Cycles the active theme; false when the host has no theme controller.</summary>
    bool CycleTheme();

    /// <summary>Shows or hides the sidebar; false when the host has no shell chrome.</summary>
    bool ToggleSidebar();

    /// <summary>Triggers the mascot boop reaction; false when the host has no mascot.</summary>
    bool BoopMascot();

    /// <summary>Opens the queued-prompt dock; false when the host has no queue overlay.</summary>
    bool OpenQueueDock();

    /// <summary>Opens the context-window breakdown; false when the host has no context overlay.</summary>
    bool OpenContextBreakdown();

    /// <summary>Hands the terminal to the external editor; false when no editor is available.</summary>
    Task<bool> OpenExternalEditorAsync(CancellationToken ct);

    /// <summary>Hides any visible palette or picker.</summary>
    void HidePalette();

    /// <summary>True when this host owns the settings window.</summary>
    bool HasSettingsOverlay { get; }

    /// <summary>Opens the settings window (hides any palette first).</summary>
    void OpenSettings();

    /// <summary>Requests the interactive loop to quit with <paramref name="exitCode" />.</summary>
    void RequestQuit(int exitCode);

    /// <summary>Requests the host to repaint.</summary>
    void WakeUp();

    /// <summary>True when <paramref name="panelId" /> is registered in the host.</summary>
    bool HasPanel(string panelId);

    /// <summary>True when <paramref name="panelId" /> is enabled in the current settings.</summary>
    bool IsPanelEnabled(string panelId);

    /// <summary>Switches the active session.</summary>
    Task SwitchToSessionAsync(string sessionId, CancellationToken ct);
}
