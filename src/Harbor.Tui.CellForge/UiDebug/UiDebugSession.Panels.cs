using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.UiDebug;

public sealed partial class UiDebugSession
{
    private string ResolveRegisteredPanelId(string raw)
    {
        string trimmed = raw.Trim();
        foreach (IPanelProvider provider in _panels.Registry.All)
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

        _ = _panels.EnsureSeeded(_store);
        TuiPanelState state = _store.State.Ui.PanelStates.TryGetValue(id, out TuiPanelState known)
            ? known
            : TuiPanelState.Hidden;
        if (state == TuiPanelState.Hidden)
        {
            _ = DispatchMessage(new AppMsg.TogglePanel(id));
        }

        if (!_store.State.Ui.PanelStates.ContainsKey(id))
        {
            return Result.Failure($"panel '{id}' is not registered");
        }

        _ = DispatchMessage(new AppMsg.FocusPanel(id));
        return Result.Success();
    }

    private Result ApplyPanelClose(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            _ = DispatchMessage(new AppMsg.FocusPanel(null));
            return Result.Success();
        }

        string id = ResolveRegisteredPanelId(raw);
        if (id.Length == 0)
        {
            return Result.Failure($"unknown panel '{raw}'");
        }

        if (string.Equals(_store.State.Ui.FocusedPanelId, id, StringComparison.Ordinal))
        {
            _ = DispatchMessage(new AppMsg.FocusPanel(null));
        }

        TuiPanelState state = _store.State.Ui.PanelStates.TryGetValue(id, out TuiPanelState known)
            ? known
            : TuiPanelState.Hidden;
        if (state != TuiPanelState.Hidden)
        {
            _ = DispatchMessage(new AppMsg.TogglePanel(id));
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

        _ = DispatchMessage(new AppMsg.ResizePanel(id, delta));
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

        _ = DispatchMessage(new AppMsg.SetPanelDirectory(id, directory));
        return Result.Success();
    }

    private Result ApplyDemoSessions()
    {
        SessionId? active = null;
        Result<SessionId> parsed = SessionId.TryCreate(_activeSessionId);
        if (parsed.IsSuccess)
        {
            active = parsed.Value;
        }

        _ = DispatchMessage(new ChatAppMsg.SyncSessions(UiDebugFixtures.SessionInfos(_activeSessionId), active));
        return Result.Success();
    }

    private Result ApplyDemoDiagnostics()
    {
        _ = DispatchMessage(new ChatAppMsg.SyncDiagnostics(UiDebugFixtures.DiagnosticsIssues));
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

        if (!_settingsWindow.Visible)
        {
            _settingsWindow.Open();
        }

        _ = _settingsWindow.HandleKey(KeyEvent.Simple(KeyCode.Home));
        for (int i = 0; i < SettingsCatalog.CategoryTitles.Count && _settingsWindow.Editor.CategoryIndex < targetIndex; i++)
        {
            _ = _settingsWindow.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        return Result.Success();
    }

    private Result ApplySettingsSearchStep(UiDebugStep step)
    {
        string query = step.Text ?? step.Name ?? string.Empty;
        if (!_settingsWindow.Visible)
        {
            _settingsWindow.Open();
        }

        _ = _settingsWindow.HandleKey(KeyEvent.Char(new System.Text.Rune('/')));
        foreach (System.Text.Rune rune in query.EnumerateRunes())
        {
            _ = _settingsWindow.HandleKey(KeyEvent.Char(rune));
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

            _palette.Model.PushFrame(new PaletteFrame(title, step.Kind ?? string.Empty, commands));
        }
        else if (step.Options is { Count: > 0 } options)
        {
            var commands = new List<CommandItem>(options.Count);
            for (int i = 0; i < options.Count; i++)
            {
                commands.Add(new CommandItem("cmd-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), options[i]));
            }

            _palette.Model.Show(commands);
        }
        else
        {
            string mode = Normalize(step.Name ?? string.Empty);
            if (mode is "launcher" or "actions")
            {
                _palette.Model.ShowLauncherDefault();
            }
            else if (mode is "panels" or "panel")
            {
                _palette.Model.PushFrame(new PaletteFrame("Panels", "panels", BuildPanelPaletteItems(), PreserveOrder: true));
            }
            else if (mode is "keybindings" or "keys")
            {
                _palette.Model.PushFrame(new PaletteFrame("Keybindings", "keybindings", UiDebugKeybindings.BuildItems(), PreserveOrder: true));
            }
            else
            {
                _palette.Model.ShowDefaultCatalog();
            }
        }

        if (!string.IsNullOrWhiteSpace(step.Text))
        {
            string query = step.Text!;
            foreach (System.Text.Rune rune in query.EnumerateRunes())
            {
                _ = _palette.HandleKey(KeyEvent.Char(rune));
            }
        }

        return Result.Success();
    }

    private IReadOnlyList<CommandItem> BuildPanelPaletteItems()
    {
        UiSettings settings = _settingsController.Current;
        IReadOnlyList<IPanelProvider> providers = _panels.Registry.All;
        IPanelProvider? winner = PanelArbiter.ResolveActive(providers, _store.State);
        var items = new List<CommandItem>(providers.Count);
        for (int i = 0; i < providers.Count; i++)
        {
            IPanelProvider provider = providers[i];
            if (!settings.IsPanelEnabled(provider.Id))
            {
                continue;
            }

            bool open = winner is not null && string.Equals(winner.Id, provider.Id, StringComparison.Ordinal);
            TuiPanelState state = _store.State.Ui.PanelStates.TryGetValue(provider.Id, out TuiPanelState known)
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
        string state = Normalize(step.Name ?? step.Kind ?? string.Empty);
        _modelPicker.State.SetFavoriteProviders(["openrouter", "kilocode"]);
        if (state == "loading")
        {
            _modelPicker.ShowLoading(UiDebugFixtures.ModelProviders, _scenario.Provider, _scenario.Model);
        }
        else if (state is "error" or "failed")
        {
            _modelPicker.ShowError(
                string.IsNullOrWhiteSpace(step.Text) ? "catalogue request failed: timeout" : step.Text!,
                UiDebugFixtures.ModelProviders,
                _scenario.Provider,
                _scenario.Model);
        }
        else if (state == "empty")
        {
            _modelPicker.Show(Array.Empty<ModelPickerModel>(), UiDebugFixtures.ModelProviders, _scenario.Provider, _scenario.Model);
        }
        else
        {
            _modelPicker.Show(UiDebugFixtures.Models, UiDebugFixtures.ModelProviders, _scenario.Provider, _scenario.Model);
            if (!string.IsNullOrWhiteSpace(step.Text))
            {
                foreach (System.Text.Rune rune in step.Text!.EnumerateRunes())
                {
                    _ = _modelPicker.HandleKey(KeyEvent.Char(rune));
                }
            }
        }

        return Result.Success();
    }

    private Result ApplySessionPickerStep(UiDebugStep step)
    {
        string state = Normalize(step.Name ?? step.Kind ?? string.Empty);
        if (state == "loading")
        {
            _sessionPicker.ShowLoading();
        }
        else if (state is "error" or "failed")
        {
            _sessionPicker.ShowError(
                string.IsNullOrWhiteSpace(step.Text) ? "could not load sessions: storage unavailable" : step.Text!);
        }
        else if (state == "empty")
        {
            _sessionPicker.Show(Array.Empty<SessionPickerEntry>());
        }
        else if (state is "all" or "allprojects")
        {
            _sessionPicker.Show(UiDebugFixtures.SessionPickerEntries);
            _sessionPicker.State.ToggleScope();
        }
        else
        {
            _sessionPicker.Show(UiDebugFixtures.SessionPickerEntries);
            if (!string.IsNullOrWhiteSpace(step.Text) && state == "query")
            {
                _sessionPicker.State.SetQuery(step.Text!);
            }
            else if (!string.IsNullOrWhiteSpace(step.Text))
            {
                _sessionPicker.State.SetQuery(step.Text!);
            }
            else if (state == "preview")
            {
                _sessionPicker.HandleKey(KeyEvent.Simple(KeyCode.Right));
            }
        }

        return Result.Success();
    }

    private Result ApplyProviderAuthStep(UiDebugStep step)
    {
        string state = Normalize(step.Name ?? step.Kind ?? string.Empty);
        string providerId = step.Id ?? "anthropic";
        _providerAuth.Show(UiDebugFixtures.ProviderAuthProviders, providerId);
        if (state == "saved")
        {
            _providerAuth.StateMachine.CompleteSave(providerId, "sk-demo-1234567890abcdef");
        }
        else if (state is "error" or "failed")
        {
            _providerAuth.StateMachine.FailSave(string.IsNullOrWhiteSpace(step.Text) ? "invalid API key (401)" : step.Text!);
        }
        else if (state == "removeerror")
        {
            _providerAuth.StateMachine.FailRemove(providerId, string.IsNullOrWhiteSpace(step.Text) ? "could not remove stored key" : step.Text!);
        }

        return Result.Success();
    }

    private Result ApplyOverlayOpen(string raw)
    {
        string selector = raw.Trim();
        string key = Normalize(selector);
        if (key is "settings" or "settingswindow")
        {
            _palette.Model.Hide();
            _settingsWindow.Open();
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
            _contextBreakdown.Show(BuildContextBreakdownData(new UiDebugStep("context")));
            return Result.Success();
        }

        if (key is "filepicker" or "files")
        {
            _filePicker.Show(UiDebugFixtures.FilePickerItems);
            return Result.Success();
        }

        if (key is "palette" or "commandpalette")
        {
            _palette.Model.ShowDefaultCatalog();
            return Result.Success();
        }

        return Result.Failure($"unknown overlay '{raw}'");
    }

    private ContextBreakdownData BuildContextBreakdownData(UiDebugStep step)
    {
        int window = step.ContextWindow ?? (_scenario.ContextWindow > 0 ? _scenario.ContextWindow : 200_000);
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

    private void CloseHostOverlays()
    {
        _palette.Model.Hide();
        _settingsWindow.Close();
        _modelPicker.Hide();
        _sessionPicker.Hide();
        _providerAuth.Hide();
        _contextBreakdown.Hide();
        _filePicker.Hide();
    }

    private void SyncPanelDock()
    {
        IPanelProvider? preload = PanelArbiter.ResolveActive(_panels.Registry, _store.State);
        if (preload is not null
            && string.Equals(preload.Id, "file-tree", StringComparison.Ordinal))
        {
            _panelServices.FileTrees?.Request(
                preload.Id,
                _store.State.Ui.ResolvePanelDirectory(preload.Id),
                _store);
        }

        UiState state = _store.State;
        IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, state);
        if (active is not null && _screen.Shell.Mode != ChatScreenMode.Workspace && !_screen.Shell.SupportsShell)
        {
            _screen.Shell.SetMode(ChatScreenMode.Workspace);
            _screen.Shell.SetWelcomeSidebarHidden(false);
        }

        string signature = string.Empty;
        if (active is not null)
        {
            int size = state.Ui.PanelSizes.TryGetValue(active.Id, out int stored) && stored > 0
                ? stored
                : active.DefaultSize;
            signature = _screen.Shell.SupportsShell
                ? $"{active.Id}:{size}:{ShellChromeLayout.ResolvePanelsPlacement(_screen.Shell.Config, _cols)}:{_cols}:{_screen.Shell.Config.Width}"
                : $"{active.Id}:{size}";
        }

        if (!string.Equals(signature, _panelSignature, StringComparison.Ordinal))
        {
            ChatScreenPanelDock.AttachPanels(
                _screen,
                _panels.Registry,
                state,
                _panelServices,
                _cols,
                _rows);
            _panelSignature = signature;
        }
        else if (active is not null)
        {
            ChatScreenPanelDock.UpdatePanels(_screen, _panels.Registry, state, _panelServices);
        }
    }

    private void SyncHostOverlays(Rect viewport, Rect fullViewport)
    {
        if (_providerAuth.Visible)
        {
            _providerAuthLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_providerAuthLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(ProviderAuthOverlayLayer.LayerId);
        }

        if (_settingsWindow.Visible)
        {
            _settingsWindowLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_settingsWindowLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(SettingsWindowLayer.LayerId);
        }

        if (_modelPicker.Visible)
        {
            _modelPickerLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_modelPickerLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(ModelPickerOverlayLayer.LayerId);
        }

        if (_sessionPicker.Visible)
        {
            _sessionPickerLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_sessionPickerLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(SessionPickerOverlayLayer.LayerId);
        }

        if (_contextBreakdown.Visible)
        {
            _contextBreakdownLayer.Sync(viewport);
            _screen.Tree.Overlays.Push(_contextBreakdownLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(ContextBreakdownLayer.LayerId);
        }

        if (_filePicker.Visible)
        {
            _filePickerLayer.Sync(viewport);
            _screen.Tree.Overlays.Push(_filePickerLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(FilePickerOverlayLayer.LayerId);
        }
    }
}

/// <summary>Grouped keyboard reference shared by the Ctrl+P command and UI debug gallery.</summary>
public static class UiDebugKeybindings
{
    private static readonly (string Group, string Key, string Action)[] Rows =
    [
        ("Navigation", "Ctrl+P", "Open command palette"),
        ("Navigation", "Tab / Esc", "Cycle focus / close layer; quit when idle"),
        ("Navigation", "F2", "Toggle input/chat focus"),
        ("Navigation", "Ctrl+Alt+K", "Toggle which-key bindings"),
        ("Panels", "Ctrl+Shift+D", "Toggle active panel"),
        ("Panels", "Alt+1..9", "Toggle panel slot"),
        ("Panels", "Alt+T / Ctrl+`", "Toggle Tools / Terminal panels"),
        ("Panels", "Ctrl+Tab", "Cycle panel focus"),
        ("Panels", "F12", "Toggle logs panel"),
        ("Panels", "q / Esc", "Close focused panel; return focus to chat"),
        ("Panels", "Drag border", "Resize panel dock or sidebar; double-click sidebar border toggles rail"),
        ("Sessions", "Ctrl+N", "New session"),
        ("Sessions", "Ctrl+S", "Open sessions picker"),
        ("Sessions", "Ctrl+T / Ctrl+W", "Open / close tab"),
        ("Sessions", "Tab × / right-click", "Close a tab or open Close / Close others / Close all"),
        ("Models & Auth", "Ctrl+M", "Open model picker"),
        ("Models & Auth", "/providers", "Browse providers & set API keys"),
        ("Settings & App", "Ctrl+,", "Open settings"),
        ("Settings & App", "Ctrl+B / Ctrl+Shift+B", "Toggle left / right sidebar"),
        ("Settings & App", "?", "Toggle help panel"),
        ("Settings & App", "Ctrl+L", "Clear transcript"),
        ("Settings & App", "Ctrl+C", "Abort turn; twice idle quits"),
    ];

    /// <summary>Builds palette rows in keybinding reference order.</summary>
    public static IReadOnlyList<CommandItem> BuildItems()
    {
        var items = new List<CommandItem>(Rows.Length);
        foreach ((string group, string key, string action) in Rows)
        {
            items.Add(new CommandItem(group + ":" + key, key, action, string.Empty, group));
        }

        return items;
    }
}
