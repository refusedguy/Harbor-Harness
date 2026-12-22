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
    private static readonly ActivitySource DebugTestSource = new(TraceRecorder.DebugSourceName);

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
    public async Task RepairRecord_CapturesMethodStatusAndExecutionSuccess()
    {
        string root = CreateTempRoot();
        try
        {
            const string session = "sess-repair";
            using (var recorder = TraceRecorder.Start(root))
            {
                Emit("Tool.Repair", session, activity =>
                {
                    activity.SetTag("gen_ai.tool.name", "edit");
                    activity.SetTag("repair.method", "whitespace_anchor");
                    activity.SetTag("repair.phase", "post_failure");
                    activity.SetTag("repair.status", "applied");
                    activity.SetTag("repair.execution_success", true);
                    activity.SetTag("repair.detail", "repaired unique anchor");
                });
                Emit("Tool.Execute", session, activity =>
                {
                    activity.SetTag("gen_ai.tool.name", "edit");
                    activity.SetTag("tool.outcome", "ok");
                    activity.SetTag("tool.raw_outcome", "error");
                });
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", session + ".jsonl"));
            JsonElement repair = events.Single(e => e.GetProperty("kind").GetString() == "repair");
            await Assert.That(repair.GetProperty("name").GetString()).IsEqualTo("edit");
            await Assert.That(repair.GetProperty("method").GetString()).IsEqualTo("whitespace_anchor");
            await Assert.That(repair.GetProperty("phase").GetString()).IsEqualTo("post_failure");
            await Assert.That(repair.GetProperty("status").GetString()).IsEqualTo("applied");
            await Assert.That(repair.GetProperty("execution_success").GetString()).IsEqualTo("True");
            JsonElement tool = events.Single(e => e.GetProperty("kind").GetString() == "tool");
            await Assert.That(tool.GetProperty("raw_outcome").GetString()).IsEqualTo("error");
            await Assert.That(tool.GetProperty("outcome").GetString()).IsEqualTo("ok");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task TurnAndLlmRecords_IncludeContextObservabilityFields()
    {
        string root = CreateTempRoot();
        try
        {
            const string session = "sess-context";
            using (var recorder = TraceRecorder.Start(root))
            {
                Emit("Turn", session, activity =>
                {
                    activity.SetTag("turn.id", 1);
                    activity.SetTag("tokens.in", 100);
                    activity.SetTag("tokens.cache_read", 25);
                    SetContextTags(activity);
                    activity.SetTag("context.provider_input_tokens_actual", 125L);
                });
                Emit("LLM.Call", session, activity =>
                {
                    activity.SetTag("gen_ai.provider.name", "openai");
                    activity.SetTag("gen_ai.request.model", "gpt-test");
                    activity.SetTag("gen_ai.prompt.tokens", 100);
                    activity.SetTag("gen_ai.cache_read.tokens", 25);
                    SetContextTags(activity);
                    activity.SetTag("context.provider_input_tokens_actual", 125L);
                });
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", session + ".jsonl"));
            await Assert.That(events.Count).IsEqualTo(2);
            foreach (JsonElement record in events)
            {
                await Assert.That(record.GetProperty("system_prompt_chars").GetInt32()).IsEqualTo(1_234);
                await Assert.That(record.GetProperty("system_prompt_tokens_estimated").GetInt32()).IsEqualTo(309);
                await Assert.That(record.GetProperty("tool_definition_count").GetInt32()).IsEqualTo(12);
                await Assert.That(record.GetProperty("tool_definition_bytes").GetInt64()).IsEqualTo(5_678L);
                await Assert.That(record.GetProperty("tool_definition_tokens_estimated").GetInt32()).IsEqualTo(1_420);
                await Assert.That(record.GetProperty("skill_catalog_count").GetInt32()).IsEqualTo(4);
                await Assert.That(record.GetProperty("skill_catalog_chars").GetInt32()).IsEqualTo(812);
                await Assert.That(record.GetProperty("skill_catalog_tokens_estimated").GetInt32()).IsEqualTo(203);
                await Assert.That(record.GetProperty("project_context_tokens_estimated").GetInt32()).IsEqualTo(50);
                await Assert.That(record.GetProperty("message_history_tokens_estimated").GetInt32()).IsEqualTo(600);
                await Assert.That(record.GetProperty("provider_input_tokens_actual").GetInt64()).IsEqualTo(125L);
                await Assert.That(record.GetProperty("context_window").GetInt32()).IsEqualTo(8_192);
                await Assert.That(record.GetProperty("reserved_output_tokens").GetInt32()).IsEqualTo(1_024);
                await Assert.That(record.GetProperty("estimated_remaining_budget").GetInt32()).IsEqualTo(4_839);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static void SetContextTags(Activity activity)
    {
        activity.SetTag("context.system_prompt_chars", 1_234);
        activity.SetTag("context.system_prompt_tokens_estimated", 309);
        activity.SetTag("context.tool_definition_count", 12);
        activity.SetTag("context.tool_definition_bytes", 5_678L);
        activity.SetTag("context.tool_definition_tokens_estimated", 1_420);
        activity.SetTag("context.skill_catalog_count", 4);
        activity.SetTag("context.skill_catalog_chars", 812);
        activity.SetTag("context.skill_catalog_tokens_estimated", 203);
        activity.SetTag("context.project_context_tokens_estimated", 50);
        activity.SetTag("context.message_history_tokens_estimated", 600);
        activity.SetTag("context.context_window", 8_192);
        activity.SetTag("context.reserved_output_tokens", 1_024);
        activity.SetTag("context.estimated_remaining_budget", 4_839);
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

    [Test]
    public async Task DebugFlag_ParsesOnlyTruthyValues()
    {
        await Assert.That(TraceRecorder.IsEnabledValue("1")).IsTrue();
        await Assert.That(TraceRecorder.IsEnabledValue("true")).IsTrue();
        await Assert.That(TraceRecorder.IsEnabledValue("YES")).IsTrue();
        await Assert.That(TraceRecorder.IsEnabledValue("On")).IsTrue();
        foreach (string? value in new string?[] { null, "", "0", "false", "no", "off", "2", "enabled" })
        {
            await Assert.That(TraceRecorder.IsEnabledValue(value)).IsFalse();
        }
    }

    [Test]
    public async Task DebugDisabled_DebugRecordsAreNotCaptured_AndNoStartupRecordIsWritten()
    {
        string root = CreateTempRoot();
        try
        {
            StartupDebug.ResetForTests(false);
            using (var recorder = new TraceRecorder(Path.Combine(root, "traces"), capacity: 8, debug: false))
            {
                await Assert.That(recorder.IsDisabled).IsFalse();
                for (int i = 0; i < 5; i++) EmitDebug("ipc", "off-session");
                Emit("Turn", "off-session");
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "off-session.jsonl"));
            await Assert.That(events.Count).IsEqualTo(1);
            await Assert.That(events[0].GetProperty("kind").GetString()).IsEqualTo("turn");
            await Assert.That(File.Exists(Path.Combine(root, "traces", "startup.jsonl"))).IsFalse();
        }
        finally
        {
            StartupDebug.ResetForTests();
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task DebugEnabled_EmitsKindsFieldsStartupAndRedactsPlantedSecrets()
    {
        string root = CreateTempRoot();
        try
        {
            const string secretProvider = "sk-debug-secret-0123456789";
            const string secretBearer = "Bearer tok-debug-secret-abcdef";
            StartupDebug.ResetForTests(true);
            StartupDebug.Mark("entry");
            StartupDebug.Mark("host-built");
            using (var recorder = new TraceRecorder(Path.Combine(root, "traces"), capacity: 64, debug: true))
            {
                Emit("Turn", "sess-debug", activity =>
                {
                    activity.SetTag("turn.id", 1);
                    activity.SetTag("turn.cost_usd", 0.25);
                    activity.SetTag("tokens.in", 75);
                    activity.SetTag("tokens.out", 10);
                    activity.SetTag("tokens.cache_read", 25);
                });
                Emit("LLM.Call", "sess-debug", activity =>
                {
                    activity.SetTag("gen_ai.provider.name", "openai");
                    activity.SetTag("gen_ai.request.model", "gpt-test");
                    activity.SetTag("gen_ai.prompt.tokens", 75);
                    activity.SetTag("gen_ai.completion.tokens", 10);
                    activity.SetTag("gen_ai.cache_read.tokens", 25);
                    activity.SetTag("llm.ttft_ms", 42.5);
                    activity.SetTag("llm.retries", 1);
                    activity.SetTag("http.status_code", 429);
                    activity.SetTag("llm.error_kind", "RateLimit");
                    activity.SetTag("error", "api_key=" + secretProvider);
                });
                Emit("Tool.Execute", "sess-debug", activity =>
                {
                    activity.SetTag("gen_ai.tool.name", "bash");
                    activity.SetTag("gen_ai.tool.call.id", "call-1");
                    activity.SetTag("tool.args", Json("{\"command\":\"ls\",\"password\":\"hunter2\"}"));
                    activity.SetTag("tool.outcome", "ok");
                    activity.SetTag("tool.exit_code", 7);
                });
                EmitDebug("ipc", "sess-debug", activity =>
                {
                    activity.SetTag("ipc.op", "request");
                    activity.SetTag("ipc.side", "client");
                    activity.SetTag("ipc.request_type", "SendPromptRequest");
                    activity.SetTag("ipc.response_type", "OkResponse");
                    activity.SetTag("error", "Authorization: " + secretBearer);
                });
                EmitDebug("provider", "sess-debug", activity =>
                {
                    activity.SetTag("provider.op", "retry");
                    activity.SetTag("gen_ai.provider.name", "openai");
                    activity.SetTag("gen_ai.request.model", "gpt-test");
                    activity.SetTag("provider.attempt", 2);
                    activity.SetTag("provider.error_kind", "RateLimit");
                });
                EmitDebug("lsp", "sess-debug", activity =>
                {
                    activity.SetTag("lsp.op", "diagnostics");
                    activity.SetTag("lsp.file", "/tmp/plant.cs");
                    activity.SetTag("lsp.server", "csharp");
                    activity.SetTag("lsp.diagnostic_count", 3);
                });
                EmitDebug("compaction", "sess-debug", activity =>
                {
                    activity.SetTag("compaction.op", "result");
                    activity.SetTag("compaction.estimate_tokens", 1000);
                    activity.SetTag("compaction.actual_tokens", 200);
                    activity.SetTag("compaction.savings", 800);
                    activity.SetTag("compaction.pruned_messages", 5);
                    activity.SetTag("compaction.retries", 1);
                });
                EmitDebug("memory", "sess-debug", activity =>
                {
                    activity.SetTag("heap_bytes", 1_048_576L);
                    activity.SetTag("working_set_bytes", 2_097_152L);
                    activity.SetTag("threads", 12);
                });
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "sess-debug.jsonl"));
            string[] kinds = events.Select(e => e.GetProperty("kind").GetString()!).ToArray();
            await Assert.That(kinds).Contains("turn");
            await Assert.That(kinds).Contains("llm");
            await Assert.That(kinds).Contains("tool");
            await Assert.That(kinds).Contains("provider");
            await Assert.That(kinds).Contains("ipc");
            await Assert.That(kinds).Contains("lsp");
            await Assert.That(kinds).Contains("compaction");
            await Assert.That(kinds).Contains("memory");

            JsonElement llm = events.First(e => e.GetProperty("kind").GetString() == "llm");
            await Assert.That(llm.GetProperty("error_kind").GetString()).IsEqualTo("RateLimit");
            JsonElement providerCall = events.First(e =>
                e.GetProperty("kind").GetString() == "provider" && e.TryGetProperty("op", out JsonElement op) && op.GetString() == "call");
            await Assert.That(providerCall.GetProperty("cache_hit_pct").GetDouble()).IsEqualTo(25.0);
            await Assert.That(providerCall.GetProperty("http_status").GetInt32()).IsEqualTo(429);
            JsonElement tool = events.First(e => e.GetProperty("kind").GetString() == "tool");
            await Assert.That(tool.GetProperty("exit_code").GetInt32()).IsEqualTo(7);
            await Assert.That(tool.GetProperty("call_id").GetString()).IsEqualTo("call-1");
            await Assert.That(tool.GetProperty("args").GetString()).Contains("[redacted]");
            JsonElement compaction = events.First(e => e.GetProperty("kind").GetString() == "compaction");
            await Assert.That(compaction.GetProperty("savings").GetInt64()).IsEqualTo(800L);
            await Assert.That(compaction.GetProperty("actual_tokens").GetInt64()).IsEqualTo(200L);
            JsonElement memory = events.First(e => e.GetProperty("kind").GetString() == "memory");
            await Assert.That(memory.GetProperty("heap_bytes").GetInt64()).IsEqualTo(1_048_576L);
            await Assert.That(memory.GetProperty("threads").GetInt32()).IsEqualTo(12);
            JsonElement lsp = events.First(e => e.GetProperty("kind").GetString() == "lsp");
            await Assert.That(lsp.GetProperty("diagnostic_count").GetInt32()).IsEqualTo(3);

            string allText = string.Join('\n', events.Select(e => e.GetRawText()));
            await Assert.That(allText).DoesNotContain(secretProvider);
            await Assert.That(allText).DoesNotContain("tok-debug-secret-abcdef");
            await Assert.That(allText).DoesNotContain("hunter2");
            await Assert.That(allText).Contains("[redacted]");

            List<JsonElement> startup = await ReadEventsAsync(Path.Combine(root, "traces", "startup.jsonl"));
            await Assert.That(startup.Count).IsEqualTo(1);
            JsonElement startupRecord = startup[0];
            await Assert.That(startupRecord.GetProperty("kind").GetString()).IsEqualTo("startup");
            await Assert.That(startupRecord.GetProperty("phases").GetArrayLength()).IsEqualTo(2);
            await Assert.That(startupRecord.GetProperty("total_ms").GetDouble()).IsGreaterThanOrEqualTo(0.0);
            await Assert.That(startupRecord.TryGetProperty("heap_bytes", out _)).IsTrue();
            await Assert.That(startupRecord.TryGetProperty("working_set_bytes", out _)).IsTrue();
            await Assert.That(startupRecord.TryGetProperty("threads", out _)).IsTrue();
        }
        finally
        {
            StartupDebug.ResetForTests();
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task DebugBoundedQueue_DropsAndCountsDebugRecordsToo()
    {
        string root = CreateTempRoot();
        try
        {
            StartupDebug.ResetForTests(false);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recorder = new TraceRecorder(
                Path.Combine(root, "traces"),
                capacity: 2,
                openStream: path => new BlockingStream(gate, path),
                debug: true);
            try
            {
                for (int i = 0; i < 20; i++) EmitDebug("ipc", "bounded-debug", activity => activity.SetTag("ipc.op", "request"));
                await Assert.That(recorder.DroppedCount).IsGreaterThan(0);
            }
            finally
            {
                gate.TrySetResult();
                recorder.Dispose();
            }

            await Assert.That(recorder.WrittenCount + recorder.DroppedCount).IsEqualTo(20);
            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "bounded-debug.jsonl"));
            await Assert.That(events.Count).IsEqualTo(recorder.WrittenCount);
        }
        finally
        {
            StartupDebug.ResetForTests();
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task DebugFailIsolation_UnwritableDirectoryAndThrowingStreamNeverThrow()
    {
        string root = CreateTempRoot();
        try
        {
            StartupDebug.ResetForTests(false);
            File.WriteAllText(Path.Combine(root, "traces"), "not a directory");
            using (var recorder = new TraceRecorder(Path.Combine(root, "traces"), capacity: 4, debug: true))
            {
                await Assert.That(recorder.IsDisabled).IsTrue();
                EmitDebug("memory", "debug-unwritable", activity => activity.SetTag("heap_bytes", 1L));
                EmitDebug("lsp", "debug-unwritable", activity => activity.SetTag("lsp.op", "notify"));
            }

            using (var recorder = new TraceRecorder(
                       Path.Combine(root, "sink-debug"),
                       capacity: 4,
                       openStream: _ => new ThrowingStream(),
                       debug: true))
            {
                EmitDebug("compaction", "debug-failing", activity => activity.SetTag("compaction.op", "trigger"));
                recorder.Dispose();
                await Assert.That(recorder.IsDisabled).IsTrue();
            }
        }
        finally
        {
            StartupDebug.ResetForTests();
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task SubAgentTrace_RecordsParentLinkageFromAncestorActivity()
    {
        string root = CreateTempRoot();
        try
        {
            using (TraceRecorder.Start(root))
            using (Activity? run = TestSource.StartActivity("SubAgent.Run"))
            {
                run!.SetTag("parent_session_id", "parent-1");
                run.SetTag("subagent_id", "child-1");
                Emit("Turn", "child-1", activity =>
                {
                    activity.SetTag("turn.id", 1);
                    activity.SetTag("gen_ai.request.model", "gpt-test");
                    activity.SetTag("turn.cost_usd", 0.25);
                    activity.SetTag("tokens.in", 40);
                    activity.SetTag("tokens.out", 10);
                });
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "child-1.jsonl"));
            await Assert.That(events.Count).IsEqualTo(1);
            JsonElement turn = events[0];
            await Assert.That(turn.GetProperty("session_id").GetString()).IsEqualTo("child-1");
            await Assert.That(turn.GetProperty("parent_session_id").GetString()).IsEqualTo("parent-1");
            await Assert.That(turn.GetProperty("subagent_id").GetString()).IsEqualTo("child-1");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public async Task Start_ReadsHarborDebugEnvironmentFlag()
    {
        string root = CreateTempRoot();
        try
        {
            using (var env = new EnvScope("HARBOR_DEBUG"))
            {
                env.Set("HARBOR_DEBUG", "yes");
                StartupDebug.ResetForTests();
                using (var recorder = TraceRecorder.Start(root))
                {
                    Emit("Turn", "env-debug");
                    EmitDebug("provider", "env-debug", activity => activity.SetTag("provider.op", "retry"));
                }
            }

            List<JsonElement> events = await ReadEventsAsync(Path.Combine(root, "traces", "env-debug.jsonl"));
            await Assert.That(events.Select(e => e.GetProperty("kind").GetString()!).ToArray())
                .IsEquivalentTo(["turn", "provider"]);
        }
        finally
        {
            StartupDebug.ResetForTests();
            DeleteRoot(root);
        }
    }

    private static void EmitDebug(string kind, string sessionId, Action<Activity>? tag = null)
    {
        using Activity? activity = DebugTestSource.StartActivity(kind);
        if (activity is null) return;
        activity.SetTag("session.id", sessionId);
        tag?.Invoke(activity);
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
