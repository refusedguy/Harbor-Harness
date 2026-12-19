using System.Text.Json;
using Harbor.Abstractions.Permissions;
using Harbor.Application.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Config.Tests;

/// <summary>
///     HC-04: the Harbor config store shares config.json with the CommonConfig
///     store, so its save must be atomic and preserve foreign keys.
/// </summary>
public sealed class ConfigStorePersistenceTests
{
    private static string NewTempConfigPath() =>
        Path.Combine(Path.GetTempPath(), $"harbor-config-persist-{Guid.NewGuid():N}", "config.json");

    private static void DeleteTempConfig(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        string? dir = Path.GetDirectoryName(path);
        if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    [Test]
    public async Task SaveAsync_PreservesForeignKeysFromSharedConfigFile()
    {
        string path = NewTempConfigPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path,
                """
                {
                  "configVersion": "1",
                  "theme": "dark",
                  "storagePath": "/tmp/harbor-sessions",
                  "enableFileLogging": false,
                  "customFutureField": 123
                }
                """);

            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = HarborConfig.Default;
            config.MaxSteps = 77;

            var saved = await store.SaveAsync(config);

            await Assert.That(saved.IsSuccess).IsTrue();
            using JsonDocument doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            JsonElement root = doc.RootElement;
            await Assert.That(root.GetProperty("maxSteps").GetInt32()).IsEqualTo(77);
            await Assert.That(root.GetProperty("configVersion").GetString()).IsEqualTo("1");
            await Assert.That(root.GetProperty("theme").GetString()).IsEqualTo("dark");
            await Assert.That(root.GetProperty("storagePath").GetString()).IsEqualTo("/tmp/harbor-sessions");
            await Assert.That(root.GetProperty("enableFileLogging").GetBoolean()).IsFalse();
            await Assert.That(root.GetProperty("customFutureField").GetInt32()).IsEqualTo(123);
        }
        finally
        {
            DeleteTempConfig(path);
        }
    }

    [Test]
    public async Task SaveAsync_DoesNotEraseSharedLogLevel()
    {
        string path = NewTempConfigPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, """{"logLevel":"debug","theme":"dark"}""");

            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var saved = await store.SaveAsync(HarborConfig.Default);

            await Assert.That(saved.IsSuccess).IsTrue();
            string persisted = await File.ReadAllTextAsync(path);
            using JsonDocument doc = JsonDocument.Parse(persisted);
            await Assert.That(doc.RootElement.GetProperty("logLevel").GetString()).IsEqualTo("debug");
            await Assert.That(persisted.Contains("\"logLevel\":null", StringComparison.Ordinal)).IsFalse()
                .Because("the Harbor raw DTO must not own or null out the shared logLevel key");
        }
        finally
        {
            DeleteTempConfig(path);
        }
    }

    [Test]
    public async Task SaveAsync_RefusesProtectedPathPermissionRule()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = HarborConfig.Default;
            config.Permissions["code"] = new List<PermissionRule>
            {
                new("write", ".harbor/config.json", PermissionAction.Allow),
            };

            var saved = await store.SaveAsync(config);

            await Assert.That(saved.IsFailure).IsTrue();
            await Assert.That(saved.Error).Contains("protected path");
            await Assert.That(File.Exists(path)).IsFalse()
                .Because("the refusal must happen before the file is touched");
        }
        finally
        {
            DeleteTempConfig(path);
        }
    }

    [Test]
    public async Task SaveAsync_WritesAtomically_ReadersNeverSeePartialJson()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = HarborConfig.Default;
            for (int i = 0; i < 300; i++)
            {
                config.ApiKeys["k" + i] = "v" + new string('x', 32);
            }
            await Assert.That((await store.SaveAsync(config)).IsSuccess).IsTrue();

            using var cts = new CancellationTokenSource();
            var parseFailures = new List<string>();
            Task reader = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested && parseFailures.Count == 0)
                {
                    try
                    {
                        string text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                        using JsonDocument _ = JsonDocument.Parse(text);
                    }
                    catch (Exception ex) when (ex is JsonException or IOException)
                    {
                        parseFailures.Add(ex.Message);
                    }
                }
            });

            for (int i = 0; i < 60; i++)
            {
                config.MaxSteps = 10 + (i % 80);
                await store.SaveAsync(config);
            }
            cts.Cancel();
            await reader;

            await Assert.That(parseFailures).IsEmpty()
                .Because("atomic temp-write plus overwrite-move must never expose a torn config.json");
            string?[] leftovers = Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp");
            await Assert.That(leftovers).IsEmpty()
                .Because("a successful save must not leave a sibling temp file behind");
        }
        finally
        {
            DeleteTempConfig(path);
        }
    }

    [Test]
    public async Task WriteAtomicAsync_FailedMove_CleansTempFileAndKeepsDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-config-atomic-{Guid.NewGuid():N}");
        string targetDirectory = Path.Combine(root, "config.json");
        try
        {
            Directory.CreateDirectory(targetDirectory);
            bool threw = false;
            try
            {
                await ConfigFilePersistence.WriteAtomicAsync(targetDirectory, "{}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                threw = true;
            }

            await Assert.That(threw).IsTrue();
            await Assert.That(Directory.Exists(targetDirectory)).IsTrue();
            string[] tempFiles = Directory.GetFiles(root, "*.tmp");
            await Assert.That(tempFiles).IsEmpty()
                .Because("the temp sibling must be removed when the atomic replace fails");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
