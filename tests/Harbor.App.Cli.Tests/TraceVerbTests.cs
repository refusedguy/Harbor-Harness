using Harbor.App.Cli.Commands;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     <c>harbor trace</c> reads the JSONL flight-recorder files: tail of the
///     latest or named session and a compact last-session error summary.
/// </summary>
public class TraceVerbTests
{
    [Test]
    public async Task Tail_PrintsLastLinesOfLatestSession()
    {
        string directory = CreateTempDirectory();
        try
        {
            string older = Path.Combine(directory, "older.jsonl");
            string newer = Path.Combine(directory, "newer.jsonl");
            await File.WriteAllLinesAsync(older, ["old-event"]);
            await File.WriteAllLinesAsync(newer, ["one", "two", "three"]);
            File.SetLastWriteTimeUtc(older, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(newer, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["tail", "--lines", "2"], directory);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(error.ToString()).IsEmpty();
            await Assert.That(output.ToString()).Contains("two");
            await Assert.That(output.ToString()).Contains("three");
            await Assert.That(output.ToString()).DoesNotContain("one");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Tail_WithSessionId_PrintsThatSession()
    {
        string directory = CreateTempDirectory();
        try
        {
            string file = Path.Combine(directory, "chosen.jsonl");
            await File.WriteAllLinesAsync(file, ["chosen-event"]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["tail", "chosen"], directory);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(output.ToString()).Contains("chosen-event");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Errors_SummarizesErrorAndDenyEvents()
    {
        string directory = CreateTempDirectory();
        try
        {
            string file = Path.Combine(directory, "errors.jsonl");
            await File.WriteAllLinesAsync(file,
            [
                "{\"ts\":\"2026-01-01T00:00:00Z\",\"kind\":\"turn\",\"session_id\":\"s\",\"turn_id\":1,\"model\":\"m\",\"stop_reason\":\"stop\"}",
                "{\"ts\":\"2026-01-01T00:00:01Z\",\"kind\":\"tool\",\"session_id\":\"s\",\"name\":\"bash\",\"outcome\":\"error\",\"error\":\"boom\"}",
                "{\"ts\":\"2026-01-01T00:00:02Z\",\"kind\":\"permission\",\"session_id\":\"s\",\"name\":\"write\",\"decision\":\"deny\",\"policy\":\"ruleset:write:*\"}",
            ]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["errors"], directory);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(error.ToString()).IsEmpty();
            string text = output.ToString();
            await Assert.That(text).Contains("Errors: 2 of 3 event(s)");
            await Assert.That(text).Contains("tool bash error=boom");
            await Assert.That(text).Contains("permission write deny policy=ruleset:write:*");
            await Assert.That(text).DoesNotContain("stop_reason");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task MissingTraceOrUnknownSubcommand_ReturnsNonZero()
    {
        string directory = CreateTempDirectory();
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();
            int missing = await TraceVerb.RunAsync(output, error, ["tail", "missing"], directory);
            await Assert.That(missing).IsEqualTo(1);
            await Assert.That(error.ToString()).Contains("No trace file");

            var badOutput = new StringWriter();
            var badError = new StringWriter();
            int unknown = await TraceVerb.RunAsync(badOutput, badError, ["bogus"], directory);
            await Assert.That(unknown).IsEqualTo(2);
            await Assert.That(badError.ToString()).Contains("Usage:");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Stats_AggregatesOldAndNewRecordsAndSkipsCorruptLines()
    {
        string directory = CreateTempDirectory();
        try
        {
            string file = Path.Combine(directory, "stats.jsonl");
            await File.WriteAllLinesAsync(file,
            [
                "{\"ts\":\"2026-01-01T00:00:00Z\",\"kind\":\"turn\",\"session_id\":\"s\",\"turn_id\":1,\"cost_usd\":0.25,\"tokens_in\":75,\"tokens_out\":10,\"tokens_cache_read\":25}",
                "{\"ts\":\"2026-01-01T00:00:01Z\",\"kind\":\"llm\",\"session_id\":\"s\",\"provider\":\"openai\",\"model\":\"m\",\"tokens_in\":50,\"tokens_cache_read\":25,\"ttft_ms\":100}",
                "{\"ts\":\"2026-01-01T00:00:02Z\",\"kind\":\"llm\",\"session_id\":\"s\",\"provider\":\"openai\",\"model\":\"m\",\"tokens_in\":25,\"tokens_cache_read\":0,\"ttft_ms\":200}",
                "{\"ts\":\"2026-01-01T00:00:03Z\",\"kind\":\"tool\",\"session_id\":\"s\",\"name\":\"bash\",\"outcome\":\"ok\"}",
                "{\"ts\":\"2026-01-01T00:00:04Z\",\"kind\":\"tool\",\"session_id\":\"s\",\"name\":\"bash\",\"outcome\":\"error\",\"error\":\"boom\"}",
                "{\"ts\":\"2026-01-01T00:00:05Z\",\"kind\":\"permission\",\"session_id\":\"s\",\"name\":\"write\",\"decision\":\"deny\"}",
                "{\"ts\":\"2026-01-01T00:00:06Z\",\"kind\":\"provider\",\"session_id\":\"s\",\"op\":\"call\",\"error_kind\":\"RateLimit\",\"error\":\"http 429\"}",
                "{\"ts\":\"2026-01-01T00:00:08Z\",\"kind\":\"memory\",\"session_id\":\"s\",\"heap_bytes\":10485760,\"working_set_bytes\":20971520,\"threads\":15}",
                "this is not json",
            ]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["stats"], directory);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(error.ToString()).IsEmpty();
            string text = output.ToString();
            await Assert.That(text).Contains("Records: 8 (corrupt skipped: 1)");
            await Assert.That(text).Contains("Time range: 2026-01-01T00:00:00Z .. 2026-01-01T00:00:08Z");
            await Assert.That(text).Contains("Kinds: llm=2, memory=1, permission=1, provider=1, tool=2, turn=1");
            await Assert.That(text).Contains("Turns: 1");
            await Assert.That(text).Contains("Tools: 2");
            await Assert.That(text).Contains("LLM calls: 2");
            await Assert.That(text).Contains("Cost: $0.2500");
            await Assert.That(text).Contains("Cache hit: 25.0% (cache_read=25 of 100 input tokens)");
            await Assert.That(text).Contains("Avg TTFT: 150.0 ms (2 call(s))");
            await Assert.That(text).Contains("Errors: 3 (permission=1, provider=1, tool=1)");
            await Assert.That(text).Contains("Peak memory: heap=10.0 MiB, rss=20.0 MiB, threads=15");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Stats_PrintsContextObservabilityBreakdown()
    {
        string directory = CreateTempDirectory();
        try
        {
            string file = Path.Combine(directory, "context.jsonl");
            await File.WriteAllLinesAsync(file,
            [
                "{\"ts\":\"2026-01-01T00:00:00Z\",\"kind\":\"turn\",\"session_id\":\"s\",\"turn_id\":1,\"tokens_in\":100,\"tokens_cache_read\":25,\"system_prompt_chars\":1234,\"system_prompt_tokens_estimated\":309,\"tool_definition_count\":12,\"tool_definition_bytes\":5678,\"tool_definition_tokens_estimated\":1420,\"skill_catalog_count\":4,\"skill_catalog_chars\":812,\"skill_catalog_tokens_estimated\":203,\"project_context_tokens_estimated\":50,\"message_history_tokens_estimated\":600,\"provider_input_tokens_actual\":125,\"context_window\":8192,\"reserved_output_tokens\":1024,\"estimated_remaining_budget\":4839}",
            ]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["stats"], directory);

            await Assert.That(exit).IsEqualTo(0);
            string text = output.ToString();
            await Assert.That(text).Contains("Context: system_prompt=1234 chars/~309 tokens_est");
            await Assert.That(text).Contains("tool_defs=12/5678 B/~1420 tokens_est");
            await Assert.That(text).Contains("skills=4/812 chars/~203 tokens_est");
            await Assert.That(text).Contains("project_ctx=~50 tokens_est, history=~600 tokens_est");
            await Assert.That(text).Contains("provider_input_actual=125");
            await Assert.That(text).Contains("window=8192 reserved_output=1024 remaining_est=4839");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Stats_RollsUpLinkedSubAgentCostAndTokens()
    {
        string directory = CreateTempDirectory();
        try
        {
            await File.WriteAllLinesAsync(Path.Combine(directory, "parent.jsonl"),
            [
                "{\"ts\":\"2026-01-01T00:00:00Z\",\"kind\":\"turn\",\"session_id\":\"parent\",\"turn_id\":1,\"cost_usd\":0.10,\"tokens_in\":100,\"tokens_out\":20,\"tokens_cache_read\":10}",
                "{\"ts\":\"2026-01-01T00:00:01Z\",\"kind\":\"tool\",\"session_id\":\"parent\",\"name\":\"task\",\"outcome\":\"ok\"}",
            ]);
            await File.WriteAllLinesAsync(Path.Combine(directory, "child-1.jsonl"),
            [
                "{\"ts\":\"2026-01-01T00:00:02Z\",\"kind\":\"turn\",\"session_id\":\"child-1\",\"parent_session_id\":\"parent\",\"subagent_id\":\"child-1\",\"turn_id\":1,\"cost_usd\":0.25,\"tokens_in\":200,\"tokens_out\":50,\"tokens_cache_read\":20}",
            ]);
            await File.WriteAllLinesAsync(Path.Combine(directory, "child-2.jsonl"),
            [
                "{\"ts\":\"2026-01-01T00:00:03Z\",\"kind\":\"turn\",\"session_id\":\"child-2\",\"parent_session_id\":\"parent\",\"subagent_id\":\"child-2\",\"turn_id\":1,\"cost_usd\":0.05,\"tokens_in\":40,\"tokens_out\":10,\"tokens_cache_read\":0}",
            ]);
            await File.WriteAllLinesAsync(Path.Combine(directory, "unrelated.jsonl"),
            [
                "{\"ts\":\"2026-01-01T00:00:04Z\",\"kind\":\"turn\",\"session_id\":\"other\",\"turn_id\":1,\"cost_usd\":9.00,\"tokens_in\":9999,\"tokens_out\":999}",
            ]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["stats", "parent"], directory);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(error.ToString()).IsEmpty();
            string text = output.ToString();
            await Assert.That(text).Contains("Tokens: in=100 out=20 cache_read=10 cache_write=0 reasoning=0");
            await Assert.That(text).Contains("Sub-agent roll-up: traces=2");
            await Assert.That(text).Contains("cost=$0.3000");
            await Assert.That(text).Contains("tokens_in=240 tokens_out=60");
            await Assert.That(text).Contains("Total (with sub-agents): cost=$0.4000 tokens_in=340 tokens_out=80");
            await Assert.That(text).DoesNotContain("9999");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Stats_OldTraceWithoutNewFields_ShowsNa()
    {
        string directory = CreateTempDirectory();
        try
        {
            string file = Path.Combine(directory, "old.jsonl");
            await File.WriteAllLinesAsync(file,
            [
                "{\"ts\":\"2026-02-01T00:00:00Z\",\"kind\":\"turn\",\"session_id\":\"old\",\"turn_id\":1}",
                "{\"ts\":\"2026-02-01T00:00:01Z\",\"kind\":\"llm\",\"session_id\":\"old\",\"provider\":\"p\",\"model\":\"m\"}",
            ]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["stats", "old"], directory);

            await Assert.That(exit).IsEqualTo(0);
            string text = output.ToString();
            await Assert.That(text).Contains("Records: 2 (corrupt skipped: 0)");
            await Assert.That(text).Contains("Turns: 1");
            await Assert.That(text).Contains("LLM calls: 1");
            await Assert.That(text).Contains("Cost: n/a");
            await Assert.That(text).Contains("Cache hit: n/a");
            await Assert.That(text).Contains("Avg TTFT: n/a");
            await Assert.That(text).Contains("Peak memory: n/a");
            await Assert.That(text).Contains("Errors: 0");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Stats_EmptyDirectory_ReturnsNonZeroWithNoTraceFiles()
    {
        string directory = CreateTempDirectory();
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["stats"], directory);

            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(error.ToString()).Contains("No trace files");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task SubcommandHelp_PrintsUsageAndExitsZero()
    {
        string directory = CreateTempDirectory();
        try
        {
            var statsOut = new StringWriter();
            var statsErr = new StringWriter();
            int statsExit = await TraceVerb.RunAsync(statsOut, statsErr, ["stats", "--help"], directory);
            await Assert.That(statsExit).IsEqualTo(0);
            await Assert.That(statsOut.ToString()).Contains("harbor trace stats");

            var tailOut = new StringWriter();
            var tailErr = new StringWriter();
            int tailExit = await TraceVerb.RunAsync(tailOut, tailErr, ["tail", "-h"], directory);
            await Assert.That(tailExit).IsEqualTo(0);
            await Assert.That(tailOut.ToString()).Contains("harbor trace tail");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "harbor-trace-verb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
