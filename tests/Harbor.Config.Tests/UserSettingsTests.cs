using CSharpFunctionalExtensions;
using Harbor.Application.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Config.Tests;

/// <summary>
///     Compact typed UI settings persisted under <c>settings</c> in
///     <c>~/.harbor/config.json</c>.
/// </summary>
public class UserSettingsTests
{
    private static string NewTempConfigPath() =>
        Path.Combine(Path.GetTempPath(), $"harbor-settings-{Guid.NewGuid():N}", "config.json");

    private static void Cleanup(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        string? dir = Path.GetDirectoryName(path);
        if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    [Test]
    public async Task Default_HasExplicitValues()
    {
        UserSettings settings = UserSettings.Default;

        await Assert.That(settings.Theme).IsEqualTo("system");
        await Assert.That(settings.TokenDisplay).IsEqualTo(TokenDisplayMode.Compact);
        await Assert.That(settings.ShowSidebar).IsTrue();
        await Assert.That(settings.Hints).IsTrue();
        await Assert.That(settings.Mascot).IsEqualTo(MascotDisplay.Auto);
        await Assert.That(settings.ResumeByCwd).IsFalse();
        await Assert.That(settings.VimMode).IsFalse();
        await Assert.That(settings.LastSettingsCategory).IsEqualTo("general");
        await Assert.That(settings.ShowTimestamps).IsFalse();
        await Assert.That(settings.CompactToolOutput).IsFalse();
        await Assert.That(settings.SidebarMode).IsEqualTo("always");
        await Assert.That(settings.SidebarSide).IsEqualTo("left");
        await Assert.That(settings.SidebarWidth).IsEqualTo(28);
        await Assert.That(settings.ContextSidebarWidth).IsEqualTo(36);
        await Assert.That(settings.ContextSidebarCollapsed).IsFalse();
        await Assert.That(settings.SessionsStyle).IsEqualTo("list");
        await Assert.That(settings.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(settings.PanelSide).IsEqualTo("right");
        await Assert.That(settings.PanelDockWidth).IsEqualTo(0);
        await Assert.That(settings.DisabledPanels).IsNull();
        await Assert.That(settings.PanelShortcuts).IsNull();
        await Assert.That(settings.MascotCandidate).IsEqualTo("portopus");
        await Assert.That(settings.MascotStyle).IsEqualTo("mix");
        await Assert.That(settings.WelcomeBackdrop).IsEqualTo("swirl");
        await Assert.That(settings.WelcomeScene).IsEqualTo("auto");
        await Assert.That(settings.LastWelcomeScene).IsEqualTo(string.Empty);
        await Assert.That(settings.WelcomeEffects).IsEqualTo("full");
        await Assert.That(settings.WelcomeTransition).IsEqualTo("defocus");
        await Assert.That(settings.AutoReloadPlugins).IsTrue();
        await Assert.That(settings.PluginsEnabled).IsTrue();
        await Assert.That(settings.SkillFreshnessPill).IsTrue();
        await Assert.That(settings.ShowDiagnostics).IsTrue();
        await Assert.That(settings.ShowTrace).IsTrue();
    }

    [Test]
    public async Task Validate_UnknownSidebarMode_IsRefused()
    {
        Result<UserSettings> result = new UserSettings { SidebarMode = "floating" }.Validate();

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("settings.sidebarMode");
    }

    [Test]
    public async Task SidebarSideAndWidth_ValidateAndRoundTrip()
    {
        await Assert.That(new UserSettings { SidebarSide = "left", SidebarWidth = 56 }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { SidebarMode = "rail" }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { SidebarMode = "top" }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { SidebarSide = "floating" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { SidebarWidth = 12 }.Validate().Error).Contains("settings.sidebarWidth");
        await Assert.That(new UserSettings { SidebarWidth = 99 }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { ContextSidebarWidth = 22, ContextSidebarCollapsed = true }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { ContextSidebarWidth = 40 }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { ContextSidebarWidth = 21 }.Validate().Error).Contains("settings.contextSidebarWidth");
        await Assert.That(new UserSettings { ContextSidebarWidth = 41 }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { SessionsStyle = "strip", PanelsPlacement = "dock" }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { SessionsStyle = "wall" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { PanelsPlacement = "floating" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { PanelsPlacement = "auto" }.Validate().IsSuccess).IsTrue();
        // Legacy wire values stay readable and normalize to the explicit dock placement.
        await Assert.That(new UserSettings { PanelsPlacement = "sidebar" }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { PanelSide = "left", PanelDockWidth = 48 }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { PanelSide = "top" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { PanelDockWidth = 21 }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { PanelDockWidth = 81 }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettingsRaw { PanelSide = " LEFT ", PanelDockWidth = 44 }.ToSettings())
            .IsEqualTo(new UserSettings { PanelSide = "left", PanelDockWidth = 44 });
        await Assert.That(new UserSettingsRaw { PanelsPlacement = " sidebar " }.ToSettings().PanelsPlacement).IsEqualTo("dock");
        await Assert.That(new UserSettingsRaw { PanelsPlacement = " AUTO " }.ToSettings().PanelsPlacement).IsEqualTo("dock");

        // Legacy values stay readable: old right-docked/42-col configs still validate.
        UserSettings legacy = new UserSettingsRaw
        {
            SidebarMode = "auto",
            SidebarSide = "right",
            SidebarWidth = 42,
        }.ToSettings();
        await Assert.That(legacy.SidebarMode).IsEqualTo("auto");
        await Assert.That(legacy.SidebarSide).IsEqualTo("right");
        await Assert.That(legacy.SidebarWidth).IsEqualTo(42);
        await Assert.That(legacy.Validate().IsSuccess).IsTrue();

        await Assert.That(new UserSettings { WelcomeTransition = "iris" }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { WelcomeTransition = "zoom" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { WelcomeTransition = "zoom" }.Validate().Error).Contains("settings.welcomeTransition");

        UserSettings normalized = new UserSettingsRaw
        {
            SidebarSide = " LEFT ",
            SidebarWidth = 56,
            SessionsStyle = " STRIP ",
            PanelsPlacement = " DOCK ",
            WelcomeTransition = " WIPE ",
        }.ToSettings();
        await Assert.That(normalized.SidebarSide).IsEqualTo("left");
        await Assert.That(normalized.SidebarWidth).IsEqualTo(56);
        await Assert.That(normalized.SessionsStyle).IsEqualTo("strip");
        await Assert.That(normalized.PanelsPlacement).IsEqualTo("dock");

        UserSettingsRaw wire = UserSettingsRaw.FromSettings(normalized);
        await Assert.That(wire.SidebarSide).IsEqualTo("left");
        await Assert.That(wire.SidebarWidth).IsEqualTo(56);
        await Assert.That(wire.SessionsStyle).IsEqualTo("strip");
        await Assert.That(wire.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(wire.WelcomeTransition).IsEqualTo("wipe");
    }

    [Test]
    public async Task SidebarPresetFields_RoundTripAndRejectInvalidAndLegacyStaysReadable()
    {
        UserSettingsRaw raw = new()
        {
            SidebarMode = " TOP ",
            SidebarSide = " LEFT ",
            SidebarWidth = 40,
            ContextSidebarWidth = 24,
            ContextSidebarCollapsed = true,
            SessionsStyle = " OVERLAY ",
            PanelsPlacement = " PAGE ",
        };
        UserSettings normalized = raw.ToSettings();
        await Assert.That(normalized.Validate().IsSuccess).IsTrue();
        await Assert.That(normalized.SidebarMode).IsEqualTo("top");
        await Assert.That(normalized.SidebarSide).IsEqualTo("left");
        await Assert.That(normalized.SidebarWidth).IsEqualTo(40);
        await Assert.That(normalized.ContextSidebarWidth).IsEqualTo(24);
        await Assert.That(normalized.ContextSidebarCollapsed).IsTrue();
        await Assert.That(normalized.SessionsStyle).IsEqualTo("overlay");
        await Assert.That(normalized.PanelsPlacement).IsEqualTo("page");

        UserSettingsRaw wire = UserSettingsRaw.FromSettings(normalized);
        await Assert.That(wire.SidebarMode).IsEqualTo("top");
        await Assert.That(wire.ContextSidebarWidth).IsEqualTo(24);
        await Assert.That(wire.ContextSidebarCollapsed).IsTrue();
        await Assert.That(wire.SessionsStyle).IsEqualTo("overlay");
        await Assert.That(wire.PanelsPlacement).IsEqualTo("page");

        await Assert.That(new UserSettings { SidebarMode = "always", SidebarSide = "right", SidebarWidth = 42 }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { SidebarMode = "floating" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { SidebarWidth = 71 }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { SessionsStyle = "wall" }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { PanelsPlacement = "floating" }.Validate().IsFailure).IsTrue();
    }

    [Test]
    public async Task DisabledPanelsAndShortcuts_ValidateNormalizeAndRoundTrip()
    {
        UserSettingsRaw raw = new()
        {
            PanelsPlacement = "AUTO",
            DisabledPanels = [" Logs ", "tools", "logs"],
            PanelShortcuts = new Dictionary<string, string>
            {
                ["diff-preview"] = " Ctrl+Shift+P ",
                ["tools"] = "Alt+t",
                ["plugin-panel"] = "Ctrl+Alt+X",
            },
        };
        UserSettings normalized = raw.ToSettings();
        await Assert.That(normalized.Validate().IsSuccess).IsTrue();
        await Assert.That(normalized.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(normalized.DisabledPanels).IsEquivalentTo(new[] { "logs", "tools" });
        await Assert.That(normalized.PanelShortcuts!["diff-preview"]).IsEqualTo("Ctrl+Shift+P");
        await Assert.That(normalized.PanelShortcuts!["tools"]).IsEqualTo("Alt+t");
        await Assert.That(normalized.PanelShortcuts!["plugin-panel"]).IsEqualTo("Ctrl+Alt+X");

        UserSettingsRaw wire = UserSettingsRaw.FromSettings(normalized);
        await Assert.That(wire.PanelsPlacement).IsEqualTo("dock");
        await Assert.That(wire.DisabledPanels).IsEquivalentTo(new[] { "logs", "tools" });
        await Assert.That(wire.PanelShortcuts!["diff-preview"]).IsEqualTo("Ctrl+Shift+P");

        await Assert.That(new UserSettings { DisabledPanels = ["BAD ID"] }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings { DisabledPanels = ["tool;drop"] }.Validate().Error)
            .Contains("settings.disabledPanels");
        await Assert.That(new UserSettings
        {
            PanelShortcuts = new Dictionary<string, string> { ["tools"] = "Alt+T" },
        }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings
        {
            PanelShortcuts = new Dictionary<string, string> { ["tools"] = "Alt" },
        }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings
        {
            PanelShortcuts = new Dictionary<string, string> { ["BAD"] = "Alt+T" },
        }.Validate().IsFailure).IsTrue();
        await Assert.That(new UserSettings
        {
            PanelShortcuts = new Dictionary<string, string>
            {
                ["tools"] = "Alt+X",
                ["terminal"] = "alt+x",
            },
        }.Validate().Error).Contains("conflicts");
    }

    [Test]
    public async Task Validate_UnknownMascotStyleAndWelcomeBackdrop_AreRefused()
    {
        Result<UserSettings> style = new UserSettings { MascotStyle = "pixel" }.Validate();
        await Assert.That(style.IsFailure).IsTrue();
        await Assert.That(style.Error).Contains("settings.mascotStyle");

        Result<UserSettings> backdrop = new UserSettings { WelcomeBackdrop = "rain" }.Validate();
        await Assert.That(backdrop.IsFailure).IsTrue();
        await Assert.That(backdrop.Error).Contains("settings.welcomeBackdrop");
    }

    [Test]
    public async Task WelcomeBackdropFxModes_ValidateAndRoundTrip()
    {
        foreach (string mode in new[] { "fireplace", "doom-fire", "matrix", "confetti" })
        {
            Result<UserSettings> valid = new UserSettings { WelcomeBackdrop = mode }.Validate();
            await Assert.That(valid.IsSuccess).IsTrue().Because(mode);
        }

        UserSettingsRaw raw = new() { WelcomeBackdrop = "  MATRIX " };
        UserSettings normalized = raw.ToSettings();
        await Assert.That(normalized.WelcomeBackdrop).IsEqualTo("matrix");
    }

    [Test]
    public async Task WelcomeScene_ValidateAndRoundTrip()
    {
        foreach (string scene in new[] { "auto", "beacon-heart", "seal-night-tide", "transmission-01", "drowned-keeper", "bosun-night-watch", "hermit-signal" })
        {
            Result<UserSettings> valid = new UserSettings { WelcomeScene = scene }.Validate();
            await Assert.That(valid.IsSuccess).IsTrue().Because(scene);
        }

        Result<UserSettings> badScene = new UserSettings { WelcomeScene = "nowhere" }.Validate();
        await Assert.That(badScene.IsFailure).IsTrue();
        await Assert.That(badScene.Error).Contains("settings.welcomeScene");

        Result<UserSettings> badLast = new UserSettings { LastWelcomeScene = "auto" }.Validate();
        await Assert.That(badLast.IsFailure).IsTrue();
        await Assert.That(badLast.Error).Contains("settings.lastWelcomeScene");

        await Assert.That(new UserSettings { LastWelcomeScene = "bosun-night-watch" }.Validate().IsSuccess).IsTrue();

        Result<UserSettings> badEffects = new UserSettings { WelcomeEffects = "max" }.Validate();
        await Assert.That(badEffects.IsFailure).IsTrue();
        await Assert.That(badEffects.Error).Contains("settings.welcomeEffects");

        UserSettingsRaw raw = new()
        {
            WelcomeScene = "  DROWNED-KEEPER ",
            LastWelcomeScene = " Seal-Night-Tide ",
            WelcomeEffects = " LIGHT ",
        };
        UserSettings normalized = raw.ToSettings();
        await Assert.That(normalized.WelcomeScene).IsEqualTo("drowned-keeper");
        await Assert.That(normalized.LastWelcomeScene).IsEqualTo("seal-night-tide");
        await Assert.That(normalized.WelcomeEffects).IsEqualTo("light");

        UserSettingsRaw wire = UserSettingsRaw.FromSettings(normalized);
        await Assert.That(wire.WelcomeScene).IsEqualTo("drowned-keeper");
        await Assert.That(wire.LastWelcomeScene).IsEqualTo("seal-night-tide");
        await Assert.That(wire.WelcomeEffects).IsEqualTo("light");
        await Assert.That(wire.WelcomeBackdrop).IsEqualTo(normalized.WelcomeBackdrop);
    }

    [Test]
    public async Task Normalize_AbsentSettings_KeepsDefaults()
    {
        var result = ConfigNormalizer.Normalize(new RawConfigDto());

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Settings).IsEqualTo(UserSettings.Default);
    }

    [Test]
    public async Task SaveAsync_DefaultSettings_WritesNoSettingsSection()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);

            var saved = await store.SaveAsync(HarborConfig.Default);

            await Assert.That(saved.IsSuccess).IsTrue();
            string text = await File.ReadAllTextAsync(path);
            await Assert.That(text).DoesNotContain("\"settings\"");
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Test]
    public async Task SaveAsync_LoadAsync_RoundTripsSettingsAsStrings()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var settings = new UserSettings
            {
                Theme = "dark",
                TokenDisplay = TokenDisplayMode.Detailed,
                ShowSidebar = false,
                Hints = false,
                ResumeByCwd = true,
                VimMode = true,
                LastSettingsCategory = "display",
                ShowTimestamps = true,
                CompactToolOutput = true,
                MascotCandidate = "hermit-shell",
                Mascot = MascotDisplay.Auto,
                MascotStyle = "mix",
                WelcomeBackdrop = "off",
            };
            var config = new HarborConfig { Settings = settings };

            var saved = await store.SaveAsync(config);
            await Assert.That(saved.IsSuccess).IsTrue();

            string text = await File.ReadAllTextAsync(path);
            await Assert.That(text).Contains("\"tokenDisplayMode\":\"detailed\"");
            await Assert.That(text).Contains("\"mascot\":\"auto\"");
            await Assert.That(text).Contains("\"mascotCandidate\":\"hermit-shell\"");
            await Assert.That(text).Contains("\"mascotStyle\":\"mix\"");
            await Assert.That(text).Contains("\"welcomeBackdrop\":\"off\"");

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Settings).IsEqualTo(settings);
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Test]
    public async Task LoadAsync_PartialSettings_FillsDefaults()
    {
        string path = NewTempConfigPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, """{"settings":{"vimMode":true,"mascot":"off"}}""");
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);

            var loaded = await store.LoadAsync();

            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Settings.VimMode).IsTrue();
            await Assert.That(loaded.Value.Settings.Mascot).IsEqualTo(MascotDisplay.Off);
            await Assert.That(loaded.Value.Settings.Theme).IsEqualTo(UserSettings.Default.Theme);
            await Assert.That(loaded.Value.Settings.ShowSidebar).IsTrue();
            await Assert.That(loaded.Value.Settings.SidebarMode).IsEqualTo("always");
            await Assert.That(loaded.Value.Settings.SidebarSide).IsEqualTo("left");
            await Assert.That(loaded.Value.Settings.SidebarWidth).IsEqualTo(28);
            await Assert.That(loaded.Value.Settings.SessionsStyle).IsEqualTo("list");
            await Assert.That(loaded.Value.Settings.PanelsPlacement).IsEqualTo("dock");
            await Assert.That(loaded.Value.Settings.DisabledPanels).IsNull();
            await Assert.That(loaded.Value.Settings.PanelShortcuts).IsNull();
            await Assert.That(loaded.Value.Settings.AutoReloadPlugins).IsTrue();
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Test]
    public async Task SaveAsync_EmptyTheme_IsRefusedBeforeWriting()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = new HarborConfig { Settings = new UserSettings { Theme = " " } };

            var saved = await store.SaveAsync(config);

            await Assert.That(saved.IsFailure).IsTrue();
            await Assert.That(saved.Error).Contains("settings.theme");
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Test]
    public async Task MascotCandidate_EmptyNormalizesAndInvalidIsRefused()
    {
        UserSettingsRaw raw = new() { MascotCandidate = "  " };
        await Assert.That(raw.ToSettings().MascotCandidate).IsEqualTo("portopus");
        UserSettingsRaw custom = new() { MascotCandidate = "custom:my-otter" };
        await Assert.That(custom.ToSettings().MascotCandidate).IsEqualTo("custom:my-otter");
        await Assert.That(new UserSettings { MascotCandidate = "custom:my-otter" }.Validate().IsSuccess).IsTrue();
        await Assert.That(new UserSettings { MascotCandidate = "bosun-cat" }.Validate().IsSuccess).IsTrue();
        Result<UserSettings> bad = new UserSettings { MascotCandidate = "dragon" }.Validate();
        await Assert.That(bad.IsFailure).IsTrue();
        await Assert.That(bad.Error).Contains("settings.mascotCandidate");
        Result<UserSettings> badCustom = new UserSettings { MascotCandidate = "custom:../evil" }.Validate();
        await Assert.That(badCustom.IsFailure).IsTrue();
    }

    [Test]
    public async Task SaveAsync_PanelPreferences_RoundTripInJson()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var settings = new UserSettings
            {
                PanelsPlacement = "dock",
                PanelSide = "left",
                PanelDockWidth = 44,
                DisabledPanels = ["logs"],
                PanelShortcuts = new Dictionary<string, string> { ["tools"] = "Alt+T" },
            };
            var saved = await store.SaveAsync(new HarborConfig { Settings = settings });
            await Assert.That(saved.IsSuccess).IsTrue();
            string text = await File.ReadAllTextAsync(path);
            await Assert.That(text).Contains("\"panelsPlacement\":\"dock\"");
            await Assert.That(text).Contains("\"disabledPanels\":[\"logs\"]");
            using (var doc = System.Text.Json.JsonDocument.Parse(text))
            {
                await Assert.That(doc.RootElement.GetProperty("settings")
                    .GetProperty("panelShortcuts").GetProperty("tools").GetString()).IsEqualTo("Alt+T");
            }

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Settings.PanelsPlacement).IsEqualTo("dock");
            await Assert.That(loaded.Value.Settings.PanelSide).IsEqualTo("left");
            await Assert.That(loaded.Value.Settings.PanelDockWidth).IsEqualTo(44);
            await Assert.That(loaded.Value.Settings.DisabledPanels).IsEquivalentTo(new[] { "logs" });
            await Assert.That(loaded.Value.Settings.PanelShortcuts!["tools"]).IsEqualTo("Alt+T");

            // Legacy sidebar config still loads and validates.
            await File.WriteAllTextAsync(path, """{"settings":{"panelsPlacement":"sidebar"}}""");
            var legacy = await store.LoadAsync();
            await Assert.That(legacy.IsSuccess).IsTrue();
            await Assert.That(legacy.Value.Settings.PanelsPlacement).IsEqualTo("dock");
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Test]
    public async Task LoadAsync_MalformedPanelPreferences_AreRefused()
    {
        string path = NewTempConfigPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, """{"settings":{"disabledPanels":["NOT AN ID"]}}""");
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            await Assert.That((await store.LoadAsync()).IsFailure).IsTrue();

            await File.WriteAllTextAsync(path, """{"settings":{"panelShortcuts":{"tools":"Alt"}}}""");
            await Assert.That((await store.LoadAsync()).IsFailure).IsTrue();
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Test]
    public async Task LoadAsync_UnknownMascot_IsRefused()
    {
        string path = NewTempConfigPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, """{"settings":{"mascot":"giant"}}""");
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);

            var loaded = await store.LoadAsync();

            await Assert.That(loaded.IsFailure).IsTrue();
        }
        finally
        {
            Cleanup(path);
        }
    }
}
