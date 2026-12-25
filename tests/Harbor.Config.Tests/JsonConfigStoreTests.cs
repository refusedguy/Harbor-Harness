using Harbor.Abstractions.Permissions;
using Harbor.Application.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
namespace Harbor.Config.Tests;
/// <summary>
///     Tests for JsonConfigStore — file-based HarborConfig persistence.
/// </summary>
public class JsonConfigStoreTests
{
    private static string NewTempConfigPath() =>
        Path.Combine(Path.GetTempPath(), $"harbor-config-{Guid.NewGuid():N}", "config.json");

    private static string WriteTempConfig(string json)
    {
        string path = NewTempConfigPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    [Test]
    public async Task LoadAsync_ExistingFile_ReturnsDeserializedConfig()
    {
        string json = """
                      {
                        "provider": "anthropic",
                        "model": "anthropic/claude-opus-4",
                        "agent": "code",
                        "tui": "ansi",
                        "storage": "jsonl",
                        "onboarded": true,
                        "apiKeys": {
                          "anthropic": "sk-ant-xxx"
                        },
                        "maxSteps": 30,
                        "costLimit": 5.0
                      }
                      """;
        string path = WriteTempConfig(json);
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var result = await store.LoadAsync();

            await Assert.That(result.IsSuccess).IsTrue();
            await Assert.That(result.Value.Provider).IsEqualTo("anthropic");
            await Assert.That(result.Value.Model).IsEqualTo("anthropic/claude-opus-4");
            await Assert.That(result.Value.Agent).IsEqualTo("code");
            await Assert.That(result.Value.Onboarded).IsTrue();
            await Assert.That(result.Value.ApiKeys["anthropic"]).IsEqualTo("sk-ant-xxx");
            await Assert.That(result.Value.MaxSteps).IsEqualTo(30);
            await Assert.That(result.Value.CostLimit).IsEqualTo(5.0m);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task LoadAsync_LegacyUnmarkedAnsiTui_MigratesToCellForge()
    {
        string path = WriteTempConfig("""{"provider":"kilocode","model":"kilocode/tencent/hy3:free","tui":"ansi","onboarded":true}""");
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var result = await store.LoadAsync();

            await Assert.That(result.IsSuccess).IsTrue();
            await Assert.That(result.Value.Tui).IsEqualTo("cellforge")
                .Because("legacy persisted default ansi must not force the line REPL");
            await Assert.That(result.Value.TuiExplicit).IsFalse();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task SaveAsync_ExplicitLineTui_PersistsMarkerAndRoundTrips()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = HarborConfig.Default;
            config.Tui = "ansi";
            config.TuiExplicit = true;

            var saveResult = await store.SaveAsync(config);
            await Assert.That(saveResult.IsSuccess).IsTrue();
            string json = File.ReadAllText(path);
            await Assert.That(json).Contains("\"tuiExplicit\":true");

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Tui).IsEqualTo("ansi");
            await Assert.That(loaded.Value.TuiExplicit).IsTrue();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task SaveAsync_DefaultConfig_WritesCellForgeWithoutMarker()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);

            var saveResult = await store.SaveAsync(HarborConfig.Default);
            await Assert.That(saveResult.IsSuccess).IsTrue();
            string json = File.ReadAllText(path);
            await Assert.That(json).Contains("\"tui\":\"cellforge\"");
            await Assert.That(json.Contains("tuiExplicit")).IsFalse();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Tui).IsEqualTo("cellforge");
            await Assert.That(loaded.Value.TuiExplicit).IsFalse();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task LoadAsync_NoFile_ReturnsDefault()
    {
        string path = NewTempConfigPath();
        // Don't create the file — LoadAsync should return Default.
        var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);

        var result = await store.LoadAsync();

        await Assert.That(result.IsSuccess).IsTrue();
        var defaults = HarborConfig.Default;
        await Assert.That(result.Value.Provider).IsEqualTo(defaults.Provider);
        await Assert.That(result.Value.Agent).IsEqualTo(defaults.Agent);
        await Assert.That(result.Value.Onboarded).IsFalse();
        await Assert.That(result.Value.MaxSteps).IsEqualTo(defaults.MaxSteps);
        await Assert.That(result.Value.ApiKeys.Count).IsEqualTo(0);
    }

    [Test]
    public async Task SaveAsync_LoadAsync_Roundtrip()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = new HarborConfig
            {
                Provider = "openai",
                Model = "openai/gpt-4o",
                Agent = "plan",
                Tui = "plain",
                TuiExplicit = true,
                Storage = "sqlite",
                Onboarded = true,
                MaxSteps = 25,
                CostLimit = 7.5m,
                ApiKeys = { ["openai"] = "sk-xxx" }
            };

            var saveResult = await store.SaveAsync(config);
            await Assert.That(saveResult.IsSuccess).IsTrue();
            await Assert.That(File.Exists(path)).IsTrue();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Provider).IsEqualTo("openai");
            await Assert.That(loaded.Value.Model).IsEqualTo("openai/gpt-4o");
            await Assert.That(loaded.Value.Agent).IsEqualTo("plan");
            await Assert.That(loaded.Value.Tui).IsEqualTo("plain");
            await Assert.That(loaded.Value.TuiExplicit).IsTrue();
            await Assert.That(loaded.Value.Storage).IsEqualTo("sqlite");
            await Assert.That(loaded.Value.Onboarded).IsTrue();
            await Assert.That(loaded.Value.MaxSteps).IsEqualTo(25);
            await Assert.That(loaded.Value.CostLimit).IsEqualTo(7.5m);
            await Assert.That(loaded.Value.ApiKeys["openai"]).IsEqualTo("sk-xxx");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task LoadAsync_CellForgeSection_ParsesKillSwitchAndSyncUpdates()
    {
        string json = """
                      {
                        "provider": "mock",
                        "model": "mock/test-model",
                        "onboarded": true,
                        "tui": "consoleex",
                        "ui": {
                          "consoleEx": { "enabled": false, "syncUpdates": false }
                        }
                      }
                      """;
        string path = WriteTempConfig(json);
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var result = await store.LoadAsync();

            await Assert.That(result.IsSuccess).IsTrue();
            await Assert.That(result.Value.Tui).IsEqualTo("consoleex");
            await Assert.That(result.Value.Ui.CellForge.Enabled).IsFalse();
            await Assert.That(result.Value.Ui.CellForge.SyncUpdates).IsFalse();
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Test]
    public async Task LoadAsync_LegacyRootCellForge_StillHonored()
    {
        string json = """
                      {
                        "provider": "mock",
                        "model": "mock/test-model",
                        "onboarded": true,
                        "consoleEx": { "enabled": false, "syncUpdates": false }
                      }
                      """;
        string path = WriteTempConfig(json);
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var result = await store.LoadAsync();

            await Assert.That(result.IsSuccess).IsTrue();
            await Assert.That(result.Value.Ui.CellForge.Enabled).IsFalse();
            await Assert.That(result.Value.Ui.CellForge.SyncUpdates).IsFalse();
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Test]
    public async Task LoadAsync_MissingCellForgeSection_AppliesDefaults()
    {
        string json = """
                      {
                        "provider": "mock",
                        "model": "mock/test-model",
                        "onboarded": true
                      }
                      """;
        string path = WriteTempConfig(json);
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var result = await store.LoadAsync();

            await Assert.That(result.IsSuccess).IsTrue();
            await Assert.That(result.Value.Ui.CellForge.Enabled).IsTrue();
            await Assert.That(result.Value.Ui.CellForge.SyncUpdates).IsTrue();
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Test]
    public async Task SaveAsync_LoadAsync_Roundtrip_CellForgeSectionSurvives()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = new HarborConfig
            {
                Provider = "mock",
                Model = "mock/test-model",
                Tui = "consoleex",
                Onboarded = true
            };
            config.Ui = config.Ui with { CellForge = new CellForgeUiConfig(Enabled: false, SyncUpdates: false) };

            var saveResult = await store.SaveAsync(config);
            await Assert.That(saveResult.IsSuccess).IsTrue();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Tui).IsEqualTo("consoleex");
            await Assert.That(loaded.Value.Ui.CellForge.Enabled).IsFalse();
            await Assert.That(loaded.Value.Ui.CellForge.SyncUpdates).IsFalse();

            // Defaults are omitted from the persisted JSON (no config drift for legacy users),
            // and the non-default section is written in the canonical nested `ui` shape
            // (no root-level alias, no explicit nulls).
            string persisted = File.ReadAllText(path);
            await Assert.That(persisted).Contains("\"ui\":{\"consoleEx\":{\"enabled\":false,\"syncUpdates\":false}}");
            await Assert.That(persisted).DoesNotContain("\"consoleEx\":null");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Test]
    public async Task UpdateAsync_ChangesValue()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            await store.SaveAsync(new HarborConfig { Provider = "anthropic", Agent = "code" });

            var updateResult = await store.UpdateAsync(c =>
            {
                c.Agent = "explore";
                c.MaxSteps = 100;
                return c;
            });
            await Assert.That(updateResult.IsSuccess).IsTrue();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.Value.Agent).IsEqualTo("explore");
            await Assert.That(loaded.Value.MaxSteps).IsEqualTo(100);
            // Untouched fields are preserved.
            await Assert.That(loaded.Value.Provider).IsEqualTo("anthropic");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Test]
    public async Task UpdateAsync_OnMissingFile_LoadsDefaultThenSaves()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);

            var result = await store.UpdateAsync(c =>
            {
                c.Provider = "ollama";
                return c;
            });

            await Assert.That(result.IsSuccess).IsTrue();
            await Assert.That(File.Exists(path)).IsTrue();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.Value.Provider).IsEqualTo("ollama");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Test]
    public async Task GetDefaultPath_ReturnsHarborConfigJson()
    {
        string path = JsonConfigStore.GetDefaultPath();
        await Assert.That(path).Contains(".harbor");
        await Assert.That(Path.GetFileName(path)).IsEqualTo("config.json");
    }

    [Test]
    public async Task SaveAsync_LoadAsync_PermissionsRoundtrip()
    {
        string path = NewTempConfigPath();
        try
        {
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var config = new HarborConfig
            {
                Provider = "kilocode",
                Model = "kilocode/tencent/hy3:free",
            };
            config.Permissions["code"] = new List<PermissionRule>
            {
                new("bash", "*", PermissionAction.Allow),
                new("write", "src/*", PermissionAction.Allow)
            };
            config.Permissions["plan"] = new List<PermissionRule>
            {
                new("bash", "cat *", PermissionAction.Allow)
            };

            var saveResult = await store.SaveAsync(config);
            await Assert.That(saveResult.IsSuccess).IsTrue();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Permissions.ContainsKey("code")).IsTrue();
            await Assert.That(loaded.Value.Permissions["code"].Count).IsEqualTo(2);
            await Assert.That(loaded.Value.Permissions["code"][0].Permission).IsEqualTo("bash");
            await Assert.That(loaded.Value.Permissions["code"][0].Pattern).IsEqualTo("*");
            await Assert.That(loaded.Value.Permissions["code"][0].Action).IsEqualTo(PermissionAction.Allow);
            await Assert.That(loaded.Value.Permissions["plan"][0].Permission).IsEqualTo("bash");
            await Assert.That(loaded.Value.Permissions["plan"][0].Pattern).IsEqualTo("cat *");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // #3393: ConfigPathGuard must be reached from the product path, not just
    // from its own classifier tests. An override that walks up with ".."
    // is refused before the store reads or writes any file.
    [Test]
    public async Task LoadAsync_EscapingPath_IsRejectedBeforeReading()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-config-escape-{Guid.NewGuid():N}");
        string allowedDir = Path.Combine(root, "allowed");
        string escapedDir = Path.Combine(root, "escaped");
        string escapingPath = Path.Combine(allowedDir, "..", "escaped", "config.json");
        try
        {
            Directory.CreateDirectory(escapedDir);
            File.WriteAllText(Path.Combine(escapedDir, "config.json"), """{"provider":"should-not-be-read"}""");

            var store = new JsonConfigStore(escapingPath, NullLogger<JsonConfigStore>.Instance);
            var result = await store.LoadAsync();

            await Assert.That(result.IsFailure).IsTrue();
            await Assert.That(result.Error).Contains("leaves its directory");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task SaveAsync_EscapingPath_IsRejectedBeforeWriting()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-config-escape-{Guid.NewGuid():N}");
        string allowedDir = Path.Combine(root, "allowed");
        string escapingPath = Path.Combine(allowedDir, "..", "escaped", "config.json");
        string resolvedPath = Path.GetFullPath(escapingPath);
        try
        {
            var store = new JsonConfigStore(escapingPath, NullLogger<JsonConfigStore>.Instance);
            var result = await store.SaveAsync(new HarborConfig { Provider = "anthropic" });

            await Assert.That(result.IsFailure).IsTrue();
            await Assert.That(result.Error).Contains("leaves its directory");
            await Assert.That(File.Exists(resolvedPath)).IsFalse();
            await Assert.That(Directory.Exists(Path.GetDirectoryName(resolvedPath))).IsFalse();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
