using Harbor.Evals;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Tests;

public class UsageAccountingTests
{
    private const string Model = "openrouter/deepseek/deepseek-v4.1-flash-1214";

    private static PricingSnapshot Snapshot() => new()
    {
        SchemaVersion = 1,
        Currency = "USD",
        Model = Model,
        Source = "evals_pricing_catalog",
        RatesPerToken = new SortedDictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["input_uncached"] = 0.000000034m,
            ["input_cache_read"] = 0.0000000165m,
            ["output"] = 0.0000006m,
        },
    };

    [Test]
    public async Task HistoricalTraceSample_ComputesExactCostAndSeparatesCacheAndReasoning()
    {
        using var temp = new TempDirectory();
        EvalTestSupport.WriteTraceLines(Path.Combine(temp.Root, "attempt"),
            "s1",
            """{"ts":"2026-12-21T15:47:46.9+00:00","kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":9678,"tokens_out":69,"tokens_cache_read":384}""",
            """{"ts":"2026-12-21T15:47:46.9+00:00","kind":"turn","session_id":"s1","tokens_in":9678,"tokens_out":69,"tokens_cache_read":384,"tokens_reasoning":40}""");

        AttemptUsage usage = UsageAccumulator.Build(Path.Combine(temp.Root, "attempt"), "openrouter", Model, Snapshot());

        await Assert.That(usage.SchemaVersion).IsEqualTo(1);
        await Assert.That(usage.Coverage).IsEqualTo("complete");
        await Assert.That(usage.Model).IsEqualTo(Model);
        await Assert.That(usage.Provider).IsEqualTo("openrouter");
        await Assert.That(usage.LlmCallsObserved).IsEqualTo(1);
        await Assert.That(usage.LlmCallsWithUsage).IsEqualTo(1);
        await Assert.That(usage.Tokens.InputUncached ?? -1).IsEqualTo(9678);
        await Assert.That(usage.Tokens.InputCacheRead ?? -1).IsEqualTo(384);
        await Assert.That(usage.Tokens.Output ?? -1).IsEqualTo(69);
        await Assert.That(usage.Cost.Source).IsEqualTo("catalog_estimate");
        await Assert.That(usage.Cost.Total ?? -1m).IsEqualTo(0.000376788m);
        await Assert.That(usage.Cost.InputUncached ?? -1m).IsEqualTo(0.000329052m);
        await Assert.That(usage.Cost.InputCacheRead ?? -1m).IsEqualTo(0.000006336m);
        await Assert.That(usage.Cost.Output ?? -1m).IsEqualTo(0.0000414m);
    }

    [Test]
    public async Task ReasoningTokens_AreNotAddedToOutputOrChargedTwice()
    {
        using var temp = new TempDirectory();
        EvalTestSupport.WriteTraceLines(Path.Combine(temp.Root, "attempt"), "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":100,"tokens_cache_read":0,"tokens_reasoning":40}""");

        AttemptUsage usage = UsageAccumulator.Build(Path.Combine(temp.Root, "attempt"), "openrouter", Model, Snapshot());

        await Assert.That(usage.Tokens.Output ?? -1).IsEqualTo(100);
        await Assert.That(usage.Tokens.Reasoning ?? -1).IsEqualTo(40);
        await Assert.That(usage.Cost.Output ?? -1m).IsEqualTo(0.00006m);
        await Assert.That(usage.Cost.Total ?? -1m).IsEqualTo(0.000034m + 0.00006m);
    }

    [Test]
    public async Task ReasoningTokens_FlowFromTraceAndLeaveTraceStatsComplete()
    {
        using var temp = new TempDirectory();
        string attempt = Path.Combine(temp.Root, "attempt");
        EvalTestSupport.WriteTraceLines(attempt, "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":100,"tokens_cache_read":0,"tokens_reasoning":250}""");

        AttemptUsage usage = UsageAccumulator.Build(attempt, "openrouter", Model, Snapshot());
        await Assert.That(usage.Tokens.Reasoning ?? -1).IsEqualTo(250);
        await Assert.That(usage.Cost.Output ?? -1m).IsEqualTo(0.00006m)
            .Because("reasoning tokens are not charged a second time as visible output");

        TraceStatsArtifact trace = TraceMetricsBuilder.Build(attempt);
        await Assert.That(trace.Coverage).IsEqualTo("complete");
        await Assert.That(trace.Execution.LlmCalls).IsEqualTo(1);
    }

    [Test]
    public async Task ChildSession_IsCountedOnceInTotals()
    {
        using var temp = new TempDirectory();
        string attempt = Path.Combine(temp.Root, "attempt");
        EvalTestSupport.WriteTraceLines(attempt, "root",
            """{"kind":"llm","session_id":"root","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":10}""");
        EvalTestSupport.WriteTraceLines(attempt, "child",
            """{"kind":"llm","session_id":"child","parent_session_id":"root","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":2000,"tokens_out":20}""",
            """{"kind":"turn","session_id":"child","parent_session_id":"root","tokens_in":2000,"tokens_out":20}""");

        AttemptUsage usage = UsageAccumulator.Build(attempt, "openrouter", Model, Snapshot());

        await Assert.That(usage.TraceFiles).IsEqualTo(2);
        await Assert.That(usage.ChildSessions).IsEqualTo(1);
        await Assert.That(usage.LlmCallsObserved).IsEqualTo(2);
        await Assert.That(usage.Tokens.InputUncached ?? -1).IsEqualTo(3000);
        await Assert.That(usage.Tokens.Output ?? -1).IsEqualTo(30);
    }

    [Test]
    public async Task MissingAndPartialUsage_StayUnknownInsteadOfZero()
    {
        using var temp = new TempDirectory();
        AttemptUsage missing = UsageAccumulator.Build(Path.Combine(temp.Root, "no-traces"), "openrouter", Model, Snapshot());
        await Assert.That(missing.Coverage).IsEqualTo("missing");
        await Assert.That(missing.TraceFiles).IsEqualTo(0);
        await Assert.That(missing.Tokens.InputUncached is null).IsTrue();
        await Assert.That(missing.Tokens.Output is null).IsTrue();
        await Assert.That(missing.Cost.Source).IsEqualTo("unknown");
        await Assert.That(missing.Cost.Total is null).IsTrue();

        string partialAttempt = Path.Combine(temp.Root, "partial");
        EvalTestSupport.WriteTraceLines(partialAttempt, "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":10}""",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","error":"HTTP 429"}""");
        AttemptUsage partial = UsageAccumulator.Build(partialAttempt, "openrouter", Model, Snapshot());

        await Assert.That(partial.Coverage).IsEqualTo("partial");
        await Assert.That(partial.LlmCallsObserved).IsEqualTo(2);
        await Assert.That(partial.LlmCallsWithUsage).IsEqualTo(1);
        await Assert.That(partial.Tokens.InputUncached ?? -1).IsEqualTo(1000);
        await Assert.That(partial.Cost.Source).IsEqualTo("unknown");
        await Assert.That(partial.Cost.Total is null).IsTrue();
        await Assert.That(partial.Notes is not null && partial.Notes.Any(n => n.Contains("no usage record"))).IsTrue();
    }

    [Test]
    public async Task UnknownPricing_LeavesCostNullButKeepsTokens()
    {
        using var temp = new TempDirectory();
        EvalTestSupport.WriteTraceLines(Path.Combine(temp.Root, "attempt"), "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":10}""");

        AttemptUsage usage = UsageAccumulator.Build(Path.Combine(temp.Root, "attempt"), "openrouter", Model, PricingSnapshotStore.Unknown(Model));

        await Assert.That(usage.Coverage).IsEqualTo("complete");
        await Assert.That(usage.Tokens.InputUncached ?? -1).IsEqualTo(1000);
        await Assert.That(usage.Cost.Source).IsEqualTo("unknown");
        await Assert.That(usage.Cost.Total is null).IsTrue();
        await Assert.That(usage.Cost.InputUncached is null).IsTrue();
    }

    [Test]
    public async Task ProviderReportedCost_HasPriorityAndIsNotSilentlyMixed()
    {
        using var temp = new TempDirectory();
        string reported = Path.Combine(temp.Root, "reported");
        EvalTestSupport.WriteTraceLines(reported, "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":10,"provider_cost_usd":0.123}""",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":100,"tokens_out":1,"provider_cost_usd":0.456}""");
        AttemptUsage reportedUsage = UsageAccumulator.Build(reported, "openrouter", Model, Snapshot());
        await Assert.That(reportedUsage.Cost.Source).IsEqualTo("provider_reported");
        await Assert.That(reportedUsage.Cost.Total ?? -1m).IsEqualTo(0.579m);

        string mixed = Path.Combine(temp.Root, "mixed");
        EvalTestSupport.WriteTraceLines(mixed, "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":10,"provider_cost_usd":0.123}""",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":100,"tokens_out":1}""");
        AttemptUsage mixedUsage = UsageAccumulator.Build(mixed, "openrouter", Model, Snapshot());
        await Assert.That(mixedUsage.Cost.Source).IsEqualTo("unknown");
        await Assert.That(mixedUsage.Cost.Total is null).IsTrue();
        await Assert.That(mixedUsage.Notes is not null && mixedUsage.Notes.Any(n => n.Contains("not combined"))).IsTrue();
    }

    [Test]
    public async Task CorruptTraceLine_MakesCoveragePartialAndDoesNotFakeCompletion()
    {
        using var temp = new TempDirectory();
        EvalTestSupport.WriteTraceLines(Path.Combine(temp.Root, "attempt"), "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":10}""",
            "not json");

        AttemptUsage usage = UsageAccumulator.Build(Path.Combine(temp.Root, "attempt"), "openrouter", Model, Snapshot());

        await Assert.That(usage.CorruptLines).IsEqualTo(1);
        await Assert.That(usage.Coverage).IsEqualTo("partial");
        await Assert.That(usage.Cost.Total is null).IsTrue();
    }

    [Test]
    public async Task PricingCatalogSnapshot_IsLoadedSavedAndDeterministic()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        PricingSnapshot snapshot = PricingSnapshotStore.FromCatalog(repoRoot, Model);
        await Assert.That(snapshot.Model).IsEqualTo(Model);
        await Assert.That(snapshot.Source).IsEqualTo("evals_pricing_catalog");
        await Assert.That(PricingSnapshotStore.TryGetRate(snapshot, "input_uncached", out decimal inputRate)).IsTrue();
        await Assert.That(inputRate).IsEqualTo(0.000000034m);
        await Assert.That(PricingSnapshotStore.TryGetRate(snapshot, "output", out decimal outputRate)).IsTrue();
        await Assert.That(outputRate).IsEqualTo(0.0000006m);
        await Assert.That(PricingSnapshotStore.TryGetRate(snapshot, "input_cache_read", out decimal readRate)).IsTrue();
        await Assert.That(readRate).IsEqualTo(0.0000000165m);

        PricingSnapshot unknown = PricingSnapshotStore.FromCatalog(repoRoot, "unknown/model");
        await Assert.That(unknown.Source).IsEqualTo("unknown");
        await Assert.That(unknown.RatesPerToken is null).IsTrue();

        using var temp = new TempDirectory();
        string batchDir = Path.Combine(temp.Root, "batch");
        PricingSnapshot ensured = PricingSnapshotStore.EnsureBatchSnapshot(batchDir, repoRoot, Model);
        string snapshotPath = Path.Combine(batchDir, "pricing-snapshot.json");
        await Assert.That(File.Exists(snapshotPath)).IsTrue();
        await Assert.That(EvalTestSupport.JsonInt(snapshotPath, "schema_version")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonString(snapshotPath, "model")).IsEqualTo(Model);
        await Assert.That(EvalTestSupport.JsonDouble(snapshotPath, "rates_per_token", "output")).IsEqualTo(0.0000006);
        string first = File.ReadAllText(snapshotPath);
        PricingSnapshotStore.WriteBatch(batchDir, ensured);
        await Assert.That(File.ReadAllText(snapshotPath)).IsEqualTo(first);
        await Assert.That(PricingSnapshotStore.LoadBatch(batchDir).IsSuccess).IsTrue();
    }
}
