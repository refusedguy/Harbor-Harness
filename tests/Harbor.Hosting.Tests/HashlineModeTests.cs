using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     HARBOR_HASHLINE is a composition-root opt-in: unset keeps the legacy
///     read/edit contract, set to 1 switches line rendering, anchor matching
///     and prompt text without changing tool names, schemas or safety profiles.
/// </summary>
[NotInParallel("hosting")]
public class HashlineModeTests
{
    [Test]
    public async Task Parse_EnablesOnlyTruthyValues()
    {
        foreach (string? value in new string?[] { null, "", "  ", "0", "false", "off" })
            await Assert.That(HashlineMode.Parse(value)).IsFalse();

        foreach (string value in new[] { "1", "true", "TRUE", " yes ", "On" })
            await Assert.That(HashlineMode.Parse(value)).IsTrue();
    }

    [Test]
    public async Task Composition_WiresFlagIntoReadAndEditTools()
    {
        string root = Directory.CreateTempSubdirectory("harbor-hashline-wiring").FullName;
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "alpha\nbeta\n");

            await EnvScope.WithAsync(HashlineMode.EnvVar, null, async () =>
            {
                using ServiceProvider sp = Compose(root);
                IToolRegistry registry = sp.GetRequiredService<IToolRegistry>();
                ToolDescriptor read = registry.GetAllTools().Single(t => t.Name.Value == "read");
                await Assert.That(read.Description).DoesNotContain("[0001#");

                ITool readTool = GetTool(registry, "read");
                ToolResult result = await readTool.ExecuteAsync(ReadArgs(file), TestToolContext.Create());
                await Assert.That(result.IsError).IsFalse();
                await Assert.That(result.Output).Contains("[0001] alpha");
            });

            await EnvScope.WithAsync(HashlineMode.EnvVar, "1", async () =>
            {
                using ServiceProvider sp = Compose(root);
                IToolRegistry registry = sp.GetRequiredService<IToolRegistry>();
                ToolDescriptor read = registry.GetAllTools().Single(t => t.Name.Value == "read");
                ToolDescriptor edit = registry.GetAllTools().Single(t => t.Name.Value == "edit");
                await Assert.That(read.Description).Contains("[0001#3fa2]");
                await Assert.That(edit.Description).Contains("@0007#3fa2");

                ITool readTool = GetTool(registry, "read");
                ToolResult result = await readTool.ExecuteAsync(ReadArgs(file), TestToolContext.Create());
                await Assert.That(result.IsError).IsFalse();
                await Assert.That(result.Output).Contains("[0001#");
                await Assert.That(result.Output).Contains("] alpha");
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static ServiceProvider Compose(string root) =>
        CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = Path.Combine(root, "harbor-home"),
            DefaultStorageBackend = "memory",
        });

    private static ITool GetTool(IToolRegistry registry, string name)
    {
        var lookup = registry.GetTool(ToolName.Create(name));
        if (lookup.IsFailure)
            throw new InvalidOperationException(lookup.Error);
        return lookup.Value;
    }

    private static JsonElement ReadArgs(string path) =>
        TestArgs.FromJson(
            $"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)}}}");
}
