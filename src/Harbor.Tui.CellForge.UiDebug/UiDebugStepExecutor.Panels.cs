using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Palette;
namespace Harbor.Tui.CellForge.UiDebug;

internal sealed partial class UiDebugStepExecutor
{
    private string ResolveRegisteredPanelId(string raw)
    {
        string trimmed = raw.Trim();
        foreach (IPanelProvider provider in _host.Panels.Registry.All)
        {
            if (string.Equals(provider.Id, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(provider.Title, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return provider.Id;
            }
        }

        return string.Empty;
    }

    private Result ApplyPanelOpen(string raw)
    {
        string id = ResolveRegisteredPanelId(raw);
        if (id.Length == 0)
        {
            return Result.Failure($"unknown panel '{raw}'");
        }

        _ = _host.Panels.EnsureSeeded(_host.Store);
        TuiPanelState state = _host.Store.State.Ui.PanelStates.TryGetValue(id, out TuiPanelState known)
            ? known
            : TuiPanelState.Hidden;
        if (state == TuiPanelState.Hidden)
        {
            _ = _host.DispatchMessage(new HarborAppMsg.TogglePanel(id));
        }

        if (!_host.Store.State.Ui.PanelStates.ContainsKey(id))
        {
            return Result.Failure($"panel '{id}' is not registered");
        }

        _ = _host.DispatchMessage(new HarborAppMsg.FocusPanel(id));
        return Result.Success();
    }

    private Result ApplyPanelClose(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            _ = _host.DispatchMessage(new HarborAppMsg.FocusPanel(null));
            return Result.Success();
        }

        string id = ResolveRegisteredPanelId(raw);
        if (id.Length == 0)
        {
            return Result.Failure($"unknown panel '{raw}'");
        }

        if (string.Equals(_host.Store.State.Ui.FocusedPanelId, id, StringComparison.Ordinal))
        {
            _ = _host.DispatchMessage(new HarborAppMsg.FocusPanel(null));
        }

        TuiPanelState state = _host.Store.State.Ui.PanelStates.TryGetValue(id, out TuiPanelState known)
            ? known
            : TuiPanelState.Hidden;
        if (state != TuiPanelState.Hidden)
        {
            _ = _host.DispatchMessage(new HarborAppMsg.TogglePanel(id));
        }

        return Result.Success();
    }

    private Result ApplyPanelResize(string raw, int delta)
    {
        string id = ResolveRegisteredPanelId(raw);
        if (id.Length == 0)
        {
            return Result.Failure($"unknown panel '{raw}'");
        }

        _ = _host.DispatchMessage(new HarborAppMsg.ResizePanel(id, delta));
        return Result.Success();
    }

    private Result ApplyPanelDirectory(string rawId, string directory)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return Result.Failure("panelDir requires 'name'");
        }

        string id = ResolveRegisteredPanelId(rawId);
        if (id.Length == 0)
        {
            return Result.Failure($"unknown panel '{rawId}'");
        }

        _ = _host.DispatchMessage(new HarborAppMsg.SetPanelDirectory(id, directory));
        return Result.Success();
    }

    private Result ApplyDemoSessions()
    {
        SessionId? active = null;
        Result<SessionId> parsed = SessionId.TryCreate(_host.ActiveSessionId);
        if (parsed.IsSuccess)
        {
            active = parsed.Value;
        }

        _ = _host.DispatchMessage(new HarborAppMsg.SyncSessions(UiDebugFixtures.SessionInfos(_host.ActiveSessionId), active));
        return Result.Success();
    }

    private Result ApplyDemoDiagnostics()
    {
        _ = _host.DispatchMessage(new HarborAppMsg.SyncDiagnostics(UiDebugFixtures.DiagnosticsIssues));
        return Result.Success();
    }

    private Result ApplySettingsCategoryStep(UiDebugStep step)
    {
        string target = (step.Name ?? step.Text ?? string.Empty).Trim();
        if (target.Length == 0)
        {
            return Result.Failure("settingsCategory requires 'name'");
        }

        int targetIndex = -1;
        for (int i = 0; i < SettingsCatalog.CategoryTitles.Count; i++)
        {
            if (string.Equals(SettingsCatalog.CategoryTitles[i], target, StringComparison.OrdinalIgnoreCase))
            {
                targetIndex = i;
                break;
            }
        }

        if (targetIndex < 0)
        {
            return Result.Failure($"unknown settings category '{target}'");
        }

        if (!_host.SettingsWindow.Visible)
        {
            _host.SettingsWindow.Open();
        }

        _ = _host.SettingsWindow.HandleKey(KeyEvent.Simple(KeyCode.Home));
        for (int i = 0; i < SettingsCatalog.CategoryTitles.Count && _host.SettingsWindow.Editor.CategoryIndex < targetIndex; i++)
        {
            _ = _host.SettingsWindow.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        return Result.Success();
    }

    private Result ApplySettingsSearchStep(UiDebugStep step)
    {
        string query = step.Text ?? step.Name ?? string.Empty;
        if (!_host.SettingsWindow.Visible)
        {
            _host.SettingsWindow.Open();
        }

        _ = _host.SettingsWindow.HandleKey(KeyEvent.Char(new System.Text.Rune('/')));
        foreach (System.Text.Rune rune in query.EnumerateRunes())
        {
            _ = _host.SettingsWindow.HandleKey(KeyEvent.Char(rune));
        }

        return Result.Success();
    }

    private Result ApplyPaletteOpen(UiDebugStep step)
    {
        string title = string.IsNullOrWhiteSpace(step.Title) ? "Commands" : step.Title!;
        if (step.PaletteItems is { Count: > 0 } supplied)
        {
            var commands = new List<CommandItem>(supplied.Count);
            for (int i = 0; i < supplied.Count; i++)
            {
                UiDebugPaletteItem item = supplied[i];
                commands.Add(new CommandItem(
                    item.Id ?? "item-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    item.Title,
                    item.Detail ?? string.Empty,
                    item.Shortcut ?? string.Empty,
                    item.Group ?? string.Empty));
            }

            _host.PaletteController.PushFrame(new PaletteFrame(title, step.Kind ?? string.Empty, commands));
        }
        else if (step.Options is { Count: > 0 } options)
        {
            var commands = new List<CommandItem>(options.Count);
            for (int i = 0; i < options.Count; i++)
            {
                commands.Add(new CommandItem("cmd-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), options[i]));
            }

            _host.PaletteController.Show(commands);
        }
        else
        {
            string mode = UiDebugStepParser.Normalize(step.Name ?? string.Empty);
            if (mode is "launcher" or "actions")
            {
                _host.PaletteController.ShowLauncherDefault();
            }
            else if (mode is "panels" or "panel")
            {
                _host.PaletteController.PushFrame(new PaletteFrame("Panels", "panels", BuildPanelPaletteItems(), PreserveOrder: true));
            }
            else if (mode is "keybindings" or "keys")
            {
                _host.PaletteController.PushFrame(new PaletteFrame("Keybindings", "keybindings", KeybindingsCatalog.BuildItems(), PreserveOrder: true));
            }
            else
            {
                _host.PaletteController.ShowDefaultCatalog();
            }
        }

        if (!string.IsNullOrWhiteSpace(step.Text))
        {
            string query = step.Text!;
            foreach (System.Text.Rune rune in query.EnumerateRunes())
            {
                _ = _host.Palette.HandleKey(KeyEvent.Char(rune));
            }
        }

        return Result.Success();
    }

    private IReadOnlyList<CommandItem> BuildPanelPaletteItems()
    {
        UiSettings settings = _host.SettingsController.Current;
        IReadOnlyList<IPanelProvider> providers = _host.Panels.Registry.All;
        IPanelProvider? winner = PanelArbiter.ResolveActive(providers, _host.Store.State);
        var items = new List<CommandItem>(providers.Count);
        for (int i = 0; i < providers.Count; i++)
        {
            IPanelProvider provider = providers[i];
            if (!settings.IsPanelEnabled(provider.Id))
            {
                continue;
            }

            bool open = winner is not null && string.Equals(winner.Id, provider.Id, StringComparison.Ordinal);
            TuiPanelState state = _host.Store.State.Ui.PanelStates.TryGetValue(provider.Id, out TuiPanelState known)
                ? known
                : TuiPanelState.Hidden;
            string status = open ? "● open" : "○ closed";
            string focus = open && state == TuiPanelState.Focused ? " · focused" : string.Empty;
            items.Add(new CommandItem(
                "panel:" + provider.Id,
                provider.Title,
                provider.Id + " · " + status + focus,
                settings.ShortcutForPanel(provider.Id),
                "Panels"));
        }

        return items;
    }

    private Result ApplyModelPickerStep(UiDebugStep step)
    {
        string state = UiDebugStepParser.Normalize(step.Name ?? step.Kind ?? string.Empty);
        ModelPickerController controller = _host.ModelPickerController;
        controller.SetFavoriteProviders(["openrouter", "kilocode"]);
        if (state == "loading")
        {
            controller.ShowLoading(UiDebugFixtures.ModelProviders, _host.Scenario.Provider, _host.Scenario.Model);
        }
        else if (state is "error" or "failed")
        {
            controller.ShowError(
                string.IsNullOrWhiteSpace(step.Text) ? "catalogue request failed: timeout" : step.Text!,
                UiDebugFixtures.ModelProviders,
                _host.Scenario.Provider,
                _host.Scenario.Model);
        }
        else if (state == "empty")
        {
            controller.Show(Array.Empty<ModelPickerModel>(), UiDebugFixtures.ModelProviders, _host.Scenario.Provider, _host.Scenario.Model);
        }
        else
        {
            controller.Show(UiDebugFixtures.Models, UiDebugFixtures.ModelProviders, _host.Scenario.Provider, _host.Scenario.Model);
            if (!string.IsNullOrWhiteSpace(step.Text))
            {
                foreach (System.Text.Rune rune in step.Text!.EnumerateRunes())
                {
                    _ = _host.ModelPicker.HandleKey(KeyEvent.Char(rune));
                }
            }
        }

        return Result.Success();
    }

    private Result ApplySessionPickerStep(UiDebugStep step)
    {
        string state = UiDebugStepParser.Normalize(step.Name ?? step.Kind ?? string.Empty);
        if (state == "loading")
        {
            _host.SessionPicker.ShowLoading();
        }
        else if (state is "error" or "failed")
        {
            _host.SessionPicker.ShowError(
                string.IsNullOrWhiteSpace(step.Text) ? "could not load sessions: storage unavailable" : step.Text!);
        }
        else if (state == "empty")
        {
            _host.SessionPicker.Show(Array.Empty<SessionPickerEntry>());
        }
        else if (state is "all" or "allprojects")
        {
            _host.SessionPicker.Show(UiDebugFixtures.SessionPickerEntries);
            _host.SessionPicker.State.ToggleScope();
        }
        else
        {
            _host.SessionPicker.Show(UiDebugFixtures.SessionPickerEntries);
            if (!string.IsNullOrWhiteSpace(step.Text) && state == "query")
            {
                _host.SessionPicker.State.SetQuery(step.Text!);
            }
            else if (!string.IsNullOrWhiteSpace(step.Text))
            {
                _host.SessionPicker.State.SetQuery(step.Text!);
            }
            else if (state == "preview")
            {
                _host.SessionPicker.HandleKey(KeyEvent.Simple(KeyCode.Right));
            }
        }

        return Result.Success();
    }

    private Result ApplyProviderAuthStep(UiDebugStep step)
    {
        string state = UiDebugStepParser.Normalize(step.Name ?? step.Kind ?? string.Empty);
        string providerId = step.Id ?? "anthropic";
        _host.ProviderAuth.Show(UiDebugFixtures.ProviderAuthProviders, providerId);
        if (state == "saved")
        {
            _host.ProviderAuthController.CompleteSave(providerId, Harbor.Ui.App.Auth.ProviderKeyFingerprint.FromKey("sk-demo-1234567890abcdef"));
        }
        else if (state is "error" or "failed")
        {
            _host.ProviderAuthController.FailSave(string.IsNullOrWhiteSpace(step.Text) ? "invalid API key (401)" : step.Text!);
        }
        else if (state == "removeerror")
        {
            _host.ProviderAuthController.FailRemove(providerId, string.IsNullOrWhiteSpace(step.Text) ? "could not remove stored key" : step.Text!);
        }

        return Result.Success();
    }

    private Result ApplyOverlayOpen(string raw)
    {
        string selector = raw.Trim();
        string key = UiDebugStepParser.Normalize(selector);
        if (key is "settings" or "settingswindow")
        {
            _host.PaletteController.Hide();
            _host.SettingsWindow.Open();
            return Result.Success();
        }

        if (key is "modelpicker" or "models" or "model")
        {
            return ApplyModelPickerStep(new UiDebugStep("modelpicker"));
        }

        if (key is "sessionpicker" or "sessions" or "sessionspicker")
        {
            return ApplySessionPickerStep(new UiDebugStep("sessionpicker"));
        }

        if (key is "providerauth" or "providers" or "auth")
        {
            return ApplyProviderAuthStep(new UiDebugStep("providerauth"));
        }

        if (key is "context" or "contextbreakdown")
        {
            _host.ContextBreakdown.Show(BuildContextBreakdownData(new UiDebugStep("context")));
            return Result.Success();
        }

        if (key is "filepicker" or "files")
        {
            _host.FilePicker.Show(UiDebugFixtures.FilePickerItems);
            return Result.Success();
        }

        if (key is "palette" or "commandpalette")
        {
            _host.PaletteController.ShowDefaultCatalog();
            return Result.Success();
        }

        return Result.Failure($"unknown overlay '{raw}'");
    }

    private ContextBreakdownData BuildContextBreakdownData(UiDebugStep step)
    {
        int window = step.ContextWindow ?? (_host.Scenario.ContextWindow > 0 ? _host.Scenario.ContextWindow : 200_000);
        int used = step.ContextTokens ?? Math.Max(1, window * 42 / 100);
        return new ContextBreakdownData(
            used,
            window,
            step.InputTokens ?? 18_420,
            step.OutputTokens ?? 4_260,
            step.CacheRead ?? 9_300,
            step.CacheWrite ?? 1_200,
            (decimal)(step.CostUsd ?? 0.42),
            42,
            IsCostUnpriced: false);
    }
}
