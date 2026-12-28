using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     ADR-088 S12 composition: the CLI welcome adapter and welcome presenter
///     share the store-backed welcome slice with the stage and legacy widgets.
/// </summary>
[NotInParallel("process-env")]
public sealed class WelcomeCompositionTests
{
    [Test]
    public async Task EnableWelcomeSplash_PopulatesWelcomeSliceAndSyncsWidgets()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40, shell: ShellChromeConfig.Default);
        rig.Runner.EnableWelcomeSplash("model: test/test-model");

        WelcomeUiState state = rig.Runner.StoreState.State.Welcome;
        await Assert.That(state.SplashEnabled).IsTrue();
        await Assert.That(state.ModelLine).IsEqualTo("model: test/test-model");
        await Assert.That(state.Banner).Contains("cellforge");
        await Assert.That(rig.Screen.Timeline.Welcome.Enabled).IsTrue();
        await Assert.That(rig.Screen.Timeline.Welcome.ModelLine).IsEqualTo(state.ModelLine);
        await Assert.That(rig.Screen.Timeline.Welcome.Banner).IsEqualTo(state.Banner);
        await Assert.That(rig.Screen.Timeline.Welcome.Backdrop).IsEqualTo(state.Backdrop);
        await Assert.That(rig.Screen.Timeline.Stage.SceneId).IsEqualTo(WelcomeSceneIds.ToSceneId(state.ResolvedScene));
    }

    [Test]
    public async Task SettingsFlow_KeepsWelcomeSliceStageAndLegacyWidgetsInSync()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40, shell: ShellChromeConfig.Default);
        rig.Runner.SettingsFlow.ApplyStartupSettings();
        rig.Runner.EnableWelcomeSplash("model: test/test-model");

        ReplSettingsFlow flow = rig.Runner.SettingsFlow;
        WelcomeUiState initial = rig.Runner.StoreState.State.Welcome;
        await Assert.That(rig.Screen.Timeline.Stage.SceneId)
            .IsEqualTo(WelcomeSceneIds.ToSceneId(initial.ResolvedScene));

        _ = flow.Controller.Update(flow.Controller.Current with
        {
            WelcomeScene = "hermit-signal",
            WelcomeBackdrop = WelcomeBackdropMode.Matrix,
            WelcomeEffects = WelcomeEffectsMode.Light,
        });

        WelcomeUiState updated = rig.Runner.StoreState.State.Welcome;
        await Assert.That(updated.SceneSetting).IsEqualTo("hermit-signal");
        await Assert.That(updated.ResolvedScene).IsEqualTo(WelcomeSceneChoice.HermitSignal);
        await Assert.That(updated.Backdrop).IsEqualTo(WelcomeBackdropMode.Matrix);
        await Assert.That(updated.Effects).IsEqualTo(WelcomeEffectsMode.Light);
        await Assert.That(rig.Runner.StoreState.State.Welcome.LastScene).IsEqualTo("hermit-signal");
        await Assert.That(rig.Screen.Timeline.Stage.SceneId).IsEqualTo(WelcomeSceneIds.ToSceneId(WelcomeSceneChoice.HermitSignal));
        await Assert.That(rig.Screen.Timeline.Welcome.Backdrop).IsEqualTo(WelcomeBackdropMode.Matrix);
        await Assert.That(rig.Screen.Timeline.Stage.Layers.IntensityOf(WelcomeLayerId.PostFx)).IsGreaterThan(0f);
    }

    [Test]
    public async Task TransitionFlag_IsStoredInWelcomeSlice()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40, shell: ShellChromeConfig.Default);
        await Assert.That(rig.Runner.StoreState.State.Welcome.TransitionEnabled).IsFalse();

        rig.Runner.WelcomeController.SetTransitionEnabled(true);
        await Assert.That(rig.Runner.StoreState.State.Welcome.TransitionEnabled).IsTrue();

        rig.Runner.WelcomeController.SetTransitionEnabled(false);
        await Assert.That(rig.Runner.StoreState.State.Welcome.TransitionEnabled).IsFalse();
    }
}
