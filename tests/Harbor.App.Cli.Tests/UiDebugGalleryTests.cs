using System.Text.Json;
using Harbor.App.Cli.Commands;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Assertions;
using TUnit.Core;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Panels;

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

        HarborPanelCatalog registry = HarborPanelCatalog.CreateDefault();
        foreach (var provider in registry.Registry.All)
        {
            await Assert.That(UiDebugGallery.All.Any(s => s.Tags.Contains("panel:" + provider.Id, StringComparer.OrdinalIgnoreCase))).IsTrue()
                .Because("every registered builtin panel must have gallery scenarios");
        }

        foreach (string category in SettingsCatalog.CategoryTitles)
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
        string selected = string.Join(",", new[]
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

    private static UiDebugGalleryScenario Scenario(string id) =>
        UiDebugGallery.All.Single(entry => entry.Id == id);

    private static IReadOnlyList<UiDebugSnapshot> RunScenario(string id)
    {
        UiDebugGalleryScenario entry = Scenario(id);
        using var session = new UiDebugSession(entry.Scenario);
        var result = session.Run();
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error);
        }

        return result.Value;
    }

    private static string GridText(UiDebugSnapshot snapshot) =>
        string.Join("\n", snapshot.Grid ?? Array.Empty<string>());

    [Test]
    public async Task Gallery_ToastScenariosPaintToastInCapturedFrame()
    {
        foreach ((string id, string expected) in new[]
                 {
                     ("workspace-toast-info", "session autosaved"),
                     ("workspace-toast-success", "settings saved"),
                     ("workspace-toast-warning", "cache miss detected"),
                     ("workspace-toast-error", "failed to save key"),
                     ("workspace-copy-toast", "скопировано"),
                 })
        {
            IReadOnlyList<UiDebugSnapshot> frames = RunScenario(id);
            UiDebugSnapshot last = frames[^1];
            await Assert.That(last.Toasts.Active).IsGreaterThan(0).Because(id + " must keep the toast active");
            await Assert.That(GridText(last)).Contains(expected).Because(id + " screenshot must contain the toast");
        }
    }

    [Test]
    public async Task Gallery_WelcomeHidesShellSidebarAndKeepsMascotDockInPanelPage()
    {
        UiDebugSnapshot welcome = RunScenario("welcome-scene-auto")[^1];
        UiDebugPanel shellSidebar = welcome.Panels.Single(p => p.Id == SideBarPanel.ShellSidebarId);
        await Assert.That(shellSidebar.Visible).IsFalse();
        await Assert.That(shellSidebar.Rect.Width).IsEqualTo(0);
        UiDebugPanel contextSidebar = welcome.Panels.Single(p => p.Id == SideBarPanel.DefaultId);
        await Assert.That(contextSidebar.Visible).IsFalse();
        await Assert.That(GridText(welcome)).DoesNotContain("(no sessions)");
        await Assert.That(GridText(welcome)).DoesNotContain("Sessions (");

        UiDebugSnapshot panelPage = RunScenario("panel-diagnostics-page")[^1];
        UiDebugPanel mascot = panelPage.Panels.Single(p => p.Id == "chat.mascot");
        await Assert.That(mascot.Visible).IsTrue();
        await Assert.That(mascot.Rect.Width).IsGreaterThan(0);
        await Assert.That(mascot.Rect.Height).IsGreaterThan(0);
    }

    [Test]
    public async Task Gallery_MascotStatesAbortAndRestoredDifferOnDockedMascot()
    {
        UiDebugSnapshot abort = RunScenario("mascot-state-abort")[^1];
        UiDebugSnapshot restored = RunScenario("mascot-state-restored")[^1];
        UiDebugPanel abortMascot = abort.Panels.Single(p => p.Id == "chat.mascot");
        UiDebugPanel restoredMascot = restored.Panels.Single(p => p.Id == "chat.mascot");
        await Assert.That(abortMascot.Visible).IsTrue();
        await Assert.That(restoredMascot.Visible).IsTrue();
        await Assert.That(abortMascot.Rect.Width).IsGreaterThan(0);
        await Assert.That(restoredMascot.Rect.Width).IsGreaterThan(0);
        await Assert.That(UiDebugArtifacts.RenderPng(abort).AsSpan().SequenceEqual(
            UiDebugArtifacts.RenderPng(restored))).IsFalse();
    }

    [Test]
    public async Task Gallery_DiffDialogsAndSettingsEscFlowAreTruthful()
    {
        UiDebugSnapshot select = RunScenario("workspace-dialog-select")[^1];
        string selectArt = GridText(select);
        await Assert.That(selectArt).Contains("feature/ui-debug");
        await Assert.That(selectArt).Contains("release/0.10");
        await Assert.That(selectArt).DoesNotContain("› OK");

        UiDebugSnapshot confirm = RunScenario("workspace-dialog-confirm")[^1];
        string confirmArt = GridText(confirm);
        await Assert.That(confirmArt).Contains("[OK]");
        await Assert.That(confirmArt).DoesNotContain("› OK");
        await Assert.That(confirmArt.Split("[OK]").Length - 1).IsEqualTo(1);

        UiDebugSnapshot approval = RunScenario("workspace-dialog-approval-diff")[^1];
        string approvalArt = GridText(approval);
        await Assert.That(approvalArt).Contains("permission required");
        await Assert.That(approvalArt).Contains("Allow once");
        await Assert.That(approvalArt).Contains("Program.cs");

        IReadOnlyList<UiDebugSnapshot> escFrames = RunScenario("flow-settings-esc-back");
        await Assert.That(escFrames.Count).IsEqualTo(3);
        await Assert.That(escFrames[0].Settings!.Open).IsTrue();
        await Assert.That(escFrames[0].Settings.FocusOnControls).IsTrue();
        await Assert.That(escFrames[1].Settings!.Open).IsTrue();
        await Assert.That(escFrames[1].Settings.FocusOnControls).IsFalse();
        await Assert.That(escFrames[2].Settings!.Open).IsFalse();

        UiDebugSnapshot diff = RunScenario("workspace-inline-diff")[^1];
        UiDebugSnapshot collapsedDiff = RunScenario("workspace-inline-diff-collapsed")[^1];
        await Assert.That(GridText(diff)).IsNotEqualTo(GridText(collapsedDiff));
        UiDebugSnapshot split = RunScenario("diff-preview-page-split")[^1];
        await Assert.That(GridText(split)).Contains("split");
    }

    [Test]
    public async Task Gallery_KittyScenariosCarryRealInlineImagesAndCompositePng()
    {
        UiDebugSnapshot workspace = RunScenario("mascot-kitty-workspace")[^1];
        await Assert.That(workspace.Images).IsNotNull();
        await Assert.That(workspace.Images!.Count).IsGreaterThan(0);
        byte[] png = Convert.FromBase64String(workspace.Images[0].PngBase64);
        await Assert.That(png[0]).IsEqualTo((byte)0x89);
        await Assert.That(png[1]).IsEqualTo((byte)0x50);
        await Assert.That(UiDebugArtifacts.RenderPng(workspace).AsSpan().SequenceEqual(
            UiDebugArtifacts.RenderPng(workspace.WithoutImages()))).IsFalse();

        UiDebugSnapshot legacyWelcome = RunScenario("welcome-kitty-legacy")[^1];
        await Assert.That(legacyWelcome.Images).IsNotNull();
        await Assert.That(legacyWelcome.Images!.Count).IsGreaterThan(0);
        UiDebugSnapshot stageWelcome = RunScenario("welcome-kitty-stage")[^1];
        await Assert.That(stageWelcome.Images).IsNotNull();
        await Assert.That(stageWelcome.Images!.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task Gallery_UnknownSelectorFailsClosed()
    {
        var result = await CaptureAsync(() => CafUiDebugCommands.Cli(["--scenario", "no-such-scenario-xyz"]));
        await Assert.That(result.Exit).IsEqualTo(1);
        await Assert.That(result.Err).Contains("select scenarios");
    }
}
