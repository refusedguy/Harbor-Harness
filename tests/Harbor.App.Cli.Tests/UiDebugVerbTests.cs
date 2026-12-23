using System.IO;
using Harbor.App.Cli.Commands;
using Harbor.TestKit;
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
            int exit = await CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string[] lines = File.ReadAllLines(outputPath);
            await Assert.That(lines.Length).IsEqualTo(2);
            await Assert.That(lines[0]).Contains("\"frame\":1");
            await Assert.That(lines[1]).Contains("\"frame\":2");
            await Assert.That(lines[1]).Contains("\"text\":\"hi\"");
            await Assert.That(lines[1]).Contains("\"panels\"");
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
    public async Task UiDebug_ParallelSubAgentsScenario_CardTranscriptAndBack()
    {
        string scenarioPath = RepoPaths.Combine(
            "tests", "Harbor.App.Cli.Tests", "Scenarios", "parallel-subagents.ui-debug.json");
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            await Assert.That(File.Exists(scenarioPath)).IsTrue();
            int exit = await CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string[] lines = await File.ReadAllLinesAsync(outputPath);
            await Assert.That(lines.Length).IsEqualTo(3);
            await Assert.That(lines[0]).Contains("\"kind\":\"sub-agent\"");
            await Assert.That(lines[0]).Contains("explore");
            await Assert.That(lines[0]).Contains("plan");
            await Assert.That(lines[1]).Contains("found parsers");
            await Assert.That(lines[2]).Contains("explore");
            await Assert.That(lines[2]).DoesNotContain("found parsers");
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Test]
    public async Task UiDebug_CustomMascotJsonScenario_SwitchesPackAndKeepsBubbleInsideLayout()
    {
        string scenarioPath = RepoPaths.Combine(
            "tests", "Harbor.App.Cli.Tests", "Scenarios", "custom-mascot.ui-debug.json");
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            await Assert.That(File.Exists(scenarioPath)).IsTrue();
            int exit = await CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string[] lines = await File.ReadAllLinesAsync(outputPath);
            await Assert.That(lines.Length).IsEqualTo(4);
            await Assert.That(lines[0]).Contains("\"packId\":\"custom-demo\"");
            await Assert.That(lines[0]).Contains("\"welcome\"");
            await Assert.That(lines[0]).Contains("\"bubbleRect\"");
            await Assert.That(lines[2]).Contains("\"packId\":\"custom-demo\"");
            await Assert.That(lines[3]).Contains("\"packId\":\"builtin\"");
            foreach (string line in lines)
            {
                await Assert.That(line).Contains("\"quip\"");
            }
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Test]
    public async Task UiDebug_BrandMascotScenario_RendersAllCandidatesStatesAndFooter()
    {
        string scenarioPath = RepoPaths.Combine(
            "tests", "Harbor.App.Cli.Tests", "Scenarios", "brand-mascot.ui-debug.json");
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            await Assert.That(File.Exists(scenarioPath)).IsTrue();
            int exit = await CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string[] lines = await File.ReadAllLinesAsync(outputPath);
            await Assert.That(lines.Length).IsEqualTo(8);
            await Assert.That(lines[0]).Contains("\"candidate\":\"HarborSeal\"");
            await Assert.That(lines[0]).Contains("\"visualState\":\"Idle\"");
            await Assert.That(lines[0]).Contains("\"welcome\"");
            await Assert.That(lines[1]).Contains("\"visualState\":\"Thinking\"");
            await Assert.That(lines[2]).Contains("\"visualState\":\"Subagents\"");
            await Assert.That(lines[3]).Contains("\"visualState\":\"Approval\"");
            await Assert.That(lines[4]).Contains("\"candidate\":\"Portopus\"");
            await Assert.That(lines[4]).Contains("\"visualState\":\"Reconnecting\"");
            await Assert.That(lines[5]).Contains("\"visualState\":\"Error\"");
            await Assert.That(lines[6]).Contains("\"candidate\":\"BeaconBuoy\"");
            await Assert.That(lines[6]).Contains("\"visualState\":\"Boop\"");
            await Assert.That(lines[7]).Contains("\"candidate\":\"BeaconBuoy\"");
            await Assert.That(lines[7]).Contains("\"frameHash\":");
            foreach (string line in lines)
            {
                await Assert.That(line).Contains("\"mascot\"");
            }
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Test]
    public async Task UiDebug_MascotStatesScenario_CoversNewQuipsCandidatesAndAutoMode()
    {
        string scenarioPath = RepoPaths.Combine(
            "tests", "Harbor.App.Cli.Tests", "Scenarios", "mascot-states.ui-debug.json");
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            "harbor-ui-debug-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            await Assert.That(File.Exists(scenarioPath)).IsTrue();
            int exit = await CafUiDebugCommands.Run(scenarioPath, outputPath);
            await Assert.That(exit).IsEqualTo(0);
            string[] lines = await File.ReadAllLinesAsync(outputPath);
            await Assert.That(lines.Length).IsGreaterThanOrEqualTo(10);
            string all = string.Join("\n", lines);
            await Assert.That(all).Contains("\"visualState\"");
            await Assert.That(all).Contains("\"event\":\"tooledit\"");
            await Assert.That(all).Contains("\"event\":\"compacting\"");
            await Assert.That(all).Contains("\"event\":\"dealwithit\"");
            await Assert.That(all).Contains("\"candidate\":\"Portopus\"");
            await Assert.That(all).Contains("\"packId\":\"bosun-cat\"");
            await Assert.That(all).Contains("\"packId\":\"hermit-shell\"");
            await Assert.That(all).Contains("\"candidate\":\"BeaconBuoy\"");
            await Assert.That(all).Contains("\"visualState\":\"Approval\"");
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Test]
    public async Task UiDebug_MissingScenario_FailsClosed()
    {
        int exit = await CafUiDebugCommands.Run(
            Path.Combine(Path.GetTempPath(), "harbor-ui-debug-missing-" + Guid.NewGuid().ToString("N") + ".json"),
            null);
        await Assert.That(exit).IsEqualTo(1);
    }
}
