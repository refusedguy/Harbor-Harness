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

    private static string CreateTempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "harbor-trace-verb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
