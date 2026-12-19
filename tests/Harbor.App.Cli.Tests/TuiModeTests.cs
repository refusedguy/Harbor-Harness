using Harbor.App.Cli.Hosting;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     TuiMode pre-DI readers and classification.
/// </summary>
/// <remarks>
///     Process-environment mutations (HOME / HARBOR_HOME / HARBOR_TUI) put
///     this class in the shared <c>process-env</c> bucket; every test
///     restores the previous values in a finally block.
/// </remarks>
[NotInParallel("process-env")]
public class TuiModeTests
{
    [Test]
    public async Task ResolveTuiId_ReadsConfigFromHarborHomeOverride()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-home-{Guid.NewGuid():N}");
        string emptyHome = Path.Combine(Path.GetTempPath(), $"harbor-tuimode-home-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(emptyHome);
        File.WriteAllText(Path.Combine(root, "config.json"), """{"tui":"cellforge"}""");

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
                .Because("pre-DI readers must resolve HarborPaths.GetHarborHome(), not the raw user profile");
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
