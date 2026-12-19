using System.Text.Json;
using Harbor.Application.Configuration;
using Harbor.Desktop.Abstractions.Configuration;
using Harbor.Hosting.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Hosting.Tests;

/// <summary>
///     HC-04: both config stores share one file and one path-keyed lock, and
///     the composition root points them at the same HarborDir.
/// </summary>
public sealed class ConfigStoreConcurrencyTests
{
    private static string NewTempDir() =>
        Path.Combine(Path.GetTempPath(), $"harbor-config-shared-{Guid.NewGuid():N}");

    [Test]
    public async Task ConcurrentHarborAndCommonSaves_BothUpdatesSurvive()
    {
        string dir = NewTempDir();
        try
        {
            string path = Path.Combine(dir, "config.json");
            var harborStore = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var commonStore = new JsonCommonConfigStore(
                new CommonConfig { ConfigDirectory = dir },
                NullLogger<JsonCommonConfigStore>.Instance);

            var seedHarbor = HarborConfig.Default;
            seedHarbor.Provider = "anthropic";
            seedHarbor.Model = "anthropic/claude-sonnet-4";
            await Assert.That((await harborStore.SaveAsync(seedHarbor)).IsSuccess).IsTrue();
            var seedCommon = new CommonConfig { ConfigDirectory = dir, Theme = "dark", LogLevel = "error" };
            await Assert.That((await commonStore.SaveAsync(seedCommon)).IsSuccess).IsTrue();

            Task harborTask = Task.Run(async () =>
            {
                for (int i = 0; i < 40; i++)
                {
                    var result = await harborStore.UpdateAsync(c =>
                    {
                        c.MaxSteps = 20 + i;
                        c.ApiKeys["anthropic"] = "sk-" + i;
                        return c;
                    });
                    await Assert.That(result.IsSuccess).IsTrue();
                }
            });
            Task commonTask = Task.Run(async () =>
            {
                for (int i = 0; i < 40; i++)
                {
                    var result = await commonStore.UpdateAsync(c => c with
                    {
                        Theme = i % 2 == 0 ? "dark" : "light",
                        LogLevel = i % 2 == 0 ? "debug" : "info",
                    });
                    await Assert.That(result.IsSuccess).IsTrue();
                }
            });

            await Task.WhenAll(harborTask, commonTask);

            using JsonDocument doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            JsonElement root = doc.RootElement;
            await Assert.That(root.GetProperty("maxSteps").GetInt32()).IsEqualTo(59);
            await Assert.That(root.GetProperty("apiKeys").GetProperty("anthropic").GetString()).IsEqualTo("sk-39");
            await Assert.That(root.GetProperty("theme").GetString()).IsEqualTo("light");
            await Assert.That(root.GetProperty("logLevel").GetString()).IsEqualTo("info");

            var harborLoaded = await harborStore.LoadAsync();
            await Assert.That(harborLoaded.IsSuccess).IsTrue();
            await Assert.That(harborLoaded.Value.MaxSteps).IsEqualTo(59);
            await Assert.That(harborLoaded.Value.ApiKeys["anthropic"]).IsEqualTo("sk-39");

            var commonLoaded = await commonStore.LoadAsync();
            await Assert.That(commonLoaded.IsSuccess).IsTrue();
            await Assert.That(commonLoaded.Value.Theme).IsEqualTo("light");
            await Assert.That(commonLoaded.Value.LogLevel).IsEqualTo("info");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task ConfigurationModule_HarborStoreUsesOptionsHarborDir()
    {
        string dir = NewTempDir();
        try
        {
            var services = new ServiceCollection();
            services.AddHarbor(new HarborComposeOptions
            {
                HarborDir = dir,
                DefaultStorageBackend = "memory",
                DefaultTuiRenderer = "plain",
            });
            using ServiceProvider sp = services.BuildServiceProvider();
            var store = sp.GetRequiredService<IConfigStore>();

            var saved = await store.SaveAsync(new HarborConfig { Provider = "anthropic", MaxSteps = 33 });

            await Assert.That(saved.IsSuccess).IsTrue();
            string expectedPath = Path.Combine(dir, "config.json");
            await Assert.That(File.Exists(expectedPath)).IsTrue();
            using JsonDocument doc = JsonDocument.Parse(await File.ReadAllTextAsync(expectedPath));
            await Assert.That(doc.RootElement.GetProperty("maxSteps").GetInt32()).IsEqualTo(33);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
