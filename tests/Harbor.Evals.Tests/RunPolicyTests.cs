using CSharpFunctionalExtensions;
using Harbor.Evals;
using Harbor.Evals.Reporting;

namespace Harbor.Evals.Tests;

public class RunPolicyTests
{
    [Test]
    public async Task BudgetGuard_StopsAtAttemptDurationAndCostLimits()
    {
        var started = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        var attemptLimit = BudgetLimits.Create(null, 2, null);
        await Assert.That(attemptLimit.IsSuccess).IsTrue();
        var attempts = new BudgetGuard(attemptLimit.Value, started);
        await Assert.That(attempts.CheckBeforeAttempt(started) is null).IsTrue();
        attempts.RecordAttempt(0.001m, priced: true);
        await Assert.That(attempts.CheckBeforeAttempt(started.AddSeconds(1)) is null).IsTrue();
        attempts.RecordAttempt(0.001m, priced: true);
        BudgetStop? attemptStop = attempts.CheckBeforeAttempt(started.AddSeconds(2));
        await Assert.That(attemptStop is not null).IsTrue();
        await Assert.That(attemptStop!.Reason).IsEqualTo(BudgetStopReasons.MaxAttempts);

        var durationLimit = BudgetLimits.Create(null, null, 10);
        await Assert.That(durationLimit.IsSuccess).IsTrue();
        var duration = new BudgetGuard(durationLimit.Value, started);
        await Assert.That(duration.CheckBeforeAttempt(started.AddSeconds(9)) is null).IsTrue();
        BudgetStop? durationStop = duration.CheckBeforeAttempt(started.AddSeconds(10));
        await Assert.That(durationStop is not null).IsTrue();
        await Assert.That(durationStop!.Reason).IsEqualTo(BudgetStopReasons.MaxDuration);

        var costLimit = BudgetLimits.Create(0.002m, null, null);
        await Assert.That(costLimit.IsSuccess).IsTrue();
        var cost = new BudgetGuard(costLimit.Value, started);
        cost.RecordAttempt(0.001m, priced: true);
        await Assert.That(cost.CheckBeforeAttempt(started) is null).IsTrue();
        cost.RecordAttempt(0.001m, priced: true);
        BudgetStop? costStop = cost.CheckBeforeAttempt(started);
        await Assert.That(costStop is not null).IsTrue();
        await Assert.That(costStop!.Reason).IsEqualTo(BudgetStopReasons.MaxEstimatedCostUsd);
    }

    [Test]
    public async Task BudgetGuard_FailsClosedWhenUsageIsUnpricedAndRecordsRunStatus()
    {
        var started = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        Result<BudgetLimits> limits = BudgetLimits.Create(1.0m, 10, 600);
        await Assert.That(limits.IsSuccess).IsTrue();
        var guard = new BudgetGuard(limits.Value, started);
        guard.RecordAttempt(null, priced: false);

        BudgetStop? stop = guard.CheckBeforeAttempt(started.AddSeconds(5));
        await Assert.That(stop is not null).IsTrue();
        await Assert.That(stop!.Reason).IsEqualTo(BudgetStopReasons.IncompleteCostCoverage);

        RunStatusArtifact status = guard.BuildRunStatus(1, started.AddSeconds(5), true, stop.Reason, TimeoutLanePolicy.Smoke, 1, 1);
        await Assert.That(status.SchemaVersion).IsEqualTo(1);
        await Assert.That(status.Budget.AttemptsExecuted).IsEqualTo(1);
        await Assert.That(status.Budget.UnpricedAttempts).IsEqualTo(1);
        await Assert.That(status.Budget.EstimatedCostUsd is null).IsTrue();
        await Assert.That(status.Budget.StoppedEarly).IsTrue();
        await Assert.That(status.Budget.StopReason).IsEqualTo("incomplete_cost_coverage");
        await Assert.That(status.TimeoutLane).IsEqualTo("smoke");
        await Assert.That(status.VerifierTimeoutPolicy).IsEqualTo("task_defined");
        await Assert.That(status.Budget.Notes.Any(note => note.Contains("incomplete or unknown usage", StringComparison.Ordinal))).IsTrue();

        await Assert.That(BudgetLimits.Create(-0.01m, null, null).IsFailure).IsTrue();
        await Assert.That(BudgetLimits.Create(null, 0, null).IsFailure).IsTrue();
        await Assert.That(BudgetLimits.Create(null, null, 0).IsFailure).IsTrue();
    }

    [Test]
    public async Task TimeoutLane_CapsAttemptTimeoutAndLeavesVerifierTimeoutPolicyTaskDefined()
    {
        var smoke = TimeoutLanePolicy.Parse("smoke");
        var standard = TimeoutLanePolicy.Parse("STANDARD");
        var extended = TimeoutLanePolicy.Parse("extended");
        await Assert.That(smoke.IsSuccess).IsTrue();
        await Assert.That(standard.IsSuccess).IsTrue();
        await Assert.That(extended.IsSuccess).IsTrue();
        await Assert.That(smoke.Value).IsEqualTo("smoke");
        await Assert.That(standard.Value).IsEqualTo("standard");
        await Assert.That(extended.Value).IsEqualTo("extended");
        await Assert.That(TimeoutLanePolicy.Parse("unknown").IsFailure).IsTrue();

        await Assert.That(TimeoutLanePolicy.EffectiveAttemptTimeoutSeconds("smoke", 600)).IsEqualTo(240);
        await Assert.That(TimeoutLanePolicy.EffectiveAttemptTimeoutSeconds("smoke", 30)).IsEqualTo(30);
        await Assert.That(TimeoutLanePolicy.EffectiveAttemptTimeoutSeconds("standard", 900)).IsEqualTo(600);
        await Assert.That(TimeoutLanePolicy.EffectiveAttemptTimeoutSeconds("standard", 120)).IsEqualTo(120);
        await Assert.That(TimeoutLanePolicy.EffectiveAttemptTimeoutSeconds("extended", 1800)).IsEqualTo(1800);
    }

    [Test]
    public async Task RunPolicyOptions_ParseBudgetTimeoutAndRetryFlags()
    {
        Result<RunPolicyOptions> defaults = RunPolicyOptions.ParseFromArgs([]);
        await Assert.That(defaults.IsSuccess).IsTrue();
        await Assert.That(defaults.Value.TimeoutLane).IsEqualTo("standard");
        await Assert.That(defaults.Value.InfrastructureRetryLimit).IsEqualTo(1);
        await Assert.That(defaults.Value.Budget.HasAnyLimit).IsFalse();

        Result<RunPolicyOptions> parsed = RunPolicyOptions.ParseFromArgs([
            "--max-estimated-cost-usd", "2.50",
            "--max-attempts", "12",
            "--max-duration", "5m",
            "--timeout-lane", "smoke",
            "--infra-retries", "0",
        ]);
        await Assert.That(parsed.IsSuccess).IsTrue();
        await Assert.That(parsed.Value.Budget.MaxEstimatedCostUsd ?? -1m).IsEqualTo(2.5m);
        await Assert.That(parsed.Value.Budget.MaxAttempts ?? -1).IsEqualTo(12);
        await Assert.That(parsed.Value.Budget.MaxDurationSeconds ?? -1).IsEqualTo(300);
        await Assert.That(parsed.Value.TimeoutLane).IsEqualTo("smoke");
        await Assert.That(parsed.Value.InfrastructureRetryLimit).IsEqualTo(0);

        Result<RunPolicyOptions> seconds = RunPolicyOptions.ParseFromArgs(["--max-duration", "90s"]);
        Result<RunPolicyOptions> hours = RunPolicyOptions.ParseFromArgs(["--max-duration", "2h"]);
        await Assert.That(seconds.IsSuccess).IsTrue();
        await Assert.That(hours.IsSuccess).IsTrue();
        await Assert.That(seconds.Value.Budget.MaxDurationSeconds ?? -1).IsEqualTo(90);
        await Assert.That(hours.Value.Budget.MaxDurationSeconds ?? -1).IsEqualTo(7200);
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--max-estimated-cost-usd", "abc"]).IsFailure).IsTrue();
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--max-attempts", "0"]).IsFailure).IsTrue();
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--max-duration", "0"]).IsFailure).IsTrue();
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--max-duration", "5d"]).IsFailure).IsTrue();
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--timeout-lane", "bogus"]).IsFailure).IsTrue();
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--infra-retries", "3"]).IsFailure).IsTrue();
        await Assert.That(RunPolicyOptions.ParseFromArgs(["--max-attempts"]).IsFailure).IsTrue();
    }

    [Test]
    public async Task CliRejectsInvalidRunPolicyFlagsBeforeLoadingTasks()
    {
        await Assert.That(await Program.Main(["--max-attempts", "0", "--validate"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--max-duration", "nonsense", "--validate"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--max-estimated-cost-usd", "abc", "--validate"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--timeout-lane", "bogus", "--validate"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--infra-retries", "9", "--validate"])).IsEqualTo(2);
    }

    [Test]
    public async Task AttemptArchive_PreservesIncompleteAttemptOutsideSummaryAndComparisonLayout()
    {
        using var temp = new TempDirectory();
        string resultsRoot = Path.Combine(temp.Root, "results");
        string batchDir = Path.Combine(resultsRoot, "batch");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/partial.txt", "interrupted");
        string attemptRoot = Path.Combine(batchDir, "task-a", "attempt-1");

        var archived = AttemptArchive.ArchiveIncomplete(batchDir, attemptRoot);
        await Assert.That(archived.IsSuccess).IsTrue();
        await Assert.That(Directory.Exists(attemptRoot)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(archived.Value, "partial.txt"))).IsTrue();
        await Assert.That(archived.Value.Contains(Path.Combine(".infrastructure", "incomplete"), StringComparison.Ordinal)).IsTrue();

        var summary = SummaryBuilder.Write(resultsRoot, "batch", repoRoot: EvalTestSupport.RepoRoot());
        await Assert.That(summary.IsSuccess).IsTrue();
        await Assert.That(summary.Value.Attempts).IsEqualTo(0);
    }
}
