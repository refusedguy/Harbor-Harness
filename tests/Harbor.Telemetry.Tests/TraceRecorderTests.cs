using System.Diagnostics;
using System.Text.Json;
using Harbor.Logging;
using Harbor.TestKit;

namespace Harbor.Telemetry.Tests;

/// <summary>
///     Flight-recorder behaviour: four coarse event kinds, redacted tool args,
///     HARBOR_HOME path resolution, bounded drops and fail-isolated failure.
/// </summary>
[NotInParallel("telemetry")]
public class TraceRecorderTests
{
    private static readonly ActivitySource TestSource = new("Harbor");

    [Test]
    public async Task Recorder_WritesOnlyFourCoarseKinds_AndCapturesFields()
    {
        string root = CreateTempRoot();
        try
        {
            const string session = "sess-four";
            using (var recorder = TraceRecorder.Start(root))
            {
                await Assert.That(recorder.IsDisabled).IsFalse();

                Emit("Turn", session, activity =>
                {
                    activity.SetTag("turn.id", 2);
                    activity.SetTag("gen_ai.request.model", "gpt-test");
                    activity.SetTag("turn.stop_reason", "stop");
                    activity.SetTag("tokens.in", 11);
                    activity.SetTag("tokens.out", 7);
                    activity.SetTag("tokens.cache_read", 3);
                    activity.SetTag("turn.cost_usd", 0.125);
                    activity.SetTag("error", "turn failed");
                });
                Emit("LLM.Call", session, activity =>
                {
                    activity.SetTag("gen_ai.provider.name", "openai");
                    activity.SetTag("gen_ai.request.model", "gpt-test");
                    activity.SetTag("gen_ai.prompt.tokens", 11);
                    activity.SetTag("gen_ai.completion.tokens", 7);
                    activity.SetTag("gen_ai.cache_read.tokens", 3);
                    activity.SetTag("llm.ttft_ms", 42.5);
                    activity.SetTag("llm.retries", 1);
                    activity.SetTag("http.status_code", 429);
                    activity.SetTag("error", "rate limited");
                });
                Emit("Tool.Execute", session, activity =>
                {
                    activity.SetTag("gen_ai.tool.name", "bash");
                    activity.SetTag("tool.args", Json("{\"command\":\"ls\"}"));
                    activity.SetTag("tool.outcome", "ok");
                });
                Emit("Permission.Check", session, activity =>
                {
                    activity.SetTag("permission.tool", "bash");
                    activity.SetTag("permission.decision", "allow");
                    activity.SetTag("permission.policy", "ruleset:bash:ls *");
                });

                Emit("Agent.Run", session);
                Emit("Compaction", session);
                for (int i = 0; i < 100; i++)
                {
                    Emit("Render.Frame", session);
                }
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", session + ".jsonl"));
            await Assert.That(events.Count).IsEqualTo(4);
            await Assert.That(events.Select(e => e.GetProperty("kind").GetString()).ToArray())
                .IsEquivalentTo(["turn", "llm", "tool", "permission"]);

            JsonElement turn = events.Single(e => e.GetProperty("kind").GetString() == "turn");
            await Assert.That(turn.GetProperty("turn_id").GetInt32()).IsEqualTo(2);
            await Assert.That(turn.GetProperty("model").GetString()).IsEqualTo("gpt-test");
            await Assert.That(turn.GetProperty("stop_reason").GetString()).IsEqualTo("stop");
            await Assert.That(turn.GetProperty("tokens_in").GetInt64()).IsEqualTo(11L);
            await Assert.That(turn.GetProperty("tokens_out").GetInt64()).IsEqualTo(7L);
            await Assert.That(turn.GetProperty("tokens_cache_read").GetInt64()).IsEqualTo(3L);
            await Assert.That(turn.GetProperty("cost_usd").GetDouble()).IsEqualTo(0.125);
            await Assert.That(turn.GetProperty("error").GetString()).IsEqualTo("turn failed");
            await Assert.That(turn.TryGetProperty("duration_ms", out _)).IsTrue();

            JsonElement llm = events.Single(e => e.GetProperty("kind").GetString() == "llm");
            await Assert.That(llm.GetProperty("provider").GetString()).IsEqualTo("openai");
            await Assert.That(llm.GetProperty("model").GetString()).IsEqualTo("gpt-test");
            await Assert.That(llm.GetProperty("tokens_in").GetInt64()).IsEqualTo(11L);
            await Assert.That(llm.GetProperty("tokens_out").GetInt64()).IsEqualTo(7L);
            await Assert.That(llm.GetProperty("tokens_cache_read").GetInt64()).IsEqualTo(3L);
            await Assert.That(llm.GetProperty("ttft_ms").GetDouble()).IsEqualTo(42.5);
            await Assert.That(llm.GetProperty("retries").GetInt32()).IsEqualTo(1);
            await Assert.That(llm.GetProperty("http_status").GetInt32()).IsEqualTo(429);
            await Assert.That(llm.GetProperty("error").GetString()).IsEqualTo("rate limited");

            JsonElement tool = events.Single(e => e.GetProperty("kind").GetString() == "tool");
            await Assert.That(tool.GetProperty("name").GetString()).IsEqualTo("bash");
            await Assert.That(tool.GetProperty("args").GetString()).Contains("ls");
            await Assert.That(tool.GetProperty("outcome").GetString()).IsEqualTo("ok");

            JsonElement permission = events.Single(e => e.GetProperty("kind").GetString() == "permission");
            await Assert.That(permission.GetProperty("decision").GetString()).IsEqualTo("allow");
            await Assert.That(permission.GetProperty("policy").GetString()).IsEqualTo("ruleset:bash:ls *");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task ToolArgs_RedactsSecretsAndTruncatesLongValues()
    {
        string root = CreateTempRoot();
        try
        {
            const string session = "sess-redact";
            string longText = new('x', 2000);
            using (var recorder = TraceRecorder.Start(root))
            {
                Emit("Tool.Execute", session, activity =>
                {
                    activity.SetTag("gen_ai.tool.name", "read");
                    activity.SetTag("tool.args", Json(
                        "{\"api_key\":\"sk-live-secret123456\",\"password\":\"hunter2\","
                        + "\"path\":\"/tmp/safe\",\"note\":\"Bearer abcdefghijklmnop\","
                        + "\"content\":\"" + longText + "\"}"));
                    activity.SetTag("tool.outcome", "ok");
                });
            }

            string line = await File.ReadAllTextAsync(Path.Combine(root, "traces", session + ".jsonl"));
            await Assert.That(line).DoesNotContain("sk-live-secret123456");
            await Assert.That(line).DoesNotContain("hunter2");
            await Assert.That(line).DoesNotContain("abcdefghijklmnop");
            await Assert.That(line).DoesNotContain(longText);
            await Assert.That(line).Contains("[redacted]");
            await Assert.That(line).Contains("/tmp/safe");
            await Assert.That(line).Contains("...(truncated)");
            await Assert.That(line.Length).IsLessThan(4000);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task HarborHome_IsRespectedForTheTracesPath()
    {
        string root = CreateTempRoot();
        try
        {
            using var env = new EnvScope("HARBOR_HOME");
            env.Set("HARBOR_HOME", root);
            await Assert.That(TraceRecorder.ResolveTracesDirectory())
                .IsEqualTo(Path.Combine(root, "traces"));

            using (TraceRecorder.Start())
            {
                Emit("Turn", "env-session");
            }

            string path = Path.Combine(root, "traces", "env-session.jsonl");
            await Assert.That(File.Exists(path)).IsTrue();
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task WriterFailure_DisablesQuietlyAndNeverThrows()
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllText(Path.Combine(root, "traces"), "not a directory");
            using (var recorder = TraceRecorder.Start(root))
            {
                await Assert.That(recorder.IsDisabled).IsTrue();
                using Activity? activity = TestSource.StartActivity("Turn");
                activity?.SetTag("session.id", "unwritable");
            }

            using (var recorder = new TraceRecorder(
                       Path.Combine(root, "sink-traces"),
                       capacity: 4,
                       openStream: _ => new ThrowingStream(),
                       verbose: false))
            {
                Emit("Turn", "failing-sink");
                recorder.Dispose();
                await Assert.That(recorder.IsDisabled).IsTrue();
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task BoundedQueue_DropsOnOverflowAndFlushesCleanly()
    {
        string root = CreateTempRoot();
        try
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recorder = new TraceRecorder(
                Path.Combine(root, "traces"),
                capacity: 2,
                openStream: path => new BlockingStream(gate, path),
                verbose: false);
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    Emit("Tool.Execute", "bounded", activity =>
                    {
                        activity.SetTag("gen_ai.tool.name", "bash");
                        activity.SetTag("tool.outcome", "ok");
                    });
                }

                await Assert.That(recorder.DroppedCount).IsGreaterThan(0);
            }
            finally
            {
                gate.TrySetResult();
                recorder.Dispose();
            }

            await Assert.That(recorder.WrittenCount).IsGreaterThan(0);
            await Assert.That(recorder.WrittenCount + recorder.DroppedCount).IsEqualTo(20);
            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "bounded.jsonl"));
            await Assert.That(events.Count).IsEqualTo(recorder.WrittenCount);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task Verbose_AttachesRemainingTagsToTheFourCoarseKinds()
    {
        string root = CreateTempRoot();
        try
        {
            using (var recorder = new TraceRecorder(
                       Path.Combine(root, "traces"),
                       capacity: 8,
                       openStream: null,
                       verbose: true))
            {
                Emit("Permission.Check", "verbose", activity =>
                {
                    activity.SetTag("permission.tool", "write");
                    activity.SetTag("permission.decision", "ask");
                    activity.SetTag("permission.policy", "ruleset:write:*");
                    activity.SetTag("custom.detail", "extra");
                });
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "verbose.jsonl"));
            await Assert.That(events.Count).IsEqualTo(1);
            JsonElement details = events[0].GetProperty("details");
            await Assert.That(details.GetProperty("custom.detail").GetString()).IsEqualTo("extra");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static void Emit(string operation, string sessionId, Action<Activity>? tag = null)
    {
        using Activity? activity = TestSource.StartActivity(operation);
        if (activity is null)
        {
            throw new InvalidOperationException($"Activity '{operation}' was not sampled; is the recorder listening?");
        }

        activity.SetTag("session.id", sessionId);
        tag?.Invoke(activity);
    }

    private static JsonElement Json(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string CreateTempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteRoot(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task<List<JsonElement>> ReadEventsAsync(string path)
    {
        var events = new List<JsonElement>();
        string[] lines = await File.ReadAllLinesAsync(path).ConfigureAwait(false);
        foreach (string line in lines)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            events.Add(document.RootElement.Clone());
        }

        return events;
    }

    private abstract class StubStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class ThrowingStream : StubStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("sink failed");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("sink failed"));
    }

    private sealed class BlockingStream(TaskCompletionSource gate, string path) : StubStream
    {
        private readonly FileStream _inner = new(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
