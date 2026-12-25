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
    public Task ResolveTuiId_MigratesLegacyUnmarkedAnsiDefault() =>
        AssertResolveTuiIdWithConfigAsync(
            """{"tui":"ansi"}""",
            "cellforge",
            "legacy builds wrote the old default ansi on every save; it must not force line mode");

    [Test]
    public Task ResolveTuiId_MigratesLegacyUnmarkedPlainDefault() =>
        AssertResolveTuiIdWithConfigAsync(
            """{"tui":"plain"}""",
            "cellforge",
            "unmarked legacy plain default must not force line mode");

    [Test]
    public Task ResolveTuiId_HonorsExplicitMarkedAnsiSelection() =>
        AssertResolveTuiIdWithConfigAsync(
            """{"tui":"ansi","tuiExplicit":true}""",
            "ansi",
            "/tui records tuiExplicit so an explicit line-mode selection survives restart");

    [Test]
    public Task ResolveTuiId_HonorsExplicitMarkedPlainSelection() =>
        AssertResolveTuiIdWithConfigAsync(
            """{"tui":"plain","tuiExplicit":true}""",
            "plain",
            "/tui records tuiExplicit so an explicit plain selection survives restart");

    [Test]
    public async Task ResolveTuiId_CurrentMachineLegacyConfigShape_SelectsCellForgeOnTty()
    {
        // Owner machine shape: full config.json with legacy "tui":"ansi" and
        // no ~/.harbor/cli.json.
        const string legacyConfigJson = """
            {
              "provider": "kilocode",
              "model": "kilocode/tencent/hy3:free",
              "agent": "code",
              "tui": "ansi",
              "storage": "jsonl",
              "onboarded": true
            }
            """;
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-machine-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-machine-home-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);
        File.WriteAllText(Path.Combine(root, "config.json"), legacyConfigJson);

        string? previousHome = Environment.GetEnvironmentVariable("HOME");
        string? previousHarborHome = Environment.GetEnvironmentVariable("HARBOR_HOME");
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HOME", emptyHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", root);
            Environment.SetEnvironmentVariable("HARBOR_TUI", null);

            await Assert.That(File.Exists(Path.Combine(root, "cli.json"))).IsFalse()
                .Because("the owner machine has no cli.json; only the legacy config.json shape exists");
            await Assert.That(TuiMode.ResolveTuiId()).IsEqualTo("cellforge");
            await Assert.That(TuiMode.IsCellForgeSelected(interactiveTerminal: true)).IsTrue()
                .Because("bare harbor on an interactive TTY must enter CellForge");
            await Assert.That(TuiMode.WillEnterInteractiveTui([], interactiveTerminal: true)).IsTrue()
                .Because("interactive-tui must be True so the console logger is suppressed");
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
    public async Task ExplicitEnvTui_OverridesMarkedCellForgeConfig()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-env-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-env-home-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);
        File.WriteAllText(
            Path.Combine(root, "config.json"),
            """{"tui":"cellforge","tuiExplicit":true}""");

        string? previousHome = Environment.GetEnvironmentVariable("HOME");
        string? previousHarborHome = Environment.GetEnvironmentVariable("HARBOR_HOME");
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HOME", emptyHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", root);

            foreach (string lineTui in new[] { "plain", "ansi" })
            {
                Environment.SetEnvironmentVariable("HARBOR_TUI", lineTui);

                await Assert.That(TuiMode.ResolveTuiId()).IsEqualTo(lineTui);
                await Assert.That(TuiMode.IsCellForgeSelected(interactiveTerminal: true)).IsFalse()
                    .Because($"HARBOR_TUI={lineTui} is an explicit opt-out from CellForge");
                await Assert.That(TuiMode.WillEnterInteractiveTui([], interactiveTerminal: true)).IsFalse()
                    .Because($"HARBOR_TUI={lineTui} must keep line mode and console logging");
            }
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
    public async Task ExplicitMarkedLineModeConfig_KeepsLineModeOnTty()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-marked-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-marked-home-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);
        File.WriteAllText(
            Path.Combine(root, "config.json"),
            """{"tui":"ansi","tuiExplicit":true}""");

        string? previousHome = Environment.GetEnvironmentVariable("HOME");
        string? previousHarborHome = Environment.GetEnvironmentVariable("HARBOR_HOME");
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HOME", emptyHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", root);
            Environment.SetEnvironmentVariable("HARBOR_TUI", null);

            await Assert.That(TuiMode.ResolveTuiId()).IsEqualTo("ansi");
            await Assert.That(TuiMode.IsCellForgeSelected(interactiveTerminal: true)).IsFalse();
            await Assert.That(TuiMode.WillEnterInteractiveTui([], interactiveTerminal: true)).IsFalse();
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
    public async Task NonTty_WithLegacyConfig_FallsBackToLineMode()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-nontty-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-nontty-home-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);
        File.WriteAllText(
            Path.Combine(root, "config.json"),
            """{"tui":"ansi"}""");

        string? previousHome = Environment.GetEnvironmentVariable("HOME");
        string? previousHarborHome = Environment.GetEnvironmentVariable("HARBOR_HOME");
        string? previousTui = Environment.GetEnvironmentVariable("HARBOR_TUI");
        try
        {
            Environment.SetEnvironmentVariable("HOME", emptyHome);
            Environment.SetEnvironmentVariable("HARBOR_HOME", root);
            Environment.SetEnvironmentVariable("HARBOR_TUI", null);

            await Assert.That(TuiMode.IsCellForgeSelected(interactiveTerminal: false)).IsFalse()
                .Because("redirected stdin/stdout or CI must not enter the interactive TUI");
            await Assert.That(TuiMode.WillEnterInteractiveTui([], interactiveTerminal: false)).IsFalse()
                .Because("non-TTY keeps the console logger and line REPL");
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
