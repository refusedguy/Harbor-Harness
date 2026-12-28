using CSharpFunctionalExtensions;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;

namespace Harbor.App.Cli.Tests;

/// <summary>Composition-root loader reads HARBOR_WELCOME_SCENES through the AOT-safe parser.</summary>
[NotInParallel]
public sealed class WelcomeSceneDslLoaderTests
{
    [Test]
    public async Task Load_ReadsVersionedDocument_AndReportsParseFailures()
    {
        string path = Path.Combine(Path.GetTempPath(), "harbor-welcome-scenes-" + Guid.NewGuid().ToString("N") + ".json");
        string? previous = Environment.GetEnvironmentVariable("HARBOR_WELCOME_SCENES");
        try
        {
            Environment.SetEnvironmentVariable("HARBOR_WELCOME_SCENES", path);
            Result<WelcomeSceneDslDocument> missing = WelcomeSceneTuningFile.Load();
            await Assert.That(missing.IsSuccess).IsTrue();
            await Assert.That(missing.Value.Scenes.Count).IsEqualTo(0);

            await File.WriteAllTextAsync(path, """
            {
              "version": 1,
              "scenes": {
                "beacon-heart": {
                  "motionScale": 1.25,
                  "elements": [
                    { "kind": "rect", "x": 0, "y": 0, "width": 0.2, "height": 0.2, "color": "#112233" }
                  ]
                }
              }
            }
            """);
            Result<WelcomeSceneDslDocument> loaded = WelcomeSceneTuningFile.Load();
            await Assert.That(loaded.IsSuccess).IsTrue();
            WelcomeSceneDslScene scene = loaded.Value.Scenes[WelcomeSceneId.BeaconHeart];
            await Assert.That(scene.Tuning.MotionScale).IsEqualTo(1.25f);
            await Assert.That(scene.Elements?.Count).IsEqualTo(1);

            await File.WriteAllTextAsync(path, """{"version":99,"scenes":{}}""");
            Result<WelcomeSceneDslDocument> invalid = WelcomeSceneTuningFile.Load();
            await Assert.That(invalid.IsFailure).IsTrue();
            await Assert.That(invalid.Error).Contains("unsupported schema version 99");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HARBOR_WELCOME_SCENES", previous);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
