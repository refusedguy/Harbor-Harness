using Harbor.Ipc;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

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

    public void HidePalette() => host.Palette.Hide();

    public Task<bool> OpenSessionPickerAsync(CancellationToken ct) =>
        ReplSessionSwitch.ShowSwitchListAsync(host, ct);

    public bool HasSettingsOverlay => host.HasSettingsOverlay;

    public void OpenSettings() => host.OpenSettings();

    public bool HasModelPicker => host.HasModelPicker;

    public Task OpenModelPickerAsync(CancellationToken ct) => host.OpenModelPickerAsync(ct);

    public Task ShowModelPaletteAsync(CancellationToken ct) => TuiModelPalette.ShowAsync(host, ct);

    public void RequestQuit(int exitCode) => host.RequestQuit(exitCode);

    public void WakeUp() => host.WakeUp();

    public bool HasPanel(string panelId) => host.PanelRegistry?.Get(panelId) is not null;

    public bool IsPanelEnabled(string panelId) =>
        host is CellForgeReplRunner runner ? runner.Panels.IsPanelEnabled(panelId) : true;

    public Task SwitchToSessionAsync(string sessionId, CancellationToken ct) =>
        host.SwitchToSessionAsync(sessionId, ct);

    public IHarborSettingsClient? SettingsClient =>
        host.Ports.ClientHost.Client as IHarborSettingsClient;

    public IReadOnlyList<ProviderAuthPreset> ProviderAuthPresets
    {
        get
        {
            IReadOnlyList<ReplProviderPreset> source = host.Catalog.Presets;
            var presets = new List<ProviderAuthPreset>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                ReplProviderPreset preset = source[i];
                presets.Add(new ProviderAuthPreset(
                    preset.Id,
                    preset.DisplayName,
                    preset.Description,
                    preset.RequiresApiKey,
                    preset.KeyPageUrl,
                    preset.SetupHint));
            }

            return presets;
        }
    }

    public bool HasProviderAuthModal => host.HasProviderAuthModal;

    public Task OpenProviderAuthModalAsync(string? providerId, CancellationToken ct) =>
        host.OpenProviderAuthAsync(providerId, ct);

    public void ShowMenu(
        string title,
        string breadcrumb,
        IReadOnlyList<CommandMenuItem> items,
        Func<string, CancellationToken, Task> onCommit)
    {
        var frameItems = new List<CommandItem>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            CommandMenuItem item = items[i];
            frameItems.Add(new CommandItem(item.Id, item.Title, item.Detail, item.Shortcut, item.Group));
        }

        host.Palette.PushFrame(new PaletteFrame(
            title,
            breadcrumb,
            frameItems),
            onCommitAsync: (item, frameCt) => onCommit(item.Id, frameCt));
    }

    public void ShowPromptInput(
        string title,
        string breadcrumb,
        string placeholder,
        Func<string, CancellationToken, Task> onSubmit)
    {
        host.Palette.PushFrame(new PaletteFrame(
            title,
            breadcrumb,
            [],
            IsInput: true,
            InputPlaceholder: placeholder),
            onInputSubmitAsync: (text, frameCt) => onSubmit(text, frameCt));
    }

    public Task OpenOnboardingAsync(CancellationToken ct) =>
        host is CellForgeReplRunner runner
            ? runner.Onboarding.OpenAsync(ct)
            : Task.CompletedTask;

    public void OpenSetupChecklist() => host.Screen.SetupChecklist.Show();
}
