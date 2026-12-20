using System.IO;
using Harbor.App.Cli.Commands;
using Harbor.Application.Configuration;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     `harbor ui-debug` is the dev-facing entry point for the headless UI
///     snapshot driver: it parses a JSON scenario, runs the real CellForge
///     screen stack and writes one JSONL snapshot per frame.
/// </summary>
[NotInParallel]
public sealed class UiDebugVerbTests
{
    [Test]
    public async Task UiDebug_RunsScenarioFile_AndWritesJsonlSnapshots()
    {
        string scenarioPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".json");
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".jsonl");
        const string scenario = """
            {
              "name": "cli-smoke",
              "cols": 100,
              "rows": 30,
              "sidebar": false,
              "cellGrid": true,
              "steps": [
                { "op": "frame" },
                { "op": "text", "text": "hi" },
                { "op": "frame" }
              ]
            }
            """;

        try
        {
            File.WriteAllText(scenarioPath, scenario);
            int exit = CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string[] lines = File.ReadAllLines(outputPath);
            await Assert.That(lines.Length).IsEqualTo(2);
            await Assert.That(lines[0]).Contains("\"frame\":1");
            await Assert.That(lines[1]).Contains("\"frame\":2");
            await Assert.That(lines[1]).Contains("\"text\":\"hi\"");
            await Assert.That(lines[1]).Contains("\"panels\"");
            await Assert.That(lines[1]).Contains("\"tree\"");
            await Assert.That(lines[1]).Contains("\"cellGrid\"");
            await Assert.That(lines[1]).Contains("\"nodePath\"");
        }
        finally
        {
            if (File.Exists(scenarioPath))
            {
                File.Delete(scenarioPath);
            }

            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    [Test]
    public async Task UiDebug_MissingScenario_FailsClosed()
    {
        int exit = CafUiDebugCommands.Run(
            Path.Combine(Path.GetTempPath(), "harbor-ui-debug-missing-" + Guid.NewGuid().ToString("N") + ".json"),
            null);
        await Assert.That(exit).IsEqualTo(1);
    }

    [Test]
    public async Task UiDebug_ScenarioWithoutModel_DerivesTheCoreDefault()
    {
        string scenarioPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".json");
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".jsonl");
        const string scenario = """
            {
              "name": "defaults",
              "cols": 140,
              "rows": 40,
              "steps": [
                { "op": "frame" }
              ]
            }
            """;

        try
        {
            File.WriteAllText(scenarioPath, scenario);
            int exit = CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string line = File.ReadAllText(outputPath);
            string expected = IdentityConfig.FallbackProvider + "/" + IdentityConfig.FallbackModelRef.ModelId;
            await Assert.That(line).Contains("\"model\":\"" + expected + "\"");
        }
        finally
        {
            if (File.Exists(scenarioPath))
            {
                File.Delete(scenarioPath);
            }

            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }
}
