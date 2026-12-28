using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Palette;

namespace Harbor.App.Cli.Tests;

[NotInParallel]
public class SettingsWindowRuntimeTests
{
    private sealed class InMemoryConfigStore : IConfigStore
    {
        public HarborConfig Current { get; set; } = HarborConfig.Default;

        public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Current));

        public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default)
        {
            Current = config;
            return Task.FromResult(Result.Success());
        }

        public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default)
        {
            Current = updater(Current);
            return Task.FromResult(Result.Success());
        }

        public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default) =>
            Task.FromResult(Result.Failure<string>("not set"));
    }

    private sealed class FixedProviderRegistry : IProviderRegistry
    {
        private readonly IReadOnlyList<ModelInfo> _models;
        private readonly ProviderId[] _providers;

        public FixedProviderRegistry(params ModelInfo[] models)
        {
            _models = models;
            _providers = models
                .Select(m => ProviderId.Create(m.ProviderId))
                .Distinct()
                .ToArray();
        }

        public IReadOnlyList<ProviderId> GetRegisteredProviderIds() => _providers;

        public Result<ILlmClient> GetClient(ProviderId providerId) =>
            Result.Failure<ILlmClient>("not used by settings tests");

        public Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(_models));

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(
            ProviderId providerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(
                _models.Where(m => string.Equals(m.ProviderId, providerId.Value, StringComparison.OrdinalIgnoreCase))
                    .ToArray()));

        public void Register(ProviderId providerId, Func<ILlmClient> factory)
        {
        }

        public Result Unregister(ProviderId providerId) => Result.Failure("not used by settings tests");
    }

    private static readonly ModelInfo ModelA = new(
        "model-a", "prov-a", "Model A", 200_000, 4096, false, false, true, Pricing.Unknown, "openai");
    private static readonly ModelInfo ModelB = new(
        "model-b", "prov-b", "Model B", 128_000, 4096, false, false, true, Pricing.Unknown, "openai");

    private static void TypeText(SettingsWindow window, string text)
    {
        foreach (char c in text)
        {
            _ = window.HandleKey(KeyEvent.Char(new Rune(c)));
        }
    }

    private static void Backspaces(SettingsWindow window, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        }
    }

    private static SettingsWindow OpenSettings(ReplTestRig rig)
    {
        rig.Runner.SettingsFlow.OpenSettings();
        return rig.Runner.SettingsFlow.Window;
    }

    [Test]
    public async Task SettingsWindow_ModelProviderAgentEditsPersistConfigAndUpdateRuntime()
    {
        var configStore = new InMemoryConfigStore();
        var providers = new FixedProviderRegistry(ModelA, ModelB);
        AgentDefinition code = TestAgents.AllowAll("model-a", "prov-a", "code");
        AgentDefinition plan = TestAgents.AllowAll("model-a", "prov-a", "plan");
        var agents = new FakeAgentRegistry(code, plan);
        Session initial = ReplTestRig.MakeSession("rig-session", "Rig", agent: "code", model: "model-a", provider: "prov-a");
        using var rig = ReplTestRig.Create(
            session: initial,
            configStore: configStore,
            providerRegistry: providers,
            agentRegistry: agents);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls: model

        // Model row opens the shared model picker; selection returns to the same row.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        for (int i = 0; i < 50 && rig.Runner.Overlays.ModelPicker.Overlay.State.Phase != ModelPickerPhase.Ready; i++)
        {
            await Task.Delay(10);
        }

        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(window.Editor.IsEditing).IsFalse();
        _ = rig.Runner.Overlays.ModelPicker.Overlay.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = rig.Runner.Overlays.ModelPicker.Overlay.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        for (int i = 0; i < 50 && configStore.Current.Provider != "prov-b"; i++)
        {
            await Task.Delay(10);
        }

        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.Visible).IsFalse();
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(0);
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(configStore.Current.Provider).IsEqualTo("prov-b");
        await Assert.That(configStore.Current.Model).IsEqualTo("prov-b/model-b");
        await Assert.That(rig.Runner.SessionModel.ProviderId).IsEqualTo("prov-b");
        await Assert.That(rig.Runner.SessionModel.Model).IsEqualTo("model-b");
        await Assert.That(rig.Status.Model).IsEqualTo("prov-b/model-b");
        await Assert.That(rig.Screen.Sidebar.State.Model).IsEqualTo("prov-b/model-b");
        await Assert.That(rig.Screen.Sidebar.State.ContextWindow).IsEqualTo(128_000);
        await Assert.That(rig.Runner._replStore.State.Chat.Model).IsEqualTo("model-b");
        await Assert.That(rig.Runner._replStore.State.Chat.Provider).IsEqualTo("prov-b");
        await Assert.That(rig.Agent.State.HasValue).IsTrue();
        await Assert.That(rig.Agent.State.Value.Agent.Model).IsEqualTo("model-b");
        await Assert.That(rig.Agent.State.Value.Agent.ProviderId).IsEqualTo("prov-b");

        // Provider edit: validates and re-qualifies the model under the new provider.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "prov-a");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));

        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(configStore.Current.Provider).IsEqualTo("prov-a");
        await Assert.That(configStore.Current.Model).IsEqualTo("prov-a/model-b");
        await Assert.That(rig.Runner.SessionModel.ProviderId).IsEqualTo("prov-a");
        await Assert.That(rig.Runner.SessionModel.Model).IsEqualTo("model-b");
        await Assert.That(rig.Status.Model).IsEqualTo("prov-a/model-b");
        await Assert.That(rig.Screen.Sidebar.State.Model).IsEqualTo("prov-a/model-b");
        await Assert.That(rig.Runner._replStore.State.Chat.Provider).IsEqualTo("prov-a");

        // Agent edit: validates against the registry, persists, and rebinds the live agent.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // agent
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // code -> plan
        await Assert.That(window.Editor.EditDraft).IsEqualTo("plan");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));

        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(configStore.Current.Agent).IsEqualTo("plan");
        await Assert.That(rig.Runner.SessionModel.Agent).IsEqualTo("plan");
        await Assert.That(rig.Screen.Sidebar.State.Agent).IsEqualTo("plan");
        await Assert.That(rig.Runner._replStore.State.Chat.AgentName).IsEqualTo("plan");
        await Assert.That(rig.Agent.State.HasValue).IsTrue();
        await Assert.That(rig.Agent.State.Value.Agent.Name.Value).IsEqualTo("plan");
    }

    [Test]
    public async Task SettingsWindow_InvalidAgentAndBusyAgentKeepEditingAndReportError()
    {
        var configStore = new InMemoryConfigStore();
        var providers = new FixedProviderRegistry(ModelA, ModelB);
        AgentDefinition code = TestAgents.AllowAll("model-a", "prov-a", "code");
        AgentDefinition plan = TestAgents.AllowAll("model-a", "prov-a", "plan");
        var agents = new FakeAgentRegistry(code, plan);
        Session initial = ReplTestRig.MakeSession("rig-session", "Rig", agent: "code", model: "model-a", provider: "prov-a");
        using var rig = ReplTestRig.Create(
            session: initial,
            configStore: configStore,
            providerRegistry: providers,
            agentRegistry: agents);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // agent
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "missing");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));

        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(configStore.Current.Agent).IsEqualTo("code");
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        await Assert.That(TestRender.Art(buffer)).Contains("missing");

        // Busy agent refuses the edit and keeps the old value.
        rig.TestAgent!.SetRunning(true);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(rig.Runner.SessionModel.Agent).IsEqualTo("code");
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        await Assert.That(TestRender.Art(buffer)).Contains("busy");
    }

    [Test]
    public async Task SettingsWindow_SidebarPresetsApplyLiveAndPersistConfig()
    {
        var configStore = new InMemoryConfigStore();
        using var rig = ReplTestRig.Create(
            configStore: configStore,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls (theme)
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // sidebarPreset

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // left -> right
        await Assert.That(configStore.Current.Settings.SidebarMode).IsEqualTo("always");
        await Assert.That(configStore.Current.Settings.SidebarSide).IsEqualTo("right");
        await Assert.That(configStore.Current.Settings.SessionsStyle).IsEqualTo("list");
        await Assert.That(configStore.Current.Settings.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ShellPreset).IsEqualTo("right");
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Always);
        await Assert.That(rig.Screen.Shell.Config.Side).IsEqualTo(SidebarSide.Right);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);
        await Assert.That(rig.Screen.ShellSidebar!.IsVisible).IsTrue();
        await Assert.That(rig.Screen.ShellSidebar.Rect.X).IsEqualTo(108 - ShellChromeConfig.DefaultWidth);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // right -> top
        await Assert.That(configStore.Current.Settings.SidebarMode).IsEqualTo("top");
        await Assert.That(configStore.Current.Settings.SessionsStyle).IsEqualTo("strip");
        // Presets keep the explicit global panel placement.
        await Assert.That(configStore.Current.Settings.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Top);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);
        await Assert.That(rig.Screen.ShellSidebar!.IsVisible).IsFalse();
        await Assert.That(rig.Screen.Header!.IsVisible).IsTrue();

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // top -> rail
        await Assert.That(configStore.Current.Settings.SidebarMode).IsEqualTo("rail");
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Rail);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);
        await Assert.That(rig.Screen.ShellSidebar!.IsVisible).IsTrue();
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(ShellChromeConfig.RailWidth);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // rail -> off
        await Assert.That(configStore.Current.Settings.SidebarMode).IsEqualTo("hidden");
        await Assert.That(configStore.Current.Settings.SessionsStyle).IsEqualTo("overlay");
        await Assert.That(configStore.Current.Settings.ShowSidebar).IsFalse();
        await Assert.That(configStore.Current.Settings.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Hidden);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);
        await Assert.That(rig.Screen.ShellSidebar!.IsVisible).IsFalse();
        await Assert.That(rig.Screen.Header!.IsVisible).IsTrue();

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // off -> left
        await Assert.That(configStore.Current.Settings.SidebarMode).IsEqualTo("always");
        await Assert.That(configStore.Current.Settings.SidebarSide).IsEqualTo("left");
        await Assert.That(configStore.Current.Settings.SessionsStyle).IsEqualTo("list");
        await Assert.That(configStore.Current.Settings.ShowSidebar).IsTrue();
        await Assert.That(configStore.Current.Settings.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Always);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);
        await Assert.That(rig.Screen.ShellSidebar!.IsVisible).IsTrue();
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(ShellChromeConfig.DefaultWidth);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Expanded);

        // Sidebar side is an explicit choice row right below the preset.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // sidebarSide
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // left -> right
        await Assert.That(configStore.Current.Settings.SidebarSide).IsEqualTo("right");
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ShellPreset).IsEqualTo("right");
        await Assert.That(rig.Screen.Shell.Config.Side).IsEqualTo(SidebarSide.Right);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);
        await Assert.That(rig.Screen.ShellSidebar.Rect.X).IsEqualTo(108 - 28);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // right -> left
        await Assert.That(configStore.Current.Settings.SidebarSide).IsEqualTo("left");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // sidebarWidth
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(configStore.Current.Settings.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth + SideBarLayout.ResizeStep);
    }

    [Test]
    public async Task SettingsWindow_PanelsCategory_EditsPersistAndApplyShellConfigLive()
    {
        var configStore = new InMemoryConfigStore();
        using var rig = ReplTestRig.Create(
            configStore: configStore,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        rig.Runner.Shell.Sync(108, 34);
        rig.Screen.Tree.Solve(108, 34);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Panels
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Panels");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls: placement
        await Assert.That(window.PanelPreviewLines[1]).IsEqualTo("108x34 [SID 28][CHAT 44][DOCK 36]");
        await Assert.That(window.PanelPreviewLines[2]).IsEqualTo("140x40 [SID 28][CHAT 72][DOCK 40]");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Right dock -> Full page
        await Assert.That(configStore.Current.Settings.PanelsPlacement).IsEqualTo("page");
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.Panels).IsEqualTo(ShellPanelsPlacement.Page);
        await Assert.That(rig.Screen.Shell.Config.Panels).IsEqualTo(ShellPanelsPlacement.Page);
        await Assert.That(window.PanelPreviewLines[1]).IsEqualTo("108x34 [SID 28][PAGE 80]");

        // Layout owns placement, panel side, and panel width; enable rows follow:
        // help, todo, diff, file-tree, token-breakdown, diagnostics, logs.
        for (int i = 0; i < 9; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Enable Logs
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // disable Logs
        await Assert.That(configStore.Current.Settings.DisabledPanels).IsEquivalentTo(new[] { "logs" });
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.IsPanelEnabled("logs")).IsFalse();
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.IsPanelEnabled("help")).IsTrue();

        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, new Rect(0, 0, 100, 34));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Preview (active panel)");
        await Assert.That(art).Contains("108x34 [SID 28][PAGE 80]");
    }

    private static KeyEvent Key(char c, KeyModifiers mods = KeyModifiers.None) =>
        new(KeyCode.Char, new Rune(c), mods, KeyEventType.Press, false);

    [Test]
    public async Task SettingsWindow_DisablingPanel_RemovesItEverywhereAndClosesActivePanel()
    {
        var configStore = new InMemoryConfigStore();
        using var rig = ReplTestRig.Create(
            configStore: configStore,
            cols: 140,
            rows: 40,
            shell: ShellChromeConfig.Default);
        rig.Runner.Shell.Sync(140, 40);
        rig.Screen.Tree.Solve(140, 40);
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        rig.Runner.Panels.SyncPanelDock();
        rig.Screen.Tree.Solve(140, 40);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Panels
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // placement
        for (int i = 0; i < 8; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Enable Diagnostics
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // disable
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.IsPanelEnabled("diagnostics")).IsFalse();
        await Assert.That(configStore.Current.Settings.DisabledPanels).IsEquivalentTo(new[] { "diagnostics" });
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("diagnostics")).IsFalse();
        rig.Runner.Panels.SyncPanelDock();
        rig.Screen.Tree.Solve(140, 40);
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsFalse();

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.FocusOnControls).IsFalse();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsFalse();

        // Disabled panel: absent from Ctrl+P, /panels, and inert on its old hotkey.
        rig.Runner.Commands.OpenCommandPalette();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "panel:diagnostics")).IsFalse();
        await Assert.That(rig.Runner._palette.State.Results.Count(i => i.Id.StartsWith(ReplCommandHost.PanelItemPrefix, StringComparison.Ordinal)))
            .IsEqualTo(9);
        rig.Runner._palette.Controller.Hide();
        await new Harbor.Tui.CellForge.Host.Commands.PanelsCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "diagnostics")).IsFalse();
        rig.Runner._palette.Controller.Hide();

        await rig.Runner.Input.HandleKeyAsync(Key('6', KeyModifiers.Alt), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.Values.Any(s => s != TuiPanelState.Hidden)).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();

        // Re-enabling restores palette visibility and the default shortcut.
        window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        for (int i = 0; i < 8; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // enable
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.IsPanelEnabled("diagnostics")).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("diagnostics")).IsTrue();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));

        rig.Runner.Commands.OpenCommandPalette();
        CommandItem diagnostics = rig.Runner._palette.State.Results.Single(i => i.Id == "panel:diagnostics");
        await Assert.That(diagnostics.Shortcut).IsEqualTo("Alt+6");
        rig.Runner._palette.Controller.Hide();

        await rig.Runner.Input.HandleKeyAsync(Key('6', KeyModifiers.Alt), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused);
    }

    [Test]
    public async Task SettingsWindow_RemappedShortcutIsEffectiveImmediately()
    {
        var configStore = new InMemoryConfigStore();
        using var rig = ReplTestRig.Create(
            configStore: configStore,
            cols: 140,
            rows: 40,
            shell: ShellChromeConfig.Default);
        rig.Runner.Shell.Sync(140, 40);
        rig.Screen.Tree.Solve(140, 40);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // placement
        for (int i = 0; i < 15; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Shortcut Diff Preview
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsCapturingShortcut).IsTrue();
        _ = window.HandleKey(KeyEvent.Char(new Rune('y'), KeyModifiers.Ctrl | KeyModifiers.Shift));
        await Assert.That(window.Editor.IsCapturingShortcut).IsFalse();
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ShortcutForPanel("diff-preview"))
            .IsEqualTo("Ctrl+Shift+Y");
        await Assert.That(configStore.Current.Settings.PanelShortcuts!["diff-preview"])
            .IsEqualTo("Ctrl+Shift+Y");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));

        // Old default does nothing; the new chord opens the panel immediately.
        await rig.Runner.Input.HandleKeyAsync(Key('3', KeyModifiers.Alt), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.Values.Any(s => s != TuiPanelState.Hidden)).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(
            Key('y', KeyModifiers.Ctrl | KeyModifiers.Shift),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diff-preview"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("diff-preview");
    }

    [Test]
    public async Task SettingsWindow_PlacementChangeReattachesActivePanelLive()
    {
        using var rig = ReplTestRig.Create(cols: 140, rows: 40, shell: ShellChromeConfig.Default);
        rig.Runner.Shell.Sync(140, 40);
        rig.Screen.Tree.Solve(140, 40);
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        rig.Runner.Panels.SyncPanelDock();
        rig.Screen.Tree.Solve(140, 40);
        await Assert.That(rig.Screen.Shell.PageActive).IsFalse();
        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.RightId);
        await Assert.That(dock.Rect.Width).IsEqualTo(40);

        SettingsWindow window = OpenSettings(rig);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // placement Right dock
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Right dock -> Full page
        await Assert.That(rig.Screen.Shell.Config.Panels).IsEqualTo(ShellPanelsPlacement.Page);
        await Assert.That(rig.Screen.Shell.PageActive).IsTrue();
        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Providers.Single().Id).IsEqualTo("diagnostics");
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("diagnostics");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Full page -> Right dock
        await Assert.That(rig.Screen.Shell.Config.Panels).IsEqualTo(ShellPanelsPlacement.Dock);
        await Assert.That(rig.Screen.Shell.PageActive).IsFalse();
        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.RightId);
    }
}
