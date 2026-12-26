using CSharpFunctionalExtensions;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Diagnostics;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP3b: <see cref="ReplPanelCoordinator" /> owns the panel registry/services,
///     enabled-set seeding, per-panel shortcut toggles, live enable/disable
///     application, shell dock attachment sync and late provider refresh moved
///     out of <see cref="CellForgeReplRunner" />.
/// </summary>
public class ReplPanelCoordinatorTests
{
    [Test]
    public async Task RegistryAndServices_AreBuiltLazily_AndWiredToHostDependencies()
    {
        var store = new MemorySessionStore();
        var loader = new StubFileTreeLoader();
        var diagnostics = new InMemoryDiagnosticsPanel();
        var gateway = new StubPanelSessions();
        using var rig = ReplTestRig.Create(
            shell: ShellChromeConfig.Default,
            sessionStore: store,
            fileTrees: loader,
            diagnostics: diagnostics,
            panelSessions: gateway);

        ReplPanelCoordinator coordinator = rig.Runner.Panels;
        await Assert.That(coordinator.Services).IsNull()
            .Because("constructing the coordinator stays lazy until the registry is first requested");

        _ = coordinator.Registry;

        PanelServices? services = coordinator.Services;
        await Assert.That(services).IsNotNull();
        await Assert.That(services!.Store).IsSameReferenceAs(rig.Runner._replStore);
        await Assert.That(services.PanelRegistry).IsSameReferenceAs(coordinator.Registry);
        await Assert.That(services.FileTrees).IsSameReferenceAs(loader);
        await Assert.That(services.Diagnostics).IsSameReferenceAs(diagnostics);
        await Assert.That(services.SessionStore).IsSameReferenceAs(store);
        await Assert.That(services.Sessions).IsSameReferenceAs(gateway);
        await Assert.That(services.Git).IsNull();

        string[] ids = coordinator.Registry.All.Select(p => p.Id).ToArray();
        await Assert.That(ids).Contains("help");
        await Assert.That(ids).Contains("terminal");
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("help")).IsTrue();
    }

    [Test]
    public async Task PersistedSettings_SeedEnabledPanels_AndFilterPaletteAndShortcuts()
    {
        var configStore = new PersistedConfigStore();
        configStore.Current.Settings = UserSettings.Default with
        {
            DisabledPanels = new List<string> { "logs" },
            PanelShortcuts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["diff-preview"] = "Ctrl+Shift+Y",
            },
        };
        using var rig = ReplTestRig.Create(
            configStore: configStore,
            cols: 140,
            rows: 40,
            shell: ShellChromeConfig.Default);

        ReplPanelCoordinator coordinator = rig.Runner.Panels;
        _ = coordinator.Registry;

        await Assert.That(coordinator.IsPanelEnabled("logs")).IsFalse();
        await Assert.That(coordinator.Registry.Get("logs")).IsNotNull();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("logs")).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("help")).IsTrue();
        await Assert.That(coordinator.Services!.Sessions is ReplPanelSessionGateway).IsTrue();

        rig.Runner.Commands.OpenCommandPalette();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "panel:logs")).IsFalse();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "panel:help")).IsTrue();
        rig.Runner._palette.Hide();

        await Assert.That(coordinator.TryTogglePanelShortcut(UiKey.ForChar('3', KeyModifierSet.Alt))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diff-preview"])
            .IsEqualTo(TuiPanelState.Hidden)
            .Because("the remapped default chord is swallowed without opening the panel");

        await Assert.That(coordinator.TryTogglePanelShortcut(
            UiKey.ForChar('y', KeyModifierSet.Ctrl | KeyModifierSet.Shift))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diff-preview"])
            .IsEqualTo(TuiPanelState.Focused);
    }

    [Test]
    public async Task DisablingActivePanel_ClosesItClearsFocusAndHint_AndReenablingReseeds()
    {
        using var rig = ReplTestRig.Create(cols: 140, rows: 40, shell: ShellChromeConfig.Default);
        rig.Runner.SyncShellChrome(140, 40);
        rig.Screen.Tree.Solve(140, 40);
        ReplPanelCoordinator coordinator = rig.Runner.Panels;
        _ = coordinator.Registry;

        coordinator.OpenShellPanel("diagnostics", toggle: false);
        coordinator.SyncPanelDock();
        rig.Screen.Tree.Solve(140, 40);
        await Assert.That(coordinator.ShellPanelFocused).IsTrue();
        await Assert.That(coordinator.HasActivePanel).IsTrue();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsTrue();

        _ = rig.Runner.Settings.Controller.Update(
            rig.Runner.Settings.Controller.Current.WithPanelEnabled("diagnostics", false));

        await Assert.That(coordinator.IsPanelEnabled("diagnostics")).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("diagnostics")).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(coordinator.ShellPanelFocused).IsFalse();
        await Assert.That(coordinator.HasActivePanel).IsFalse();
        await Assert.That(rig.Runner._shellHint).Contains("Panel disabled: Diagnostics");
        rig.Screen.Tree.Solve(140, 40);
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();

        await Assert.That(coordinator.TryTogglePanelShortcut(UiKey.ForChar('6', KeyModifierSet.Alt))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("diagnostics")).IsFalse();

        _ = rig.Runner.Settings.Controller.Update(
            rig.Runner.Settings.Controller.Current.WithPanelEnabled("diagnostics", true));
        await Assert.That(coordinator.IsPanelEnabled("diagnostics")).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("diagnostics")).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task ShortcutToggle_OpensAndClosesFocusedPanel_AndSwallowsUnboundAltDigits()
    {
        using var rig = ReplTestRig.Create(cols: 140, rows: 40, shell: ShellChromeConfig.Default);
        rig.Runner.SyncShellChrome(140, 40);
        rig.Screen.Tree.Solve(140, 40);
        ReplPanelCoordinator coordinator = rig.Runner.Panels;
        _ = coordinator.Registry;

        await Assert.That(coordinator.TryTogglePanelShortcut(UiKey.ForChar('6', KeyModifierSet.Alt))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(coordinator.ShellPanelFocused).IsTrue();

        await Assert.That(coordinator.TryTogglePanelShortcut(UiKey.ForChar('6', KeyModifierSet.Alt))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(coordinator.ShellPanelFocused).IsFalse();

        await Assert.That(coordinator.TryTogglePanelShortcut(UiKey.ForChar('9', KeyModifierSet.Alt))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.Values.Any(s => s != TuiPanelState.Hidden))
            .IsFalse();
    }

    [Test]
    public async Task DockSync_OpensClosesAndReattachesOnLiveSideAndWidthSettings()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        rig.Runner.SyncShellChrome(cols, rows);
        rig.Screen.Tree.Solve(cols, rows);
        ReplPanelCoordinator coordinator = rig.Runner.Panels;
        _ = coordinator.Registry;

        coordinator.SyncShellPanelDockIfNeeded(cols, rows);
        coordinator.OpenShellPanel("diagnostics", toggle: false);
        coordinator.SyncPanelDock();
        rig.Screen.Tree.Solve(cols, rows);

        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.RightId);
        await Assert.That(dock.Rect.Width).IsEqualTo(40);

        _ = rig.Runner.Settings.Controller.Update(
            rig.Runner.Settings.Controller.Current with { PanelSide = SidebarSide.Left, PanelWidth = 48 });
        rig.Screen.Tree.Solve(cols, rows);

        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.LeftId);
        await Assert.That(dock.Placement).IsEqualTo(TuiPanelPlacement.Left);
        await Assert.That(dock.Rect.Width).IsEqualTo(48);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("diagnostics");

        coordinator.ToggleShellDockPanel();
        rig.Screen.Tree.Solve(cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
    }

    [Test]
    public async Task RefreshPanelsFromRegistry_AddsLateExternalProvider_AndRefreshesPalette()
    {
        var external = new PanelRegistry();
        using var rig = ReplTestRig.Create(panelRegistry: external, shell: ShellChromeConfig.Default);
        ReplPanelCoordinator coordinator = rig.Runner.Panels;
        _ = coordinator.Registry;

        await Assert.That(coordinator.Registry.Get("late-panel")).IsNull();
        rig.Runner.Commands.OpenCommandPalette();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "panel:late-panel")).IsFalse();

        _ = external.Register(new TestPanelProvider("late-panel", "Late Panel", "late"));
        coordinator.RefreshPanelsFromRegistry();

        await Assert.That(coordinator.Registry.Get("late-panel")).IsNotNull();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates.ContainsKey("late-panel")).IsTrue();
        await Assert.That(rig.Runner._palette.Results.Any(i => i.Id == "panel:late-panel")).IsTrue();
    }

    private sealed class StubFileTreeLoader : IFileTreeLoader
    {
        public void Request(string panelId, string directory, UiStore? store)
        {
        }

        public void CancelPanelLoad(string panelId)
        {
        }
    }

    private sealed class StubPanelSessions : IPanelSessionGateway
    {
        public string? GetDirectory(string sessionId) => null;

        public string? GetStatusText(string sessionId) => null;

        public string? GetBranch(string sessionId) => null;

        public bool GetIsDirty(string sessionId) => false;

        public bool? GetIsSubagent(string sessionId) => null;

        public Task<bool> OpenPanelSessionAsync(string sessionId) => Task.FromResult(sessionId.Length > 0);
    }

    private sealed class PersistedConfigStore : IConfigStore
    {
        public HarborConfig Current { get; set; } = new();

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
}
