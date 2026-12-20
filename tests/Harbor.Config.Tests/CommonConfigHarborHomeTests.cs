using Harbor.Abstractions.Filesystem;
using Harbor.Application.Configuration;

namespace Harbor.Config.Tests;

/// <summary>
///     HARBOR_HOME must isolate every config file, including the per-app
///     <see cref="AppConfigBase.ConfigFilePath" /> that CliConfig reads.
/// </summary>
[NotInParallel("process-env")]
public class CommonConfigHarborHomeTests
{
    [Test]
    public async Task HarborHome_HonorsHarborHomeEnvironmentOverride()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"harbor-home-env-{Guid.NewGuid():N}");
        string? previous = Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable);
        try
        {
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, temp);

            await Assert.That(CommonConfig.HarborHome).IsEqualTo(temp);
            await Assert.That(new CommonConfig().ConfigDirectory).IsEqualTo(temp);
            await Assert.That(new TestAppConfig().ConfigDirectory).IsEqualTo(temp);
            await Assert.That(new TestAppConfig().ConfigFilePath)
                .IsEqualTo(Path.Combine(temp, "test-app.json"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, previous);
        }
    }

    private sealed record TestAppConfig : AppConfigBase
    {
        public override string AppId => "test-app";

        public override string ConfigFileName => "test-app.json";
    }
}
