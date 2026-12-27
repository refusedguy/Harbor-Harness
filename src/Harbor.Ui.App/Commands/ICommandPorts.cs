using Harbor.Ipc;
using Harbor.Ui.App.Auth;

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

    /// <summary>Opens the grouped sessions picker; false when the host has no picker.</summary>
    Task<bool> OpenSessionPickerAsync(CancellationToken ct);

    /// <summary>True when this host owns the settings window.</summary>
    bool HasSettingsOverlay { get; }

    /// <summary>Opens the settings window (hides any palette first).</summary>
    void OpenSettings();

    /// <summary>True when this host owns the unified model picker.</summary>
    bool HasModelPicker { get; }

    /// <summary>Loads the catalogue and opens the unified model picker.</summary>
    Task OpenModelPickerAsync(CancellationToken ct);

    /// <summary>Opens the host's fallback model palette when no unified picker exists.</summary>
    Task ShowModelPaletteAsync(CancellationToken ct);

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

    /// <summary>Daemon-owned settings/auth client used by auth commands, or null when absent.</summary>
    IHarborSettingsClient? SettingsClient { get; }

    /// <summary>Static provider catalogue metadata supplied by the host.</summary>
    IReadOnlyList<ProviderAuthPreset> ProviderAuthPresets { get; }

    /// <summary>True when the host owns the master-detail provider auth modal.</summary>
    bool HasProviderAuthModal { get; }

    /// <summary>Opens the host's provider auth modal.</summary>
    Task OpenProviderAuthModalAsync(string? providerId, CancellationToken ct);

    /// <summary>Shows a host menu and invokes <paramref name="onCommit" /> with the chosen id.</summary>
    void ShowMenu(
        string title,
        string breadcrumb,
        IReadOnlyList<CommandMenuItem> items,
        Func<string, CancellationToken, Task> onCommit);

    /// <summary>Shows a host text-input frame and invokes <paramref name="onSubmit" /> with the text.</summary>
    void ShowPromptInput(
        string title,
        string breadcrumb,
        string placeholder,
        Func<string, CancellationToken, Task> onSubmit);

    /// <summary>Opens the interactive onboarding wizard.</summary>
    Task OpenOnboardingAsync(CancellationToken ct);

    /// <summary>Shows the read-only setup checklist overlay.</summary>
    void OpenSetupChecklist();
}
