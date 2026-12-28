using CSharpFunctionalExtensions;
using Harbor.Abstractions.Filesystem;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Settings;
using Harbor.App.Cli.Configuration;
using Harbor.Hosting.Configuration;

namespace Harbor.App.Cli.Tests;

[NotInParallel]
public sealed class MascotCommandAndAdapterTests
{
    private static string Sample(string name) => RepoPaths.Combine("samples", "mascots", name);

    private static async Task<(int Exit, string Output, string Error)> RunMascot(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int exit = await new MascotCommand(output, error).ExecuteAsync(args);
        return (exit, output.ToString(), error.ToString());
    }

    [Test]
    public async Task Command_ValidatesSamplesAndRejectsBrokenPack()
    {
        var sdf = await RunMascot("validate", Sample("custom-demo.json"));
        await Assert.That(sdf.Exit).IsEqualTo(0);
        await Assert.That(sdf.Output).Contains("valid mascot pack 'custom-demo'");
        await Assert.That(sdf.Output).Contains("sdf: 24");

        var pixel = await RunMascot("validate", Sample("custom-pixel-demo.json"));
        await Assert.That(pixel.Exit).IsEqualTo(0);
        await Assert.That(pixel.Output).Contains("valid mascot pack 'custom-pixel-demo'");
        await Assert.That(pixel.Output).Contains("frames:");

        string badPath = Path.Combine(Path.GetTempPath(), "harbor-bad-mascot-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(badPath, """{"name":"Bad","sdfPrimitives":[{"kind":"sphere","r1":99}]}""");
            var bad = await RunMascot("validate", badPath);
            await Assert.That(bad.Exit).IsEqualTo(1);
            await Assert.That(bad.Error).Contains("between");
        }
        finally
        {
            if (File.Exists(badPath))
                File.Delete(badPath);
        }

        var usage = await RunMascot("validate");
        await Assert.That(usage.Exit).IsEqualTo(2);
    }

    [Test]
    public async Task Adapter_WiresSdfModelIntoThreeDPack()
    {
        var loaded = MascotPackLoader.LoadFile(Sample("custom-demo.json"));
        await Assert.That(loaded.IsSuccess).IsTrue();

        Result<MascotPack> baked = MascotPackAdapter.Bake(loaded.Value);

        await Assert.That(baked.IsSuccess).IsTrue();
        MascotPack pack = baked.Value;
        await Assert.That(pack.IsThreeD).IsTrue();
        await Assert.That(pack.SdfModel).IsNotNull();
        await Assert.That(pack.SdfModel!.Primitives.Length).IsEqualTo(24);
        await Assert.That(pack.SdfModel.Primitives[0].Kind).IsEqualTo(MascotSdfPrimitiveKind.Ellipsoid);
        await Assert.That(pack.SdfModel.Water).IsTrue();
        await Assert.That(pack.SdfModel.Primitives.Any(p => p.VisibleInState == MascotVisualState.Boop)).IsTrue();
    }

    [Test]
    public async Task ConfigSettingsStore_RoundTripsMascotCandidateAndAutoMode()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-ui-mascot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config.json");
        try
        {
            var store = new ConfigSettingsStore(new JsonConfigStore(path));
            var settings = UiSettings.Default with
            {
                Mascot = MascotMode.Auto,
                MascotCandidate = "custom:otter",
                MascotPack = "otter",
                Quips = MascotQuipMode.RuMemes,
                QuipLocale = "ru",
            };

            await Assert.That(store.Save(settings).IsSuccess).IsTrue();
            await Assert.That(store.Load().Value).IsEqualTo(settings);

            var config = await new JsonConfigStore(path).LoadAsync();
            await Assert.That(config.IsSuccess).IsTrue();
            await Assert.That(config.Value.Settings.Mascot).IsEqualTo(MascotDisplay.Auto);
            await Assert.That(config.Value.Settings.MascotCandidate).IsEqualTo("custom:otter");

            var bosun = settings with { Mascot = MascotMode.Panel, MascotCandidate = "bosun-cat", MascotPack = "builtin" };
            await Assert.That(store.Save(bosun).IsSuccess).IsTrue();
            await Assert.That(store.Load().Value).IsEqualTo(bosun);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task DirectoryWatcher_DetectsCreateEditAndDelete()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-watch-mascots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            int calls = 0;
            using var watcher = new MascotDirectoryWatcher(dir, () => calls++);
            watcher.Poll();
            await Assert.That(calls).IsEqualTo(0);

            string file = Path.Combine(dir, "otter.json");
            await File.WriteAllTextAsync(file, "{}");
            watcher.Poll();
            await Assert.That(calls).IsEqualTo(1);

            watcher.Poll();
            await Assert.That(calls).IsEqualTo(1);

            await File.WriteAllTextAsync(file, "{\"name\":\"Otter\"}");
            watcher.Poll();
            await Assert.That(calls).IsEqualTo(2);

            File.Delete(file);
            watcher.Poll();
            await Assert.That(calls).IsEqualTo(3);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ApplyMascotSettings_RendersTheConfiguredCandidate_NotTheStaleWelcomeSceneMascot()
    {
        using var rig = ReplTestRig.Create();
        UiSettings configured = UiSettings.Default with
        {
            Mascot = MascotMode.Auto,
            MascotCandidate = "hermit-shell",
            WelcomeScene = "auto",
        };

        // Before the fix the default ResolvedWelcomeScene (beacon-heart) forced
        // the Beacon pack even though settings selected hermit-shell.
        rig.Runner.SettingsFlow.ApplyMascotSettings(configured);

        await Assert.That(rig.Screen.Status.FooterPack.Id).IsEqualTo("hermit-shell");
        await Assert.That(rig.Screen.Timeline.Welcome.Pack.Id).IsEqualTo("hermit-shell");
    }

    [Test]
    public async Task Runner_ResolvesCandidatesAndRefreshesCatalogAfterEdit()
    {
        string home = Path.Combine(Path.GetTempPath(), "harbor-mascot-home-" + Guid.NewGuid().ToString("N"));
        string mascots = Path.Combine(home, "mascots");
        Directory.CreateDirectory(mascots);
        string? previousHome = Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable);
        try
        {
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, home);
            string packPath = Path.Combine(mascots, "demo.json");
            await File.WriteAllTextAsync(packPath,
                """{"schemaVersion":1,"name":"Demo Otter","sdfPrimitives":[{"kind":"sphere","r1":0.3,"color":"#3388FF"}]}""");

            using var rig = ReplTestRig.Create();
            UiSettings settings = UiSettings.Default with
            {
                Mascot = MascotMode.Footer,
                MascotCandidate = "custom:demo",
                MascotPack = "demo",
                Quips = MascotQuipMode.En,
                QuipLocale = "en",
            };
            rig.Runner.SettingsFlow.ApplyMascotSettings(settings);

            await Assert.That(rig.Screen.Status.FooterPack.Id).IsEqualTo("demo");
            await Assert.That(rig.Screen.Status.FooterPack.IsThreeD).IsTrue();
            await Assert.That(rig.Screen.Status.FooterPack.SdfModel).IsNotNull();
            await Assert.That(rig.Screen.Timeline.Welcome.Pack.Id).IsEqualTo("demo");

            await Assert.That(rig.Runner.SettingsFlow.ResolveActiveMascotPack(settings with { MascotCandidate = "bosun-cat", MascotPack = "builtin" }).Id)
                .IsEqualTo("bosun-cat");
            await Assert.That(rig.Runner.SettingsFlow.ResolveActiveMascotPack(settings with { MascotCandidate = "hermit-shell", MascotPack = "builtin" }).Id)
                .IsEqualTo("hermit-shell");
            await Assert.That(rig.Runner.SettingsFlow.ResolveActiveMascotPack(settings with { MascotCandidate = "portopus" }).Id)
                .IsEqualTo("portopus");

            await File.WriteAllTextAsync(packPath,
                """{"schemaVersion":1,"name":"Demo Otter v2","sdfPrimitives":[{"kind":"sphere","r1":0.3,"color":"#3388FF"}]}""");
            rig.Runner.SettingsFlow.InvalidateMascotCatalog();
            rig.Runner.SettingsFlow.ApplyMascotSettings(settings);
            await Assert.That(rig.Screen.Status.FooterPack.Name).IsEqualTo("Demo Otter v2");
            await Assert.That(rig.Screen.Timeline.Welcome.Pack.Name).IsEqualTo("Demo Otter v2");
        }
        finally
        {
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, previousHome);
            if (Directory.Exists(home))
                Directory.Delete(home, recursive: true);
        }
    }
}
