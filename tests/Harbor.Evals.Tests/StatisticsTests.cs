using CSharpFunctionalExtensions;
using Harbor.Evals.Comparison;

namespace Harbor.Evals.Tests;

public class StatisticsTests
{
    private static PairedObservation Obs(
        string task,
        int attempt,
        bool baselineSolved,
        bool treatmentSolved,
        decimal? baselineCost = 0.01m,
        decimal? treatmentCost = 0.01m,
        long? baselineTokens = 100,
        long? treatmentTokens = 100,
        int baselineNonPolicy = 0,
        int treatmentNonPolicy = 0,
        int baselineDenies = 0,
        int treatmentDenies = 0,
        double? baselineEditRate = null,
        double? treatmentEditRate = null,
        double? baselineDuration = 1.0,
        double? treatmentDuration = 1.0,
        bool baselineInconclusive = false,
        bool treatmentInconclusive = false) =>
        new(
            task,
            $"{task}:attempt-{attempt}",
            attempt,
            baselineSolved,
            treatmentSolved,
            baselineInconclusive,
            treatmentInconclusive,
            baselineCost,
            treatmentCost,
            baselineTokens,
            treatmentTokens,
            baselineNonPolicy,
            treatmentNonPolicy,
            baselineDenies,
            treatmentDenies,
            baselineEditRate,
            treatmentEditRate,
            baselineDuration,
            treatmentDuration);

    private static List<MetricComparison> Metrics(params (string Id, double? Delta)[] values) =>
        values.Select(value => new MetricComparison
        {
            Id = value.Id,
            Label = value.Id,
            Delta = value.Delta,
        }).ToList();

    private static List<PairedObservation> MixedObservations()
    {
        return
        [
            Obs("task-a", 1, false, true, baselineCost: 0.02m, treatmentCost: 0.01m,
                baselineTokens: 100, treatmentTokens: 60, baselineDenies: 1, treatmentDenies: 0,
                baselineDuration: 2.0, treatmentDuration: 1.5),
            Obs("task-a", 2, false, true, baselineCost: 0.02m, treatmentCost: 0.01m,
                baselineTokens: 100, treatmentTokens: 60, baselineDenies: 1, treatmentDenies: 0,
                baselineDuration: 2.0, treatmentDuration: 1.5),
            Obs("task-b", 1, true, true, baselineCost: 0.01m, treatmentCost: 0.015m,
                baselineTokens: 50, treatmentTokens: 70, baselineDuration: 1.0, treatmentDuration: 1.8),
            Obs("task-b", 2, false, false, baselineCost: 0.02m, treatmentCost: 0.02m,
                baselineTokens: 80, treatmentTokens: 80, baselineDuration: 3.0, treatmentDuration: 2.5),
            Obs("task-c", 1, true, false, baselineCost: 0.01m, treatmentCost: 0.02m,
                baselineTokens: 40, treatmentTokens: 90, baselineDuration: 1.0, treatmentDuration: 2.7),
            Obs("task-c", 2, true, true, baselineCost: 0.01m, treatmentCost: 0.01m,
                baselineTokens: 40, treatmentTokens: 40, baselineDuration: 1.0, treatmentDuration: 1.0),
            Obs("task-d", 1, false, false, baselineCost: 0.03m, treatmentCost: 0.02m,
                baselineTokens: 90, treatmentTokens: 60, baselineDuration: 4.0, treatmentDuration: 3.0),
            Obs("task-d", 2, true, true, baselineCost: 0.01m, treatmentCost: 0.01m,
                baselineTokens: 40, treatmentTokens: 40, baselineDuration: 1.0, treatmentDuration: 1.0),
        ];
    }

    [Test]
    public async Task Bootstrap_IsDeterministicOrderIndependentAndReproducible()
    {
        var options = new BootstrapOptions(300, 12345, 0.95);
        var statistics = new TaskClusterBootstrapStatistics(options);
        List<PairedObservation> observations = MixedObservations();
        List<MetricComparison> metrics = Metrics(
            ("solved_share", 0.125),
            ("output_tokens", -40.0),
            ("median_duration_s", 0.5),
            ("permission_denies", -1.0));

        IReadOnlyDictionary<string, ConfidenceInfo> first = statistics.Evaluate(observations, metrics);
        IReadOnlyDictionary<string, ConfidenceInfo> second = statistics.Evaluate(observations, metrics);
        IReadOnlyDictionary<string, ConfidenceInfo> reversed = statistics.Evaluate(observations.AsEnumerable().Reverse().ToList(), metrics);

        foreach (string metricId in new[] { "solved_share", "output_tokens", "median_duration_s", "permission_denies" })
        {
            ConfidenceInfo info = first[metricId];
            await Assert.That(info.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
            await Assert.That(info.Method).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
            await Assert.That(info.Level ?? -1).IsEqualTo(0.95);
            await Assert.That(info.Resamples).IsEqualTo(300);
            await Assert.That(info.ValidResamples).IsEqualTo(300);
            await Assert.That(info.Seed).IsEqualTo(12345);
            await Assert.That(info.Tasks).IsEqualTo(4);
            await Assert.That(info.Pairs).IsEqualTo(8);
            await Assert.That(info.Low.HasValue && info.High.HasValue).IsTrue();
            await Assert.That((info.Low ?? double.NaN) <= (info.High ?? double.NaN)).IsTrue();
            await Assert.That(double.IsFinite(info.Low ?? double.NaN) && double.IsFinite(info.High ?? double.NaN)).IsTrue();

            ConfidenceInfo repeated = second[metricId];
            await Assert.That(repeated.Status).IsEqualTo(info.Status);
            await Assert.That(repeated.Low).IsEqualTo(info.Low);
            await Assert.That(repeated.High).IsEqualTo(info.High);
            await Assert.That(repeated.Note).IsEqualTo(info.Note);

            ConfidenceInfo reordered = reversed[metricId];
            await Assert.That(reordered.Status).IsEqualTo(info.Status);
            await Assert.That(reordered.Low).IsEqualTo(info.Low);
            await Assert.That(reordered.High).IsEqualTo(info.High);
            await Assert.That(reordered.Note).IsEqualTo(info.Note);
        }
    }

    [Test]
    public async Task Bootstrap_ConfidenceLevelsProduceNestedIntervals()
    {
        List<PairedObservation> observations =
        [
            Obs("task-a", 1, false, true),
            Obs("task-b", 1, true, false),
            Obs("task-c", 1, false, false),
        ];
        List<MetricComparison> metrics = Metrics(("solved_share", 0.0));
        var wide = new TaskClusterBootstrapStatistics(new BootstrapOptions(2000, 42, 0.95));
        var tighter = new TaskClusterBootstrapStatistics(new BootstrapOptions(2000, 42, 0.80));

        ConfidenceInfo wideInfo = wide.Evaluate(observations, metrics)["solved_share"];
        ConfidenceInfo tighterInfo = tighter.Evaluate(observations, metrics)["solved_share"];

        await Assert.That(wideInfo.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(tighterInfo.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(wideInfo.Level ?? -1).IsEqualTo(0.95);
        await Assert.That(tighterInfo.Level ?? -1).IsEqualTo(0.80);
        await Assert.That((wideInfo.Low ?? -2) <= 0.0 && (wideInfo.High ?? 2) >= 0.0).IsTrue();
        await Assert.That((tighterInfo.Low ?? -2) >= (wideInfo.Low ?? -2)).IsTrue();
        await Assert.That((tighterInfo.High ?? 2) <= (wideInfo.High ?? 2)).IsTrue();
        await Assert.That((tighterInfo.High ?? 2) - (tighterInfo.Low ?? -2) < (wideInfo.High ?? 2) - (wideInfo.Low ?? -2)).IsTrue();
        await Assert.That((wideInfo.Low ?? -2) >= -1.0 && (wideInfo.High ?? 2) <= 1.0).IsTrue();
    }

    [Test]
    public async Task BootstrapOptions_ValidateAndExposeDefaults()
    {
        await Assert.That(BootstrapOptions.Default.Resamples).IsEqualTo(2000);
        await Assert.That(BootstrapOptions.Default.Seed).IsEqualTo(12001);
        await Assert.That(BootstrapOptions.Default.ConfidenceLevel).IsEqualTo(0.95);

        Result<BootstrapOptions> invalidResamples = BootstrapOptions.Create(0, 1, 0.95);
        await Assert.That(invalidResamples.IsFailure).IsTrue();
        await Assert.That(invalidResamples.Error.Contains("resamples", StringComparison.OrdinalIgnoreCase)).IsTrue();

        Result<BootstrapOptions> invalidLow = BootstrapOptions.Create(10, 1, 0.0);
        await Assert.That(invalidLow.IsFailure).IsTrue();
        Result<BootstrapOptions> invalidHigh = BootstrapOptions.Create(10, 1, 1.0);
        await Assert.That(invalidHigh.IsFailure).IsTrue();
        Result<BootstrapOptions> invalidNan = BootstrapOptions.Create(10, 1, double.NaN);
        await Assert.That(invalidNan.IsFailure).IsTrue();

        Result<BootstrapOptions> valid = BootstrapOptions.Create(250, -7, 0.9);
        await Assert.That(valid.IsSuccess).IsTrue();
        await Assert.That(valid.Value.Resamples).IsEqualTo(250);
        await Assert.That(valid.Value.Seed).IsEqualTo(-7);
        await Assert.That(valid.Value.ConfidenceLevel).IsEqualTo(0.9);
        await Assert.That(new TaskClusterBootstrapStatistics().Options.Seed).IsEqualTo(12001);
    }

    [Test]
    public async Task Bootstrap_DegenerateSamplesAreReportedHonestly()
    {
        var options = new BootstrapOptions(200, 7, 0.95);
        var statistics = new TaskClusterBootstrapStatistics(options);

        List<PairedObservation> oneTask =
        [
            Obs("task-a", 1, false, true),
            Obs("task-a", 2, true, false),
            Obs("task-a", 3, false, false),
        ];
        ConfidenceInfo insufficient = statistics.Evaluate(oneTask, Metrics(("solved_share", 0.333)))["solved_share"];
        await Assert.That(insufficient.Status).IsEqualTo(ComparisonConstants.ConfidenceInsufficientSample);
        await Assert.That(insufficient.Method).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
        await Assert.That(insufficient.Low.HasValue || insufficient.High.HasValue).IsFalse();
        await Assert.That(insufficient.Tasks).IsEqualTo(1);
        await Assert.That(insufficient.Pairs).IsEqualTo(3);
        await Assert.That(insufficient.Resamples).IsEqualTo(200);
        await Assert.That(insufficient.Seed).IsEqualTo(7);
        await Assert.That(insufficient.Level ?? -1).IsEqualTo(0.95);
        await Assert.That(insufficient.Note?.Contains("at least 2", StringComparison.Ordinal) ?? false).IsTrue();

        List<PairedObservation> tied =
        [
            Obs("task-a", 1, false, false),
            Obs("task-b", 1, false, false),
            Obs("task-c", 1, false, false),
        ];
        ConfidenceInfo zeroVariance = statistics.Evaluate(tied, Metrics(("solved_share", 0.0)))["solved_share"];
        await Assert.That(zeroVariance.Status).IsEqualTo(ComparisonConstants.ConfidenceZeroVariance);
        await Assert.That(zeroVariance.Low ?? -1).IsEqualTo(0.0);
        await Assert.That(zeroVariance.High ?? -1).IsEqualTo(0.0);
        await Assert.That(zeroVariance.ValidResamples).IsEqualTo(200);
        await Assert.That(zeroVariance.Note?.Contains("tied at zero", StringComparison.Ordinal) ?? false).IsTrue();

        List<PairedObservation> constantDelta =
        [
            Obs("task-a", 1, false, true),
            Obs("task-b", 1, false, true),
            Obs("task-c", 1, false, true),
        ];
        ConfidenceInfo constantVariance = statistics.Evaluate(constantDelta, Metrics(("solved_share", 1.0)))["solved_share"];
        await Assert.That(constantVariance.Status).IsEqualTo(ComparisonConstants.ConfidenceZeroVariance);
        await Assert.That(constantVariance.Low ?? -1).IsEqualTo(1.0);
        await Assert.That(constantVariance.High ?? -1).IsEqualTo(1.0);
        await Assert.That(constantVariance.Note?.Contains("equal the point estimate", StringComparison.Ordinal) ?? false).IsTrue();

        List<PairedObservation> missingTokens =
        [
            Obs("task-a", 1, true, true, treatmentTokens: null),
            Obs("task-b", 1, true, true),
        ];
        IReadOnlyDictionary<string, ConfidenceInfo> missing = statistics.Evaluate(
            missingTokens,
            Metrics(("output_tokens", -10.0), ("llm_calls", 3.0), ("solved_share", (double?)null)));
        await Assert.That(missing["output_tokens"].Status).IsEqualTo(ComparisonConstants.ConfidenceMissingData);
        await Assert.That(missing["output_tokens"].Method).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
        await Assert.That(missing["output_tokens"].Low.HasValue || missing["output_tokens"].High.HasValue).IsFalse();
        await Assert.That(missing["output_tokens"].Note?.Contains("Output tokens are missing", StringComparison.Ordinal) ?? false).IsTrue();
        await Assert.That(missing["llm_calls"].Status).IsEqualTo(ComparisonConstants.ConfidenceNotComputed);
        await Assert.That(missing["llm_calls"].Method).IsEqualTo(ComparisonConstants.ConfidenceMethodNone);
        await Assert.That(missing["solved_share"].Status).IsEqualTo(ComparisonConstants.ConfidenceNotComputed);

        ConfidenceInfo empty = statistics.Evaluate([], Metrics(("solved_share", 0.5)))["solved_share"];
        await Assert.That(empty.Status).IsEqualTo(ComparisonConstants.ConfidenceInsufficientSample);
        await Assert.That(empty.Tasks).IsEqualTo(0);
        await Assert.That(empty.Pairs).IsEqualTo(0);
    }

    [Test]
    public async Task Bootstrap_ResamplesTaskClustersNotIndividualAttempts()
    {
        var observations = new List<PairedObservation>();
        for (int attempt = 1; attempt <= 5; attempt++)
            observations.Add(Obs("task-a", attempt, false, true));
        for (int attempt = 1; attempt <= 5; attempt++)
            observations.Add(Obs("task-b", attempt, false, false));

        var statistics = new TaskClusterBootstrapStatistics(new BootstrapOptions(2000, 42, 0.95));
        ConfidenceInfo info = statistics.Evaluate(observations, Metrics(("solved_share", 0.5)))["solved_share"];

        await Assert.That(info.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(info.Tasks).IsEqualTo(2);
        await Assert.That(info.Pairs).IsEqualTo(10);
        await Assert.That(info.Low ?? -1).IsEqualTo(0.0);
        await Assert.That(info.High ?? -1).IsEqualTo(1.0);
        await Assert.That((info.High ?? 0) - (info.Low ?? 0)).IsEqualTo(1.0);
    }

    [Test]
    public async Task Bootstrap_ResamplesImbalancedTaskClustersByTask()
    {
        var observations = new List<PairedObservation>();
        for (int attempt = 1; attempt <= 4; attempt++)
            observations.Add(Obs("large-task", attempt, false, true));
        for (int attempt = 1; attempt <= 4; attempt++)
            observations.Add(Obs("large-task-b", attempt, false, true));
        observations.Add(Obs("small-task", 1, false, false));

        var statistics = new TaskClusterBootstrapStatistics(new BootstrapOptions(2000, 11, 0.95));
        ConfidenceInfo info = statistics.Evaluate(observations, Metrics(("solved_share", 8.0 / 9.0)))["solved_share"];

        await Assert.That(info.Tasks).IsEqualTo(3);
        await Assert.That(info.Pairs).IsEqualTo(9);
        await Assert.That(info.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That((info.Low ?? 1) <= 0.0).IsTrue();
        await Assert.That((info.High ?? 0) >= 8.0 / 9.0).IsTrue();
    }

    [Test]
    public async Task ReliabilityMetrics_ComputePassAtKPassAllKAndConsistency()
    {
        var observations = new List<PairedObservation>();
        for (int attempt = 1; attempt <= 3; attempt++)
            observations.Add(Obs("task-a", attempt, true, true));
        observations.Add(Obs("task-b", 1, true, true));
        observations.Add(Obs("task-b", 2, false, true));
        observations.Add(Obs("task-b", 3, true, true));
        observations.Add(Obs("task-c", 1, false, false));
        observations.Add(Obs("task-c", 2, false, false));
        observations.Add(Obs("task-c", 3, true, false));
        observations.Add(Obs("task-d", 1, false, false));
        observations.Add(Obs("task-d", 2, false, false));
        observations.Add(Obs("task-d", 3, false, false));

        ReliabilityReport report = ReliabilityMetrics.Compute(observations);

        await Assert.That(report.K).IsEqualTo(3);
        await Assert.That(report.TaskCount).IsEqualTo(4);
        await Assert.That(report.Baseline.ValidTaskCount).IsEqualTo(4);
        await Assert.That(report.Baseline.PassAtK ?? -1).IsEqualTo(0.75);
        await Assert.That(report.Baseline.PassAllK ?? -1).IsEqualTo(0.25);
        await Assert.That(report.Baseline.TaskConsistency ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Baseline.MixedOutcomeTasks).IsEqualTo(2);
        await Assert.That(report.Treatment.PassAtK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Treatment.PassAllK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Treatment.TaskConsistency ?? -1).IsEqualTo(1.0);
        await Assert.That(report.Treatment.MixedOutcomeTasks).IsEqualTo(0);
        await Assert.That(report.Delta.PassAtK ?? -1).IsEqualTo(-0.25);
        await Assert.That(report.Delta.PassAllK ?? -1).IsEqualTo(0.25);
        await Assert.That(report.Delta.TaskConsistency ?? -1).IsEqualTo(0.5);

        var statistics = new TaskClusterBootstrapStatistics(new BootstrapOptions(300, 19, 0.95));
        IReadOnlyDictionary<string, ConfidenceInfo> confidence = statistics.Evaluate(
            observations,
            Metrics(("pass_at_k", -0.25), ("pass_all_k", 0.25), ("task_consistency", 0.5)));
        await Assert.That(confidence["pass_at_k"].Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(confidence["pass_at_k"].Tasks).IsEqualTo(4);
        await Assert.That(confidence["pass_all_k"].Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(confidence["task_consistency"].Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
    }

    [Test]
    public async Task ReliabilityMetrics_ExcludeInconclusiveAttemptsFromValidCounts()
    {
        List<PairedObservation> observations =
        [
            Obs("task-a", 1, true, false, treatmentInconclusive: true),
            Obs("task-a", 2, true, false, baselineInconclusive: true),
            Obs("task-b", 1, false, true, treatmentInconclusive: true),
            Obs("task-b", 2, false, true, baselineInconclusive: true),
        ];

        ReliabilityReport report = ReliabilityMetrics.Compute(observations);

        await Assert.That(report.K).IsEqualTo(2);
        await Assert.That(report.TaskCount).IsEqualTo(2);
        await Assert.That(report.Baseline.ValidTaskCount).IsEqualTo(2);
        await Assert.That(report.Baseline.PassAtK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Baseline.PassAllK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Baseline.TaskConsistency ?? -1).IsEqualTo(1.0);
        await Assert.That(report.Baseline.MixedOutcomeTasks).IsEqualTo(0);
        await Assert.That(report.Treatment.ValidTaskCount).IsEqualTo(2);
        await Assert.That(report.Treatment.PassAtK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Treatment.PassAllK ?? -1).IsEqualTo(0.5);
    }

    [Test]
    public async Task Bootstrap_EditFailureRateUsesEditAttemptCountsWhenPresent()
    {
        // Attempt-weighted ratios both move by 0.5 per task; pair-rate values are deliberately different
        // to prove the bootstrap consumes the aggregate edit attempt/failure counts.
        var observations = new List<PairedObservation>
        {
            new("task-a", "task-a:attempt-1", 1, true, true, false, false,
                0.01m, 0.01m, 100, 100, 0, 0, 0, 0, 0.9, 0.1, 1.0, 1.0)
            {
                BaselineEditAttempts = 2,
                BaselineEditFailures = 0,
                TreatmentEditAttempts = 2,
                TreatmentEditFailures = 1,
            },
            new("task-b", "task-b:attempt-1", 1, true, true, false, false,
                0.01m, 0.01m, 100, 100, 0, 0, 0, 0, 0.9, 0.1, 1.0, 1.0)
            {
                BaselineEditAttempts = 8,
                BaselineEditFailures = 2,
                TreatmentEditAttempts = 8,
                TreatmentEditFailures = 6,
            },
        };
        var statistics = new TaskClusterBootstrapStatistics(new BootstrapOptions(100, 5, 0.95));
        ConfidenceInfo info = statistics.Evaluate(observations, Metrics(("edit_failure_rate", 0.5)))["edit_failure_rate"];
        await Assert.That(info.Status).IsEqualTo(ComparisonConstants.ConfidenceZeroVariance);
        await Assert.That(info.Low ?? -1).IsEqualTo(0.5);
        await Assert.That(info.High ?? -1).IsEqualTo(0.5);

        var ratesOnly = new List<PairedObservation>
        {
            Obs("task-a", 1, true, true, baselineEditRate: 0.5, treatmentEditRate: 0.25),
            Obs("task-b", 1, true, true, baselineEditRate: 0.5, treatmentEditRate: 0.25),
        };
        ConfidenceInfo fallback = statistics.Evaluate(ratesOnly, Metrics(("edit_failure_rate", -0.25)))["edit_failure_rate"];
        await Assert.That(fallback.Status).IsEqualTo(ComparisonConstants.ConfidenceZeroVariance);
        await Assert.That(fallback.High ?? 0).IsEqualTo(-0.25);
    }
}
