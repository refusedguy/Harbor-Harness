using CSharpFunctionalExtensions;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Welcome scene/effects settings: parse, wire, choices and SettingsWindow persistence.</summary>
public sealed class SettingsWelcomeSceneTests
{
    [Test]
    public async Task WelcomeSceneChoices_AreAutoPlusSixScenes()
    {
        await Assert.That(UiSettings.WelcomeSceneChoices.Count).IsEqualTo(7);
        await Assert.That(UiSettings.WelcomeSceneChoices[0]).IsEqualTo("auto");
        await Assert.That(UiSettings.WelcomeSceneChoices[1]).IsEqualTo("beacon-heart");
        await Assert.That(UiSettings.WelcomeSceneChoices[6]).IsEqualTo("hermit-signal");
    }

    [Test]
    public async Task WelcomeScene_ParseAndWireRoundTrip()
    {
        foreach (string choice in UiSettings.WelcomeSceneChoices)
        {
            await Assert.That(UiSettings.ParseWelcomeScene(choice)).IsEqualTo(choice).Because(choice);
            await Assert.That(UiSettings.ToWireWelcomeScene(choice)).IsEqualTo(choice).Because(choice);
        }

        await Assert.That(UiSettings.ParseWelcomeScene("  DROWNED-KEEPER ")).IsEqualTo("drowned-keeper");
        await Assert.That(UiSettings.ParseWelcomeScene("BeaconHeart")).IsEqualTo("beacon-heart");
        await Assert.That(UiSettings.ParseWelcomeScene("nowhere")).IsEqualTo("auto");
        await Assert.That(UiSettings.ParseWelcomeScene(null)).IsEqualTo("auto");
        await Assert.That(UiSettings.ParseWelcomeScene(string.Empty)).IsEqualTo("auto");
        await Assert.That(Harbor.Tui.CellForge.Welcome.WelcomeSceneIds.ToWire(WelcomeSceneId.Transmission01)).IsEqualTo("transmission-01");
        await Assert.That(Harbor.Tui.CellForge.Welcome.WelcomeSceneIds.ToWire(WelcomeSceneId.HermitSignal)).IsEqualTo("hermit-signal");
    }

    [Test]
    public async Task WelcomeSceneIds_RoundTripEveryRasterSceneToAppCatalog()
    {
        foreach (WelcomeSceneId id in Enum.GetValues<WelcomeSceneId>())
        {
            WelcomeSceneChoice choice = WelcomeSceneIds.ToChoice(id);
            await Assert.That(WelcomeSceneIds.ToSceneId(choice)).IsEqualTo(id).Because(id.ToString());
            await Assert.That(WelcomeSceneIds.ToWire(id)).IsEqualTo(WelcomeSceneCatalog.ToWire(choice)).Because(id.ToString());
            await Assert.That(WelcomeSceneIds.TryParse(WelcomeSceneIds.ToWire(id), out WelcomeSceneId parsed)).IsTrue();
            await Assert.That(parsed).IsEqualTo(id);
            await Assert.That(WelcomeSceneIds.MascotFor(id).ToString()).IsEqualTo(
                Harbor.Tui.CellForge.Brand.MascotCandidates.Parse(WelcomeSceneCatalog.MascotFor(choice)).ToString());
        }
    }

    [Test]
    public async Task LastWelcomeScene_ParseDropsAutoAndUnknown()
    {
        await Assert.That(UiSettings.ParseLastWelcomeScene("seal-night-tide")).IsEqualTo("seal-night-tide");
        await Assert.That(UiSettings.ParseLastWelcomeScene(" SealNightTide ")).IsEqualTo("seal-night-tide");
        await Assert.That(UiSettings.ParseLastWelcomeScene("auto")).IsEqualTo(string.Empty);
        await Assert.That(UiSettings.ParseLastWelcomeScene("nowhere")).IsEqualTo(string.Empty);
        await Assert.That(UiSettings.ParseLastWelcomeScene(null)).IsEqualTo(string.Empty);
        await Assert.That(UiSettings.ParseLastWelcomeScene(string.Empty)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task WelcomeEffects_ParseAndWireRoundTrip()
    {
        await Assert.That(UiSettings.WelcomeEffectsChoices.Count).IsEqualTo(3);
        foreach (string choice in UiSettings.WelcomeEffectsChoices)
        {
            WelcomeEffectsMode parsed = UiSettings.ParseWelcomeEffects(choice);
            await Assert.That(UiSettings.ToWire(parsed)).IsEqualTo(choice).Because(choice);
        }

        await Assert.That(UiSettings.ParseWelcomeEffects(" OFF ")).IsEqualTo(WelcomeEffectsMode.Off);
        await Assert.That(UiSettings.ParseWelcomeEffects("nowhere")).IsEqualTo(WelcomeEffectsMode.Full);
        await Assert.That(UiSettings.ParseWelcomeEffects(null)).IsEqualTo(WelcomeEffectsMode.Full);
        await Assert.That(UiSettings.Default.WelcomeEffects).IsEqualTo(WelcomeEffectsMode.Full);
        await Assert.That(UiSettings.Default.WelcomeScene).IsEqualTo("auto");
        await Assert.That(UiSettings.ParseWelcomeBackdrop("waves")).IsEqualTo(WelcomeBackdropMode.Waves);
    }

    [Test]
    public async Task SettingsWindow_CyclesWelcomeSceneAndEffects_AndPersistsImmediately()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, viewport);
        Rect initialBox = window.ComputeBox(viewport);
        await Assert.That(window.TryHandleMouse(initialBox.X + 4, initialBox.Y + 3)).IsTrue();
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");
        window.Paint(buffer, viewport);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Welcome scene");
        await Assert.That(art).Contains("Welcome effects");
        await Assert.That(art).Contains("Welcome backdrop");

        Rect box = window.ComputeBox(viewport);
        int rightX = box.X + 2 + 19 + 2;
        int rightW = box.Right - 2 - rightX;
        // Appearance rows: Welcome header 19, scene 20, backdrop 21, effects 22,
        // transition 23.
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 20)).IsTrue();
        await Assert.That(controller.Current.WelcomeScene).IsEqualTo("beacon-heart");
        await Assert.That(store.Value.WelcomeScene).IsEqualTo("beacon-heart");
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 20)).IsTrue();
        await Assert.That(controller.Current.WelcomeScene).IsEqualTo("seal-night-tide");
        await Assert.That(store.Value.WelcomeScene).IsEqualTo("seal-night-tide");

        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 22)).IsTrue();
        await Assert.That(controller.Current.WelcomeEffects).IsEqualTo(WelcomeEffectsMode.Off);
        await Assert.That(store.Value.WelcomeEffects).IsEqualTo(WelcomeEffectsMode.Off);
        await Assert.That(UiSettings.ToWire(controller.Current.WelcomeEffects)).IsEqualTo("off");
    }

    [Test]
    public async Task SettingsWindow_CyclesSidebarPresetAndWidth_AndPersistsImmediately()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        Rect box = window.ComputeBox(viewport);
        window.Paint(buffer, viewport);
        await Assert.That(window.TryHandleMouse(box.X + 4, box.Y + 3)).IsTrue();
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");
        box = window.ComputeBox(viewport);
        window.Paint(buffer, viewport);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Sidebar position");
        await Assert.That(art).Contains("Sidebar side");
        await Assert.That(art).Contains("Sidebar width");
        await Assert.That(art).DoesNotContain("Sessions style");

        int rightX = box.X + 2 + 19 + 2;
        int rightW = box.Right - 2 - rightX;
        // Appearance groups: Sidebar header 4, sidebarPreset 5, sidebarSide 6,
        // sidebarWidth 7.
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 5)).IsTrue();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("right");
        await Assert.That(controller.Current.SidebarSide).IsEqualTo(SidebarSide.Right);
        await Assert.That(controller.Current.Sessions).IsEqualTo(ShellSessionsStyle.List);
        await Assert.That(store.Value.ShellPreset).IsEqualTo("right");
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 5)).IsTrue();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("top");
        await Assert.That(controller.Current.Sessions).IsEqualTo(ShellSessionsStyle.Strip);
        await Assert.That(store.Value.ShellPreset).IsEqualTo("top");
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 5)).IsTrue();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("rail");
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 5)).IsTrue();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("off");
        await Assert.That(controller.Current.Sessions).IsEqualTo(ShellSessionsStyle.Overlay);

        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 7)).IsTrue();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth + SideBarLayout.ResizeStep);
        await Assert.That(store.Value.SidebarWidth).IsEqualTo(controller.Current.SidebarWidth);

        await Assert.That(window.TryHandleMouse(rightX + 2, box.Y + 3 + 7)).IsTrue();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth);

        // Context sidebar width (row 8) and collapsed toggle (row 9).
        await Assert.That(art).Contains("Context width");
        await Assert.That(art).Contains("Context collapsed");
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 8)).IsTrue();
        await Assert.That(controller.Current.ContextSidebarWidth)
            .IsEqualTo(ShellChromeConfig.ContextSidebarWidth + SideBarLayout.ResizeStep);
        await Assert.That(store.Value.ContextSidebarWidth).IsEqualTo(controller.Current.ContextSidebarWidth);
        await Assert.That(window.TryHandleMouse(rightX + 2, box.Y + 3 + 8)).IsTrue();
        await Assert.That(controller.Current.ContextSidebarWidth).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 9)).IsTrue();
        await Assert.That(controller.Current.ContextSidebarCollapsed).IsTrue();
        await Assert.That(store.Value.ContextSidebarCollapsed).IsTrue();
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 9)).IsTrue();
        await Assert.That(controller.Current.ContextSidebarCollapsed).IsFalse();

        // Welcome transition sits below the fold at this window height:
        // navigate from contextSidebarCollapsed (index 6) to it (index 16).
        for (int i = 0; i < 10; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Welcome transition");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // defocus -> dissolve
        await Assert.That(controller.Current.WelcomeTransition).IsEqualTo(WelcomeTransitionStyle.Dissolve);
        await Assert.That(store.Value.WelcomeTransition).IsEqualTo(WelcomeTransitionStyle.Dissolve);
    }

    private sealed class MemorySettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            Value = settings;
            return Result.Success();
        }
    }
}
