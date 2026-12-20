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
    public async Task Stats_ReportsCurrentAndPeakMemoryIoGcAndCgroupMetrics()
    {
        string directory = CreateTempDirectory();
        try
        {
            string file = Path.Combine(directory, "metrics.jsonl");
            await File.WriteAllLinesAsync(file,
            [
                "{\"ts\":\"2026-01-01T00:00:00Z\",\"kind\":\"memory\",\"session_id\":\"s\",\"heap_bytes\":1048576,\"working_set_bytes\":2097152,\"threads\":10,\"peak_working_set_bytes\":3145728,\"io_read_bytes\":1048576,\"io_write_bytes\":2097152,\"io_rchar_bytes\":3145728,\"io_wchar_bytes\":4194304,\"gc_allocated_bytes\":5242880,\"gc_pause_ms\":1.5,\"gc_gen0_collections\":2,\"gc_gen1_collections\":1,\"gc_gen2_collections\":0,\"cgroup_memory_current_bytes\":10485760,\"cgroup_memory_peak_bytes\":20971520,\"cgroup_memory_swap_bytes\":1048576}",
                "{\"ts\":\"2026-01-01T00:00:01Z\",\"kind\":\"memory\",\"session_id\":\"s\",\"heap_bytes\":2097152,\"working_set_bytes\":4194304,\"threads\":11,\"peak_working_set_bytes\":5242880,\"io_read_bytes\":3145728,\"io_write_bytes\":6291456,\"io_rchar_bytes\":7340032,\"io_wchar_bytes\":8388608,\"gc_allocated_bytes\":8388608,\"gc_pause_ms\":3.5,\"gc_gen0_collections\":5,\"gc_gen1_collections\":3,\"gc_gen2_collections\":1,\"cgroup_memory_current_bytes\":31457280,\"cgroup_memory_peak_bytes\":41943040,\"cgroup_memory_swap_bytes\":2097152}",
            ]);

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await TraceVerb.RunAsync(output, error, ["stats"], directory);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(error.ToString()).IsEmpty();
            string text = output.ToString();
            await Assert.That(text).Contains("Records: 2 (corrupt skipped: 0)");
            await Assert.That(text).Contains("Peak memory: heap=2.0 MiB, rss=4.0 MiB, threads=11");
            await Assert.That(text).Contains("Current memory: heap=2.0 MiB, rss=4.0 MiB");
            await Assert.That(text).Contains("Peak RSS: 5.0 MiB");
            await Assert.That(text).Contains("I/O: read=3.0 MiB, write=6.0 MiB, rchar=7.0 MiB, wchar=8.0 MiB");
            await Assert.That(text).Contains("GC: allocated=8.0 MiB, pause=3.5 ms, gen0=5, gen1=3, gen2=1");
            await Assert.That(text).Contains("Cgroup: current=30.0 MiB, peak=40.0 MiB, swap=2.0 MiB");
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
            await Assert.That(text).Contains("Current memory: n/a");
            await Assert.That(text).Contains("Peak RSS: n/a");
            await Assert.That(text).Contains("I/O: n/a");
            await Assert.That(text).Contains("GC: n/a");
            await Assert.That(text).Contains("Cgroup: n/a");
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
