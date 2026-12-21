using Harbor.Evals;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Tests;

public class TraceMetricsTests
{
    [Test]
    public async Task Classifier_UsesStructuredCodeThenPayloadThenHeuristicThenUnknown()
    {
        ToolClassification structured = ToolErrorClassifier.Classify("bash", "anything", "TOOL_PERMISSION_DENIED");
        await Assert.That(structured.Category).IsEqualTo("policy_outcome");
        await Assert.That(structured.PrimaryOutcome).IsEqualTo("permission_denied");
        await Assert.That(structured.Source).IsEqualTo("error_code");

        ToolClassification payload = ToolErrorClassifier.Classify("bash", "TOOL_PERMISSION_DENIED: Permission denied", null);
        await Assert.That(payload.Category).IsEqualTo("policy_outcome");
        await Assert.That(payload.PrimaryOutcome).IsEqualTo("permission_denied");
        await Assert.That(payload.Source).IsEqualTo("trace_payload");

        ToolClassification validation = ToolErrorClassifier.Classify("bash", "TOOL_VALIDATION_FAILED: Missing required argument 'x'", null);
        await Assert.That(validation.Subcategory).IsEqualTo("argument_error");
        await Assert.That(validation.PrimaryOutcome).IsEqualTo("missing_required");
        await Assert.That(validation.Source).IsEqualTo("trace_payload");

        ToolClassification heuristic = ToolErrorClassifier.Classify("edit", "TOOL_ERROR: oldString not found: «x»", null);
        await Assert.That(heuristic.Subcategory).IsEqualTo("edit_error");
        await Assert.That(heuristic.PrimaryOutcome).IsEqualTo("old_string_not_found");
        await Assert.That(heuristic.Source).IsEqualTo("text_heuristic");

        ToolClassification unknown = ToolErrorClassifier.Classify("plugin_tool", "something opaque", "PLUGIN_CODE");
        await Assert.That(unknown.Category).IsEqualTo("unknown");
        await Assert.That(unknown.PrimaryOutcome).IsEqualTo("unknown");
        await Assert.That(unknown.Source).IsEqualTo("error_code");

        ToolClassification goal = ToolErrorClassifier.Classify("goal", "TOOL_ERROR: Session 's' has no goal.", null);
        await Assert.That(goal.Tags.Contains("goal_without_active_goal")).IsTrue();

        ToolClassification timeout = ToolErrorClassifier.Classify("bash", "timed out", null);
        await Assert.That(timeout.PrimaryOutcome).IsEqualTo("timeout");
        await Assert.That(timeout.Source).IsEqualTo("text_heuristic");

        ToolClassification executable = ToolErrorClassifier.Classify("ripgrep", "TOOL_ERROR: `rg` (ripgrep) is not installed or not on PATH.", null);
        await Assert.That(executable.PrimaryOutcome).IsEqualTo("executable_not_found");
        await Assert.That(executable.Subcategory).IsEqualTo("lookup_error");
    }

    [Test]
    public async Task TraceAggregation_SeparatesPolicyOutcomesAndTracksGroupsAndTags()
    {
        using var temp = new TempDirectory();
        string attempt = Path.Combine(temp.Root, "attempt");
        EvalTestSupport.WriteTraceLines(attempt, "a-root",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":100,"tokens_cache_read":500,"tokens_cache_write":20,"ttft_ms":100,"retries":1,"http_status":200}""",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":2000,"tokens_out":200,"tokens_cache_read":0,"ttft_ms":300,"retries":0,"http_status":429,"error":"HTTP 429"}""",
            """{"kind":"turn","session_id":"s1","duration_ms":500}""",
            """{"kind":"turn","session_id":"s1","duration_ms":500}""",
            """{"kind":"permission","session_id":"s1","name":"read","decision":"allow","policy":"ruleset:read:*"}""",
            """{"kind":"permission","session_id":"s1","name":"bash","decision":"deny","policy":"asker:none"}""",
            """{"kind":"tool","session_id":"s1","name":"read","args":"{\"path\":\"a.txt\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"read","args":"{\"path\":\"a.txt\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"edit","args":"{\"path\":\"a.txt\",\"oldString\":\"x\",\"newString\":\"y\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"read","args":"{\"path\":\"a.txt\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"ls","args":"{\"path\":\".\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"ls","args":"{\"path\":\".\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"read","args":"{\"path\":\"/home/x/.harbor/spill/s1/abc.txt\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"spill_read","args":"{\"path\":\"/home/x/.harbor/spill/s1/abc.txt\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"bash","args":"{\"command\":\"cat x\"}","outcome":"error","error":"TOOL_PERMISSION_DENIED: Permission denied"}""",
            """{"kind":"tool","session_id":"s1","name":"edit","args":"{\"path\":\"a.txt\",\"oldString\":\"x\",\"newString\":\"y\"}","outcome":"error","error":"TOOL_ERROR: oldString not found: «x»"}""",
            """{"kind":"tool","session_id":"s1","name":"ripgrep","args":"{}","outcome":"error","error":"TOOL_ERROR: `rg` (ripgrep) is not installed or not on PATH."}""",
            """{"kind":"tool","session_id":"s1","name":"goal","args":"{\"operation\":\"complete\"}","outcome":"error","error":"TOOL_ERROR: Session 's1' has no goal."}""",
            """{"kind":"tool","session_id":"s1","name":"goal","args":"{\"operation\":\"complete\"}","outcome":"error","error":"TOOL_ERROR: Session 's1' has no goal."}""",
            """{"kind":"tool","session_id":"s1","name":"bash","args":"{\"command\":\"sleep\"}","outcome":"error","error":"x","error_code":"TOOL_TIMEOUT"}""",
            """{"kind":"tool","session_id":"s1","name":"write","args":"{\"path\":\"result.txt\"}","outcome":"ok"}""",
            """{"kind":"tool","session_id":"s1","name":"bash","args":"{}","outcome":"error","error":"TOOL_VALIDATION_FAILED: Missing required argument 'x'"}""",
            """{"kind":"tool","session_id":"s1","name":"bash","args":"{}","outcome":"error","error":"something totally opaque"}""",
            """{"kind":"tool","session_id":"s1","name":"edit","args":"{\"path\":\"a.txt\"}","outcome":"error","error":"TOOL_ERROR: anchor mismatch"}""",
            """{"kind":"tool","session_id":"s1","name":"edit","args":"{\"path\":\"a.txt\"}","outcome":"error","error":"TOOL_ERROR: stale observation"}""",
            """{"kind":"compaction","session_id":"s1","op":"compact"}""");
        EvalTestSupport.WriteTraceLines(attempt, "z-child",
            """{"kind":"llm","session_id":"child","parent_session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":50,"tokens_out":5}""");
        EvalTestSupport.WriteFile(attempt, "home/.harbor/spill/s1/one.txt", "12345");
        EvalTestSupport.WriteFile(attempt, "home/.harbor/spill/s1/two.txt", "123");

        TraceStatsArtifact stats = TraceMetricsBuilder.Build(attempt);

        await Assert.That(stats.Coverage).IsEqualTo("complete");
        await Assert.That(stats.Records).IsGreaterThan(20);
        await Assert.That(stats.Execution.LlmCalls).IsEqualTo(3);
        await Assert.That(stats.Execution.Turns).IsEqualTo(2);
        await Assert.That(stats.Execution.Retries).IsEqualTo(1);
        await Assert.That(stats.Execution.ProviderErrors).IsEqualTo(1);
        await Assert.That(stats.Execution.DurationS is not null && Math.Abs(stats.Execution.DurationS.Value - 1.0) < 1e-9).IsTrue();
        await Assert.That(stats.Execution.TtftMsMean is not null && Math.Abs(stats.Execution.TtftMsMean.Value - 200.0) < 1e-9).IsTrue();

        await Assert.That(stats.Tools.Calls).IsEqualTo(19);
        await Assert.That(stats.Tools.Success).IsEqualTo(9);
        await Assert.That(stats.Tools.Errors).IsEqualTo(10);
        await Assert.That(stats.Tools.Denied).IsEqualTo(1);
        await Assert.That(stats.Tools.NonPolicyErrors).IsEqualTo(9);
        await Assert.That(stats.Permissions.Allows).IsEqualTo(1);
        await Assert.That(stats.Permissions.Denies).IsEqualTo(1);
        await Assert.That(stats.Permissions.PolicyReasons.GetValueOrDefault("asker:none")).IsEqualTo(1);

        await Assert.That(stats.Editing.EditAttempts).IsEqualTo(4);
        await Assert.That(stats.Editing.EditFailures).IsEqualTo(3);
        await Assert.That(stats.Editing.AnchorFailures).IsEqualTo(1);
        await Assert.That(stats.Editing.StaleFailures).IsEqualTo(1);

        await Assert.That(stats.Repetition.ExactRepeatCalls).IsEqualTo(7);
        await Assert.That(stats.Repetition.UnchangedRepeatReads).IsEqualTo(1);
        await Assert.That(stats.Repetition.PostMutationReads).IsEqualTo(1);
        await Assert.That(stats.Repetition.DuplicateReads).IsEqualTo(1);
        await Assert.That(stats.Repetition.DuplicateListings).IsEqualTo(1);
        await Assert.That(stats.Repetition.RepeatedIdenticalErrors).IsEqualTo(1);
        await Assert.That(stats.Repetition.SuspectedRedundantCalls).IsEqualTo(2);

        await Assert.That(stats.Spill.Files).IsEqualTo(2);
        await Assert.That(stats.Spill.Bytes).IsEqualTo(8);
        await Assert.That(stats.Spill.SpillReads).IsEqualTo(1);
        await Assert.That(stats.Spill.WrongToolReads).IsEqualTo(1);

        await Assert.That(stats.Context.FirstCallInputTokens ?? -1).IsEqualTo(1500);
        await Assert.That(stats.Context.PeakInputTokens ?? -1).IsEqualTo(2000);
        await Assert.That(stats.Context.Compactions).IsEqualTo(1);

        await Assert.That(stats.Cache.UncachedInputTokens ?? -1).IsEqualTo(3050);
        await Assert.That(stats.Cache.CacheReadTokens ?? -1).IsEqualTo(500);
        await Assert.That(stats.Cache.CacheWriteTokens ?? -1).IsEqualTo(20);
        await Assert.That(stats.Cache.ReuseRate is not null && Math.Abs(stats.Cache.ReuseRate.Value - 500.0 / 3550.0) < 1e-9).IsTrue();

        await Assert.That(stats.Subagents.Sessions).IsEqualTo(1);
        await Assert.That(stats.Subagents.ChildCalls).IsEqualTo(1);
        await Assert.That(stats.Subagents.ChildInputUncachedTokens ?? -1).IsEqualTo(50);
        await Assert.That(stats.Subagents.ChildOutputTokens ?? -1).IsEqualTo(5);

        await Assert.That(stats.ToolErrors.Total).IsEqualTo(10);
        await Assert.That(stats.ToolErrors.PolicyOutcomes).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.NonPolicyErrors).IsEqualTo(9);
        await Assert.That(stats.ToolErrors.ByCategory.GetValueOrDefault("policy_outcome")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.ByPrimaryOutcome.GetValueOrDefault("permission_denied")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.ByPrimaryOutcome.GetValueOrDefault("old_string_not_found")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.ByPrimaryOutcome.GetValueOrDefault("executable_not_found")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.ByPrimaryOutcome.GetValueOrDefault("unknown")).IsEqualTo(3);
        await Assert.That(stats.ToolErrors.ClassificationSources.GetValueOrDefault("error_code")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.ClassificationSources.GetValueOrDefault("trace_payload")).IsEqualTo(4);
        await Assert.That(stats.ToolErrors.ClassificationSources.GetValueOrDefault("text_heuristic")).IsEqualTo(4);
        await Assert.That(stats.ToolErrors.ClassificationSources.GetValueOrDefault("unknown")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.BehaviorTags.GetValueOrDefault("goal_without_active_goal")).IsEqualTo(2);
        await Assert.That(stats.ToolErrors.BehaviorTags.GetValueOrDefault("repeated_identical_error")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.BehaviorTags.GetValueOrDefault("duplicate_read")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.BehaviorTags.GetValueOrDefault("duplicate_listing")).IsEqualTo(1);
        await Assert.That(stats.ToolErrors.BehaviorTags.GetValueOrDefault("spill_wrong_tool")).IsEqualTo(1);
        await Assert.That(stats.ErrorFingerprints.Any(f => f.Count == 2 && f.PrimaryOutcome == "unknown")).IsTrue();
        await Assert.That(stats.Recovery.RepairsAttempted).IsEqualTo(0);
    }

    [Test]
    public async Task ContextFirstRequestMetrics_AreParsedWithoutInventingMissingFields()
    {
        using var temp = new TempDirectory();
        string attempt = Path.Combine(temp.Root, "attempt");
        EvalTestSupport.WriteTraceLines(attempt, "a-root",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"m","tokens_in":100,"tokens_cache_read":25,"ttft_ms":100,"system_prompt_chars":1234,"system_prompt_tokens_estimated":309,"tool_definition_count":12,"tool_definition_bytes":5678,"tool_definition_tokens_estimated":1420,"skill_catalog_count":4,"skill_catalog_chars":812,"skill_catalog_tokens_estimated":203,"project_context_tokens_estimated":50,"message_history_tokens_estimated":600,"provider_input_tokens_actual":125,"context_window":8192,"reserved_output_tokens":1024,"estimated_remaining_budget":4839}""",
            """{"kind":"turn","session_id":"s1","duration_ms":50,"system_prompt_chars":9999}""");

        TraceStatsArtifact stats = TraceMetricsBuilder.Build(attempt);
        TraceContextRequestMetrics? first = stats.Context.FirstRequest;
        await Assert.That(first).IsNotNull();
        await Assert.That(first!.SystemPromptChars ?? -1).IsEqualTo(1234);
        await Assert.That(first.SystemPromptTokensEstimated ?? -1).IsEqualTo(309);
        await Assert.That(first.ToolDefinitionCount ?? -1).IsEqualTo(12);
        await Assert.That(first.ToolDefinitionBytes ?? -1).IsEqualTo(5678);
        await Assert.That(first.ToolDefinitionTokensEstimated ?? -1).IsEqualTo(1420);
        await Assert.That(first.SkillCatalogCount ?? -1).IsEqualTo(4);
        await Assert.That(first.SkillCatalogChars ?? -1).IsEqualTo(812);
        await Assert.That(first.SkillCatalogTokensEstimated ?? -1).IsEqualTo(203);
        await Assert.That(first.ProjectContextTokensEstimated ?? -1).IsEqualTo(50);
        await Assert.That(first.MessageHistoryTokensEstimated ?? -1).IsEqualTo(600);
        await Assert.That(first.ProviderInputTokensActual ?? -1).IsEqualTo(125);
        await Assert.That(first.ContextWindow ?? -1).IsEqualTo(8192);
        await Assert.That(first.ReservedOutputTokens ?? -1).IsEqualTo(1024);
        await Assert.That(first.EstimatedRemainingBudget ?? -1).IsEqualTo(4839);

        using var tempOld = new TempDirectory();
        string oldAttempt = Path.Combine(tempOld.Root, "attempt");
        EvalTestSupport.WriteTraceLines(oldAttempt, "old",
            """{"kind":"llm","session_id":"old","provider":"openrouter","model":"m","tokens_in":10,"tokens_out":1}""");
        TraceStatsArtifact old = TraceMetricsBuilder.Build(oldAttempt);
        await Assert.That(old.Context.FirstRequest is null).IsTrue();
    }

    [Test]
    public async Task MissingAndCorruptTraces_ReportCoverageFailClosed()
    {
        TraceStatsArtifact missing = TraceMetricsBuilder.BuildFromFiles([], null);
        await Assert.That(missing.Coverage).IsEqualTo("missing");
        await Assert.That(missing.TraceFiles).IsEqualTo(0);
        await Assert.That(missing.CoverageNotes is not null && missing.CoverageNotes.Any(n => n.Contains("no Harbor trace"))).IsTrue();

        using var temp = new TempDirectory();
        EvalTestSupport.WriteTraceLines(temp.Root, "s1",
            """{"kind":"llm","session_id":"s1","tokens_in":10,"tokens_out":1}""",
            "corrupt");
        TraceStatsArtifact partial = TraceMetricsBuilder.BuildFromFiles(Directory.GetFiles(Path.Combine(temp.Root, "home", ".harbor", "traces"), "*.jsonl"), null);
        await Assert.That(partial.Coverage).IsEqualTo("partial");
        await Assert.That(partial.CorruptLines).IsEqualTo(1);
        await Assert.That(partial.CoverageNotes is not null && partial.CoverageNotes.Any(n => n.Contains("corrupt"))).IsTrue();
    }
}
