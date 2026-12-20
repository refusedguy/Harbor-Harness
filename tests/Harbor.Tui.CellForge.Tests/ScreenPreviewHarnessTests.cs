using Harbor.DesignSystem;
using Harbor.TestKit;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Preview harness contract: deterministic scenarios, env-gated artifact and
/// gallery output, and the changed-golden coverage guard.
/// </summary>
[NotInParallel("pty")]
public class ScreenPreviewHarnessTests
{
    [After(Test)]
    public void RestoreRenderGlobals()
    {
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    [Test]
    public async Task PreviewScenarios_AreDeterministic_AndWriteArtifactsWhenConfigured()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborDark);

        foreach (PreviewScenario scenario in ScreenPreviewHarness.Scenarios)
        {
            string first = GridDump.ToSvg(ScreenPreviewHarness.Render(scenario));
            string second = GridDump.ToSvg(ScreenPreviewHarness.Render(scenario));
            await Assert.That(second).IsEqualTo(first);
        }

        string? outDir = Environment.GetEnvironmentVariable("HARBOR_PREVIEW_OUT");
        if (!string.IsNullOrWhiteSpace(outDir))
        {
            ScreenPreviewHarness.WriteArtifacts(outDir);
            await Assert.That(File.Exists(Path.Combine(outDir, "manifest.tsv"))).IsTrue();
            foreach (PreviewScenario scenario in ScreenPreviewHarness.Scenarios)
            {
                await Assert.That(File.Exists(Path.Combine(outDir, scenario.Name + ".svg"))).IsTrue();
                await Assert.That(File.Exists(Path.Combine(outDir, scenario.Name + ".txt"))).IsTrue();
            }
        }

        string? galleryRoot = Environment.GetEnvironmentVariable("HARBOR_PREVIEW_GALLERY");
        if (!string.IsNullOrWhiteSpace(galleryRoot))
        {
            string? changedFile = Environment.GetEnvironmentVariable("HARBOR_PREVIEW_CHANGED_GOLDENS");
            if (!string.IsNullOrWhiteSpace(changedFile))
            {
                ScreenPreviewHarness.VerifyGoldenCoverage(
                    changedFile,
                    ScreenPreviewHarness.Scenarios.Select(s => s.Name));
            }

            ScreenPreviewHarness.WriteGallery(galleryRoot);
            await Assert.That(File.Exists(Path.Combine(galleryRoot, "index.html"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(galleryRoot, "verdicts.md"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(galleryRoot, "comment.md"))).IsTrue();
        }
    }

    [Test]
    public async Task ChangedGolden_WithoutPreviewEntry_Fails()
    {
        using var scope = new TempDirScope("preview-golden");
        string changed = Path.Combine(scope.Path, "changed.txt");
        File.WriteAllLines(changed,
        [
            "tests/fixtures/celldiff/alert-inline.golden.txt",
            "tests/fixtures/celldiff/ce3-chat-screen.golden.txt",
        ]);

        var ex = Assert.Throws<InvalidOperationException>(
            () => ScreenPreviewHarness.VerifyGoldenCoverage(changed, new[] { "ce3-chat-screen" }));
        await Assert.That(ex.Message.Contains("alert-inline", StringComparison.Ordinal)).IsTrue();

        ScreenPreviewHarness.VerifyGoldenCoverage(changed, new[] { "alert-inline", "ce3-chat-screen" });
        await Assert.That(ScreenPreviewHarness.MissingGoldenPreviews(
            new[] { "tests/fixtures/celldiff/alert-inline.golden.txt" },
            new[] { "alert-inline" })).IsEmpty();
    }
}
