using System.Text.Json;
using Harbor.App.Cli.Commands;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Built-in <c>harbor ui-debug</c> gallery: matrix coverage validation, owner
///     regression scenarios, deterministic artifact generation and the historical
///     <c>harbor ui</c>/<c>harbor ui debug</c> entry spellings.
/// </summary>
[NotInParallel]
public sealed class UiDebugGalleryTests : CafVerbTestBase
{
    [Test]
    public async Task Gallery_CoversMatrixAndOwnerRegressions()
    {
        IReadOnlyList<string> errors = UiDebugGallery.Validate(UiDebugGallery.All);
        await Assert.That(errors).IsEmpty();
        await Assert.That(UiDebugGallery.All.Count).IsGreaterThan(100);

        CellForgePanelRegistry registry = CellForgePanelRegistry.CreateDefault();
        foreach (var provider in registry.Registry.All)
        {
            await Assert.That(UiDebugGallery.All.Any(s => s.Tags.Contains("panel:" + provider.Id, StringComparer.OrdinalIgnoreCase))).IsTrue()
                .Because("every registered builtin panel must have gallery scenarios");
        }

        foreach (string category in SettingsWindow.CategoryTitles)
        {
            await Assert.That(UiDebugGallery.All.Any(s => s.Tags.Contains("settings:" + category.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase))).IsTrue()
                .Because("every settings category must have a gallery scenario");
        }

        foreach (string regression in new[]
        {
            "regression:overlapping-mascot-welcome",
            "regression:sidebars-squeezing-stage",
            "regression:panel-layouts",
            "regression:settings-naming",
        })
        {
            await Assert.That(UiDebugGallery.All.Any(s => s.Tags.Contains(regression, StringComparer.OrdinalIgnoreCase))).IsTrue()
                .Because("owner-reported regression state must be covered: " + regression);
        }
    }

    [Test]
    public async Task Gallery_ValidationDetectsMissingMatrixAndDuplicates()
    {
        UiDebugGalleryScenario first = UiDebugGallery.All[0];
        IReadOnlyList<string> errors = UiDebugGallery.Validate([first, first]);
        await Assert.That(errors.Any(e => e.Contains("duplicate scenario id", StringComparison.Ordinal))).IsTrue();
        await Assert.That(errors.Any(e => e.Contains("matrix gap:", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Gallery_ValidateRunsRepresentativeScenariosWithoutWriting()
    {
        const string selected = string.Join(",", new[]
        {
            "welcome-scene-auto",
            "welcome-legacy-140x40",
            "workspace-streaming",
            "settings-category-panels",
            "palette-root-grouped",
            "panel-help",
            "panel-todo-list",
            "panel-file-tree",
            "panel-logs",
            "panel-subagents",
            "overlay-model-picker-ready",
            "overlay-session-picker-ready",
            "overlay-provider-auth-entry",
            "layout-left-140x40",
            "flow-panel-file-tree",
            "flow-panel-diff-detail",
            "regression-settings-naming",
        });

        var result = await CaptureAsync(() => CafUiDebugCommands.Cli(["--validate", "--scenario", selected]));
        await Assert.That(result.Exit).IsEqualTo(0);
        await Assert.That(result.Out).Contains("validate: 17/17 scenarios");
        await Assert.That(result.Out).Contains("errors=0");
    }

    [Test]
    public async Task Gallery_SingleScenario_WritesDeterministicBundle()
    {
        string dirOne = Path.Combine(Path.GetTempPath(), "harbor-ui-gallery-" + Guid.NewGuid().ToString("N"));
        string dirTwo = Path.Combine(Path.GetTempPath(), "harbor-ui-gallery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = await CaptureAsync(() => CafUiDebugCommands.Cli(["--scenario", "welcome-legacy-140x40", "--out", dirOne]));
            var second = await CaptureAsync(() => CafUiDebugCommands.Cli(["--scenario", "welcome-legacy-140x40", "--out", dirTwo]));
            await Assert.That(first.Exit).IsEqualTo(0);
            await Assert.That(second.Exit).IsEqualTo(0);
            await Assert.That(first.Out).Contains("gallery: 1 scenarios");

            string manifestPath = Path.Combine(dirOne, "manifest.json");
            string indexPath = Path.Combine(dirOne, "index.html");
            string pngPath = Path.Combine(dirOne, "screenshots", "welcome-legacy-140x40-f01.png");
            string sheetPath = Path.Combine(dirOne, "contact-sheets", "welcome-01.png");
            foreach (string path in new[]
            {
                manifestPath,
                indexPath,
                pngPath,
                sheetPath,
                Path.Combine(dirOne, "frames", "welcome-legacy-140x40.jsonl"),
                Path.Combine(dirOne, "frames", "welcome-legacy-140x40.txt"),
                Path.Combine(dirOne, "frames", "welcome-legacy-140x40.ansi"),
            })
            {
                await Assert.That(File.Exists(path)).IsTrue().Because("missing artifact " + path);
            }

            byte[] png = await File.ReadAllBytesAsync(pngPath);
            await Assert.That(png.Length).IsGreaterThan(64);
            await Assert.That(png[0]).IsEqualTo((byte)0x89);
            await Assert.That(png[1]).IsEqualTo((byte)0x50);
            await Assert.That(png[2]).IsEqualTo((byte)0x4E);
            await Assert.That(png[3]).IsEqualTo((byte)0x47);

            using (JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath)))
            {
                JsonElement root = document.RootElement;
                await Assert.That(root.GetProperty("validation").GetProperty("ok").GetBoolean()).IsTrue();
                await Assert.That(root.GetProperty("scenarios").GetArrayLength()).IsEqualTo(1);
                JsonElement scenario = root.GetProperty("scenarios")[0];
                await Assert.That(scenario.GetProperty("id").GetString()).IsEqualTo("welcome-legacy-140x40");
                await Assert.That(scenario.GetProperty("frameCount").GetInt32()).IsEqualTo(1);
                await Assert.That(scenario.GetProperty("frames")[0].GetProperty("image").GetString())
                    .IsEqualTo("screenshots/welcome-legacy-140x40-f01.png");
                await Assert.That(scenario.GetProperty("frames")[0].GetProperty("fingerprint").GetString())
                    .IsNotEmpty();
            }

            string indexOne = await File.ReadAllTextAsync(indexPath);
            await Assert.That(indexOne).Contains("welcome-legacy-140x40");
            await Assert.That(indexOne).Contains("contact-sheets/welcome-01.png");
            await Assert.That(indexOne).IsEqualTo(await File.ReadAllTextAsync(Path.Combine(dirTwo, "index.html")));
            await Assert.That(await File.ReadAllTextAsync(manifestPath))
                .IsEqualTo(await File.ReadAllTextAsync(Path.Combine(dirTwo, "manifest.json")));
            byte[] pngTwo = await File.ReadAllBytesAsync(Path.Combine(dirTwo, "screenshots", "welcome-legacy-140x40-f01.png"));
            await Assert.That(png.AsSpan().SequenceEqual(pngTwo)).IsTrue();
        }
        finally
        {
            if (Directory.Exists(dirOne))
            {
                Directory.Delete(dirOne, recursive: true);
            }

            if (Directory.Exists(dirTwo))
            {
                Directory.Delete(dirTwo, recursive: true);
            }
        }
    }

    [Test]
    public async Task Gallery_ListAndAlias_AreDiscoverable()
    {
        var list = await CaptureAsync(() => CafUiDebugCommands.Cli(["--list"]));
        await Assert.That(list.Exit).IsEqualTo(0);
        await Assert.That(list.Out).Contains("harbor ui-debug gallery:");
        await Assert.That(list.Out).Contains("validation: ok");
        await Assert.That(list.Out).Contains("regression-mascot-welcome-overlap");
        await Assert.That(list.Out).Contains("[panels]");

        bool resolved = global::Harbor.App.Cli.Program.TryResolveEntryVerb("ui", out string verbName);
        await Assert.That(resolved).IsTrue();
        await Assert.That(verbName).IsEqualTo("ui-debug");

        var viaDebug = await CaptureAsync(() => CafUiDebugCommands.Cli(["debug", "--validate", "--scenario", "panel-help"]));
        await Assert.That(viaDebug.Exit).IsEqualTo(0);
        await Assert.That(viaDebug.Out).Contains("validate: 1/1 scenarios");
    }

    [Test]
    public async Task Gallery_UnknownSelectorFailsClosed()
    {
        var result = await CaptureAsync(() => CafUiDebugCommands.Cli(["--scenario", "no-such-scenario-xyz"]));
        await Assert.That(result.Exit).IsEqualTo(1);
        await Assert.That(result.Err).Contains("select scenarios");
    }
}
