using Harbor.App.Cli.Hosting;
using Harbor.Hosting;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     TuiMode pre-DI readers and classification.
/// </summary>
/// <remarks>
///     Process-environment mutations (HOME / HARBOR_HOME / HARBOR_TUI) are
///     process-wide, so this class takes the bare exclusive form rather than a
///     keyed peer group: it must not overlap any host-building test in this
///     assembly (for example the CAF console-capturing tests). Every test
///     restores the previous values in a finally block.
/// </remarks>
[NotInParallel]
public class TuiModeTests
{
    [Test]
    public async Task ResolveTuiId_ReadsConfigFromHarborHomeOverride()
    {
        const string expected = "cellforge";
        await AssertResolveTuiIdWithConfigAsync(
            """{"tui":"cellforge"}""",
            expected,
            "pre-DI readers must resolve HarborPaths.GetHarborHome(), not the raw user profile");
    }

    [Test]
    public async Task GetSelectableBackendIds_DerivesFromCompiledRegistry()
    {
        HashSet<string> expected = TuiBackendRegistry.Build().Values
            .Select(static factory => factory.BackendId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<string> ids = TuiMode.GetSelectableBackendIds();

        await Assert.That(ids.Contains("cellforge")).IsTrue();
        await Assert.That(ids.Contains("plain")).IsTrue();
        await Assert.That(ids.Contains("ansi")).IsTrue();
        await Assert.That(ids.Contains("consoleex")).IsFalse()
            .Because("aliases are input spellings only; the picker lists canonical backend ids");
        await Assert.That(expected.All(id => ids.Contains(id, StringComparer.OrdinalIgnoreCase))).IsTrue();
        await Assert.That(ids.Distinct(StringComparer.OrdinalIgnoreCase).Count()).IsEqualTo(ids.Count);
    }

    [Test]
    public async Task IsInteractiveTuiId_DerivesFromCompiledRegistry()
    {
        bool spectreCompiled = TuiBackendRegistry.Build().ContainsKey("spectre");

        await Assert.That(TuiMode.IsInteractiveTuiId("cellforge")).IsTrue();
        await Assert.That(TuiMode.IsInteractiveTuiId("consoleex")).IsTrue()
            .Because("consoleex stays an accepted alias of cellforge");
        await Assert.That(TuiMode.IsInteractiveTuiId("plain")).IsFalse();
        await Assert.That(TuiMode.IsInteractiveTuiId("ansi")).IsFalse();
        await Assert.That(TuiMode.IsInteractiveTuiId("not-a-backend")).IsFalse();
        await Assert.That(TuiMode.IsInteractiveTuiId("spectre")).IsEqualTo(spectreCompiled)
            .Because("an id absent from the compiled registry falls back and must not suppress logging");
    }

    [Test]
    public Task ResolveTuiId_HonorsPersistedNonCellForgeBackend() =>
        AssertResolveTuiIdWithConfigAsync(
            """{"tui":"ansi"}""",
            "ansi",
            "/tui persists every backend id under config.json tui; startup must honor it");

    [Test]
    public async Task ResolveTuiId_DefaultsToCellForgeWhenNoRendererIsConfigured()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-default-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-default-home-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);

        string? previousHome = Environment.GetEnvironmentVariable("HOME");
        string? previousHarborHome = Environment.GetEnvironmentVariable("HARBOR_HOME");
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HOME", emptyHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", root);
            Environment.SetEnvironmentVariable("HARBOR_TUI", null);

            string resolved = TuiMode.ResolveTuiId();

            await Assert.That(resolved).IsEqualTo("cellforge")
                .Because("bare harbor on a TTY defaults to CellForge, not the line REPL");
            await Assert.That(TuiMode.IsInteractiveTuiId(resolved)).IsTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", previousHarborHome);
            Environment.SetEnvironmentVariable("HARBOR_TUI", previousTui);
            TryDelete(root);
            TryDelete(emptyHome);
        }
    }

    private static async Task AssertResolveTuiIdWithConfigAsync(
        string configJson, string expectedId, string because)
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-config-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);
        File.WriteAllText(Path.Combine(root, "config.json"), configJson);

        string? previousHome = Environment.GetEnvironmentVariable("HOME");
        string? previousHarborHome = Environment.GetEnvironmentVariable("HARBOR_HOME");
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HOME", emptyHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", root);
            Environment.SetEnvironmentVariable("HARBOR_TUI", null);

            string resolved = TuiMode.ResolveTuiId();

            await Assert.That(resolved).IsEqualTo(expectedId).Because(because);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", previousHarborHome);
            Environment.SetEnvironmentVariable("HARBOR_TUI", previousTui);
            TryDelete(root);
            TryDelete(emptyHome);
        }
    }

    [Test]
    public async Task ResolveTuiId_CanonicalizesLegacyConsoleExAlias()
    {
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HARBOR_TUI", "consoleex");
            string resolved = TuiMode.ResolveTuiId();
            await Assert.That(resolved).IsEqualTo("cellforge")
                .Because("the legacy alias stays accepted as input and resolves to the canonical id");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HARBOR_TUI", previousTui);
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
