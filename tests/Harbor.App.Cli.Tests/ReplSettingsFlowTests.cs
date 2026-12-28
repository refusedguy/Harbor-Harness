using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.TestKit;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using FakeProviderRegistryBase = Harbor.TestKit.Generated.FakeProviderRegistry;
using Harbor.Ui.App.Settings;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP3c: <see cref="ReplSettingsFlow" /> owns the settings window/controller
///     and context, model-choice loading, model/provider/agent edit and
///     session-value application, mascot catalog/reload/application, live
///     settings application and open/toggle/theme entry points moved out of
///     <see cref="CellForgeReplRunner" />.
/// </summary>
public class ReplSettingsFlowTests
{
    private static readonly ModelInfo ModelA = new(
        "model-a", "prov-a", "Model A", 200_000, 4096, false, false, true, Pricing.Unknown, "openai");
    private static readonly ModelInfo ModelB = new(
        "model-b", "prov-b", "Model B", 128_000, 4096, false, false, true, Pricing.Unknown, "openai");

    private sealed class TestProviderRegistry : FakeProviderRegistryBase
    {
        public IReadOnlyList<ProviderId> Providers { get; set; } = [];
        public IReadOnlyList<ModelInfo> Models { get; set; } = [];
        public int AllModelsCalls { get; private set; }
        public bool FailNextAllModels { get; set; }

        public override IReadOnlyList<ProviderId> GetRegisteredProviderIds() => Providers;

        public override Result<ILlmClient> GetClient(ProviderId providerId) =>
            Result.Failure<ILlmClient>("TestProviderRegistry does not provide clients.");

        public override Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken cancellationToken = default)
        {
            AllModelsCalls++;
            if (FailNextAllModels)
            {
                FailNextAllModels = false;
                return Task.FromResult(Result.Failure<IReadOnlyList<ModelInfo>>("catalog temporarily unavailable"));
            }

            return Task.FromResult(Result.Success(Models));
        }

        public override Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(
            ProviderId providerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(
                Models.Where(m => string.Equals(m.ProviderId, providerId.Value, StringComparison.OrdinalIgnoreCase))
                    .ToArray()));
    }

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

    [Test]
    public async Task SettingsFlow_OwnsLazyWindowControllerLayer_AndOpenHidesOtherOverlays()
    {
        using var rig = ReplTestRig.Create();
        await Assert.That(rig.Runner._settingsFlow).IsNull()
            .Because("constructing the runner stays lazy until settings are first needed");

        ReplSettingsFlow flow = rig.Runner.SettingsFlow;
        await Assert.That(rig.Runner._settingsFlow).IsSameReferenceAs(flow);
        await Assert.That(flow.Window).IsSameReferenceAs(flow.Window);
        await Assert.That(flow.Window.Editor.Controller).IsSameReferenceAs(flow.Controller);
        await Assert.That(flow.Layer).IsSameReferenceAs(flow.Layer);

        rig.Runner.Overlays.SessionPicker.ShowLoading();
        rig.Runner.Commands.OpenCommandPalette();
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsTrue();

        flow.OpenSettings();

        await Assert.That(flow.Window.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsFalse();

        flow.ToggleSettings();

        await Assert.That(flow.Window.Visible).IsFalse();
    }

    [Test]
    public async Task SettingsFlow_RefreshSettingsPanelContext_UpdatesOpenWindowFromPanelRegistry()
    {
        var external = new PanelRegistry();
        using var rig = ReplTestRig.Create(panelRegistry: external, shell: ShellChromeConfig.Default);
        ReplSettingsFlow flow = rig.Runner.SettingsFlow;
        flow.OpenSettings();
        SettingsWindow window = flow.Window;

        _ = window.HandleKey(KeyEvent.Char(new Rune('/')));
        TypeText(window, "Late Panel");
        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, new Rect(0, 0, 100, 34));
        await Assert.That(TestRender.Art(buffer)).DoesNotContain("Enable Late Panel");

        _ = external.Register(new TestPanelProvider("late-panel", "Late Panel", "late"));
        rig.Runner.Panels.RefreshPanelsFromRegistry();

        buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, new Rect(0, 0, 100, 34));
        await Assert.That(TestRender.Art(buffer)).Contains("Enable Late Panel");
    }

    [Test]
    public async Task SettingsFlow_AppliesProviderEditToConfigSessionAndRuntime()
    {
        string path = Path.Combine(Path.GetTempPath(), $"harbor-settings-flow-{Guid.NewGuid():N}.json");
        try
        {
            var configStore = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var providers = new TestProviderRegistry
            {
                Providers = [ProviderId.Create("prov-a"), ProviderId.Create("prov-b")],
                Models = [ModelA, ModelB],
            };
            AgentDefinition code = TestAgents.AllowAll("model-a", "prov-a", "code");
            Session initial = ReplTestRig.MakeSession(
                "rig-session", "Rig", agent: "code", model: "model-a", provider: "prov-a");
            using var rig = ReplTestRig.Create(
                session: initial,
                configStore: configStore,
                providerRegistry: providers,
                agentRegistry: new FakeAgentRegistry(code));

            ReplSettingsFlow flow = rig.Runner.SettingsFlow;
            flow.OpenSettings();
            SettingsWindow window = flow.Window;
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls: model
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
            Backspaces(window, window.Editor.EditDraft.Length);
            TypeText(window, "prov-b");
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));

            await Assert.That(window.Editor.IsEditing).IsFalse();
            Result<HarborConfig> loaded = await configStore.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Provider).IsEqualTo("prov-b");
            await Assert.That(loaded.Value.Model).IsEqualTo("prov-b/model-a");
            await Assert.That(rig.Runner.SessionModel.ProviderId).IsEqualTo("prov-b");
            await Assert.That(rig.Runner.SessionModel.Model).IsEqualTo("model-a");
            await Assert.That(rig.Status.Model).IsEqualTo("prov-b/model-a");
            await Assert.That(rig.Screen.Sidebar!.State.Model).IsEqualTo("prov-b/model-a");
            await Assert.That(rig.Runner._replStore.State.Chat.Provider).IsEqualTo("prov-b");
            await Assert.That(rig.Runner._replStore.State.Chat.Model).IsEqualTo("model-a");
            await Assert.That(rig.Agent.State.HasValue).IsTrue();
            await Assert.That(rig.Agent.State.Value.Agent.ProviderId).IsEqualTo("prov-b");
            await Assert.That(rig.Agent.State.Value.Agent.Model).IsEqualTo("model-a");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Test]
    public async Task SettingsFlow_LoadsModelChoicesOnOpen_DedupsAndRetriesAfterFailure()
    {
        var providers = new TestProviderRegistry
        {
            Providers = [ProviderId.Create("prov-a")],
            Models = [ModelA],
            FailNextAllModels = true,
        };
        using var rig = ReplTestRig.Create(providerRegistry: providers);
        ReplSettingsFlow flow = rig.Runner.SettingsFlow;
        await Assert.That(providers.AllModelsCalls).IsEqualTo(0)
            .Because("model choices load only when the settings window opens");

        flow.OpenSettings();
        await Assert.That(providers.AllModelsCalls).IsEqualTo(1);
        await Assert.That(flow.Window.Visible).IsTrue();

        flow.OpenSettings();
        await Assert.That(providers.AllModelsCalls).IsEqualTo(2)
            .Because("a failed model-choice load clears the request flag so the next open retries");

        flow.OpenSettings();
        await Assert.That(providers.AllModelsCalls).IsEqualTo(2)
            .Because("a successful load stays requested across later opens");
    }

    [Test]
    public async Task SettingsFlow_AppliesStartupMascotWelcomeStyleAndReloadsConfig()
    {
        string path = Path.Combine(Path.GetTempPath(), $"harbor-mascot-flow-{Guid.NewGuid():N}.json");
        ReplSettingsFlow? flow = null;
        try
        {
            await File.WriteAllTextAsync(
                path,
                """{"settings":{"mascot":"footer","mascotCandidate":"hermit-shell","mascotStyle":"cel","welcomeBackdrop":"fireplace","welcomeEffects":"off","quips":"en","quipLocale":"en"}}""");
            var configStore = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            using var rig = ReplTestRig.Create(configStore: configStore);
            flow = rig.Runner.SettingsFlow;
            flow.ApplyStartupSettings();

            await Assert.That(flow.Quips.Mode).IsEqualTo(MascotQuipMode.En);
            await Assert.That(flow.Quips.Locale).IsEqualTo("en");
            await Assert.That(rig.Screen.Status.FooterPack.Id).IsEqualTo("hermit-shell");
            await Assert.That(rig.Screen.Timeline.Welcome.Pack.Id).IsEqualTo("hermit-shell");
            await Assert.That(rig.Screen.Timeline.Welcome.ArtStyle).IsEqualTo(MascotArtStyle.HarborCel);
            await Assert.That(rig.Screen.Timeline.Welcome.Backdrop).IsEqualTo(WelcomeBackdropMode.Fireplace);
            await Assert.That(rig.Screen.Timeline.Stage.SceneId).IsEqualTo(flow.ResolvedWelcomeScene);
            await Assert.That(rig.Screen.Timeline.Stage.Layers.EffectiveIntensity(WelcomeLayerId.LightBeamFog, false))
                .IsEqualTo(0f);
            await Assert.That(rig.Screen.Timeline.Stage.Layers.IntensityOf(WelcomeLayerId.PostFx))
                .IsEqualTo(0f);
            await Assert.That(flow.ThemePaletteApplied).IsFalse();

            await File.WriteAllTextAsync(
                path,
                """{"settings":{"mascot":"footer","mascotCandidate":"hermit-shell","mascotStyle":"balatro","welcomeBackdrop":"matrix","welcomeEffects":"light","quips":"ru-memes","quipLocale":"ru"}}""");
            flow.ReloadMascotCatalog();

            await Assert.That(flow.Current.MascotStyle).IsEqualTo("balatro");
            await Assert.That(flow.Current.WelcomeBackdrop).IsEqualTo(WelcomeBackdropMode.Matrix);
            await Assert.That(flow.Quips.Mode).IsEqualTo(MascotQuipMode.RuMemes);
            await Assert.That(flow.Quips.Locale).IsEqualTo("ru");
            await Assert.That(rig.Screen.Status.FooterPack.Id).IsEqualTo("hermit-shell");
            await Assert.That(rig.Screen.Timeline.Welcome.ArtStyle).IsEqualTo(MascotArtStyle.BalatroArcade);
            await Assert.That(rig.Screen.Timeline.Welcome.Backdrop).IsEqualTo(WelcomeBackdropMode.Matrix);
            await Assert.That(rig.Screen.Timeline.Stage.Layers.IntensityOf(WelcomeLayerId.PostFx))
                .IsGreaterThan(0f);
        }
        finally
        {
            flow?.Dispose();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Test]
    public async Task SettingsFlow_AppliesLiveHintsVimTokenModeAndSidebarThroughControllerChanges()
    {
        using var rig = ReplTestRig.Create(cols: 108, rows: 34, shell: ShellChromeConfig.Default);
        rig.Runner.Shell.Sync(108, 34);
        _ = rig.Runner.Overlays.ModelPicker.Overlay;
        _ = rig.Runner.Overlays.SessionPicker.Overlay;
        ReplSettingsFlow flow = rig.Runner.SettingsFlow;

        _ = flow.Controller.Update(UiSettings.Default with
        {
            Hints = false,
            VimEnabled = true,
            TokenMode = TokenDetailMode.Detailed,
            Sidebar = SidebarMode.Rail,
        });

        await Assert.That(rig.Runner._palette.ShowHints).IsFalse();
        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.ShowHints).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.ShowHints).IsFalse();
        await Assert.That(rig.Runner._composer.VimEnabled).IsTrue();
        await Assert.That(rig.Screen.Sidebar!.State.TokenDetail).IsEqualTo(TokenDetailMode.Detailed);
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Rail);

        _ = flow.Controller.Update(flow.Controller.Current with
        {
            Hints = true,
            VimEnabled = false,
            TokenMode = TokenDetailMode.Compact,
            Sidebar = SidebarMode.Top,
        });

        await Assert.That(rig.Runner._palette.ShowHints).IsTrue();
        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.ShowHints).IsTrue();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.ShowHints).IsTrue();
        await Assert.That(rig.Runner._composer.VimEnabled).IsFalse();
        await Assert.That(rig.Screen.Sidebar.State.TokenDetail).IsEqualTo(TokenDetailMode.Compact);
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Top);
    }
}
