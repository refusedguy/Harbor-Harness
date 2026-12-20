using System.Text.Json;

namespace Harbor.LoadTests;

/// <summary>
///     Contract tests for the stress harness: every scenario executes real
///     product paths, reports JSONL metrics and never hides a scenario failure.
/// </summary>
[NotInParallel]
public class StressHarnessTests
{
    [Test]
    [Timeout(120_000)]
    public async Task AllScenarios_EmitCompleteJsonlMetrics()
    {
        string scenario = Environment.GetEnvironmentVariable("HARBOR_STRESS_SCENARIO") ?? "all";
        int iterations = int.TryParse(Environment.GetEnvironmentVariable("HARBOR_STRESS_ITERATIONS"), out int parsed) && parsed > 0
            ? parsed
            : 8;
        IReadOnlyList<StressScenarioResult> results = await StressHarness.RunAsync(scenario, iterations);

        string[] expectedScenarios = scenario.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? StressHarness.AllScenarios
            : [scenario.Trim().ToLowerInvariant()];
        await Assert.That(results.Select(r => r.Scenario).ToArray()).IsEquivalentTo(expectedScenarios);

        var lines = new List<string>(results.Count);
        foreach (StressScenarioResult result in results)
        {
            await Assert.That(result.Status).IsEqualTo("ok");
            await Assert.That(result.Error).IsNull();
            await Assert.That(result.Iterations).IsEqualTo(iterations);
            await Assert.That(result.DurationMs).IsGreaterThanOrEqualTo(0.0);
            await Assert.That(result.AllocatedBytes).IsGreaterThanOrEqualTo(0L);

            string line = StressHarness.FormatJsonl(result);
            lines.Add(line);
            Console.Out.WriteLine(line);
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("schema").GetString()).IsEqualTo("harbor.stress.metrics/1");
            await Assert.That(root.GetProperty("scenario").GetString()).IsEqualTo(result.Scenario);
            await Assert.That(root.GetProperty("iterations").GetInt32()).IsEqualTo(iterations);
            await Assert.That(root.GetProperty("duration_ms").GetDouble()).IsGreaterThanOrEqualTo(0.0);
            await Assert.That(root.GetProperty("allocated_bytes").GetInt64()).IsGreaterThanOrEqualTo(0L);
            await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("ok");
            await Assert.That(root.TryGetProperty("gc_allocated_bytes", out _)).IsTrue();
            await Assert.That(root.TryGetProperty("heap_bytes", out _)).IsTrue();
            await Assert.That(root.TryGetProperty("rss_bytes", out _)).IsTrue();
        }

        string? jsonlPath = Environment.GetEnvironmentVariable("HARBOR_STRESS_JSONL");
        if (!string.IsNullOrEmpty(jsonlPath))
        {
            string? directory = Path.GetDirectoryName(jsonlPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllLinesAsync(jsonlPath, lines);
        }
    }

    [Test]
    public async Task ScenarioFilter_RunsOnlyTheRequestedScenario()
    {
        IReadOnlyList<StressScenarioResult> results = await StressHarness.RunAsync("event-bus-bursts", iterations: 4);

        await Assert.That(results.Count).IsEqualTo(1);
        await Assert.That(results[0].Scenario).IsEqualTo("event-bus-bursts");
        await Assert.That(results[0].Status).IsEqualTo("ok");
        await Assert.That(results[0].Iterations).IsEqualTo(4);
    }

    [Test]
    public async Task UnknownScenario_IsRejectedWithTheKnownNames()
    {
        ArgumentException? error = null;
        try
        {
            await StressHarness.RunAsync("not-a-scenario", iterations: 1);
        }
        catch (ArgumentException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message).Contains("unknown stress scenario");
        await Assert.That(error.Message).Contains("streaming-bursts");
        await Assert.That(error.Message).Contains("storage-appends-reads");
    }
}
