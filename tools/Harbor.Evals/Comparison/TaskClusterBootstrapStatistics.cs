using CSharpFunctionalExtensions;
using Harbor.Evals.Planning;

namespace Harbor.Evals.Comparison;

internal sealed record BootstrapOptions(int Resamples, int Seed, double ConfidenceLevel)
{
    public static BootstrapOptions Default { get; } = new(
        ComparisonConstants.DefaultBootstrapResamples,
        ComparisonConstants.DefaultBootstrapSeed,
        ComparisonConstants.DefaultConfidenceLevel);

    public static Result<BootstrapOptions> Create(int resamples, int seed, double confidenceLevel)
    {
        if (resamples <= 0)
            return Result.Failure<BootstrapOptions>("Bootstrap resamples must be positive.");
        if (double.IsNaN(confidenceLevel) || double.IsInfinity(confidenceLevel)
            || confidenceLevel <= 0.0 || confidenceLevel >= 1.0)
            return Result.Failure<BootstrapOptions>("Confidence level must be strictly between 0 and 1.");
        return Result.Success(new BootstrapOptions(resamples, seed, confidenceLevel));
    }
}

internal sealed class TaskClusterBootstrapStatistics : IPairedStatistics
{
    private readonly BootstrapOptions _options;

    public TaskClusterBootstrapStatistics(BootstrapOptions? options = null) =>
        _options = options ?? BootstrapOptions.Default;

    public BootstrapOptions Options => _options;

    public IReadOnlyDictionary<string, ConfidenceInfo> Evaluate(
        IReadOnlyList<PairedObservation> observations,
        IReadOnlyList<MetricComparison> metrics)
    {
        List<List<PairedObservation>> clusters = ReliabilityMetrics.ClusterObservations(observations);
        int taskCount = clusters.Count;
        int pairCount = observations.Count;
        int[][]? samples = taskCount >= 2 ? BuildSamples(taskCount) : null;
        var result = new Dictionary<string, ConfidenceInfo>(StringComparer.Ordinal);
        foreach (MetricComparison metric in metrics)
        {
            if (!IsSupportedMetric(metric.Id) || !metric.Delta.HasValue)
            {
                result[metric.Id] = new ConfidenceInfo();
                continue;
            }

            if (taskCount < 2 || samples is null)
            {
                result[metric.Id] = InsufficientSample(
                    taskCount,
                    pairCount,
                    "Task-cluster bootstrap requires at least 2 task clusters.");
                continue;
            }

            result[metric.Id] = EvaluateSupportedMetric(metric, clusters, samples, taskCount, pairCount);
        }

        return result;
    }

    private static bool IsSupportedMetric(string id) =>
        id == "solved_share"
        || id == "reliable_task_share"
        || id == "macro_solved_share"
        || id == "inconclusive_share"
        || id == "constraint_violation_share"
        || id == "cost_per_solved"
        || id == "cost_usd"
        || id == "cost_per_attempt"
        || id == "output_tokens"
        || id == "non_policy_tool_failures"
        || id == "permission_denies"
        || id == "edit_failure_rate"
        || id == "median_duration_s"
        || id == "mean_duration_s"
        || id == "p90_duration_s"
        || id == "pass_at_k"
        || id == "pass_all_k"
        || id == "task_consistency";

    private int[][] BuildSamples(int taskCount)
    {
        var samples = new int[_options.Resamples][];
        var rng = new DeterministicRng(_options.Seed);
        for (int replicate = 0; replicate < samples.Length; replicate++)
        {
            int[] sample = new int[taskCount];
            for (int index = 0; index < taskCount; index++)
                sample[index] = rng.NextInt(taskCount);
            samples[replicate] = sample;
        }

        return samples;
    }

    private ConfidenceInfo EvaluateSupportedMetric(
        MetricComparison metric,
        IReadOnlyList<List<PairedObservation>> clusters,
        int[][] samples,
        int taskCount,
        int pairCount)
    {
        if (metric.Id == "solved_share")
        {
            return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
            {
                bool inconclusive = baseline ? observation.BaselineInconclusive : observation.TreatmentInconclusive;
                bool solved = baseline ? observation.BaselineSolved : observation.TreatmentSolved;
                double denominator = inconclusive ? 0.0 : 1.0;
                double numerator = !inconclusive && solved ? 1.0 : 0.0;
                return (numerator, denominator);
            });
        }

        if (metric.Id == "inconclusive_share")
        {
            return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
            {
                bool inconclusive = baseline ? observation.BaselineInconclusive : observation.TreatmentInconclusive;
                return (inconclusive ? 1.0 : 0.0, 1.0);
            });
        }

        if (metric.Id == "constraint_violation_share")
        {
            return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
            {
                bool violated = baseline ? observation.BaselineConstraintViolated : observation.TreatmentConstraintViolated;
                return (violated ? 1.0 : 0.0, 1.0);
            });
        }

        if (metric.Id == "reliable_task_share")
        {
            return EvaluateClusterMean(metric, clusters, samples, taskCount, pairCount, (cluster, baseline) =>
            {
                foreach (PairedObservation observation in cluster)
                {
                    bool solved = baseline ? observation.BaselineSolved : observation.TreatmentSolved;
                    if (!solved)
                        return 0.0;
                }

                return 1.0;
            });
        }

        if (metric.Id == "macro_solved_share")
        {
            return EvaluateClusterMean(metric, clusters, samples, taskCount, pairCount, (cluster, baseline) =>
            {
                (int valid, int solved) = ReliabilityMetrics.OutcomeCounts(cluster, baseline);
                return valid == 0 ? (double?)null : (double)solved / valid;
            });
        }

        if (metric.Id == "cost_per_solved" || metric.Id == "cost_usd" || metric.Id == "cost_per_attempt")
        {
            if (!AllCostsPresent(clusters))
                return MissingData(taskCount, pairCount, "Cost is missing for at least one paired attempt.");
            if (metric.Id == "cost_usd")
            {
                return EvaluateSum(metric, clusters, samples, taskCount, pairCount, observation =>
                    (double)observation.TreatmentCostUsd!.Value - (double)observation.BaselineCostUsd!.Value);
            }

            if (metric.Id == "cost_per_attempt")
            {
                return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
                {
                    decimal cost = baseline ? observation.BaselineCostUsd!.Value : observation.TreatmentCostUsd!.Value;
                    return ((double)cost, 1.0);
                });
            }

            return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
            {
                decimal cost = baseline ? observation.BaselineCostUsd!.Value : observation.TreatmentCostUsd!.Value;
                bool solved = baseline ? observation.BaselineSolved : observation.TreatmentSolved;
                return ((double)cost, solved ? 1.0 : 0.0);
            });
        }

        if (metric.Id == "output_tokens")
        {
            if (!AllOutputTokensPresent(clusters))
                return MissingData(taskCount, pairCount, "Output tokens are missing for at least one paired attempt.");
            return EvaluateSum(metric, clusters, samples, taskCount, pairCount, observation =>
                (double)observation.TreatmentOutputTokens!.Value - (double)observation.BaselineOutputTokens!.Value);
        }

        if (metric.Id == "non_policy_tool_failures")
        {
            return EvaluateSum(metric, clusters, samples, taskCount, pairCount, observation =>
                (double)observation.TreatmentNonPolicyErrors - observation.BaselineNonPolicyErrors);
        }

        if (metric.Id == "permission_denies")
        {
            return EvaluateSum(metric, clusters, samples, taskCount, pairCount, observation =>
                (double)observation.TreatmentPermissionDenies - observation.BaselinePermissionDenies);
        }

        if (metric.Id == "edit_failure_rate")
            return EvaluateEditFailureRate(metric, clusters, samples, taskCount, pairCount);

        if (metric.Id == "median_duration_s" || metric.Id == "p90_duration_s")
        {
            if (!AllDurationsPresent(clusters))
                return MissingData(taskCount, pairCount, "Duration is missing for at least one paired attempt.");
            double percentile = metric.Id == "median_duration_s" ? 50.0 : 90.0;
            return EvaluateDurationPercentile(metric, clusters, samples, taskCount, pairCount, percentile);
        }

        if (metric.Id == "mean_duration_s")
        {
            if (!AllDurationsPresent(clusters))
                return MissingData(taskCount, pairCount, "Duration is missing for at least one paired attempt.");
            return EvaluateSum(metric, clusters, samples, taskCount, pairCount, observation =>
                observation.TreatmentDurationS!.Value - observation.BaselineDurationS!.Value);
        }

        if (metric.Id == "pass_at_k" || metric.Id == "pass_all_k" || metric.Id == "task_consistency")
        {
            int k = MaxClusterCount(clusters);
            if (metric.Id == "pass_at_k")
            {
                return EvaluateClusterMean(metric, clusters, samples, taskCount, pairCount,
                    (cluster, baseline) => ReliabilityMetrics.TaskPassAtK(cluster, baseline, k));
            }

            if (metric.Id == "pass_all_k")
            {
                return EvaluateClusterMean(metric, clusters, samples, taskCount, pairCount,
                    (cluster, baseline) => ReliabilityMetrics.TaskPassAllK(cluster, baseline));
            }

            return EvaluateClusterMean(metric, clusters, samples, taskCount, pairCount,
                (cluster, baseline) => ReliabilityMetrics.TaskConsistency(cluster, baseline));
        }

        return new ConfidenceInfo();
    }

    private ConfidenceInfo EvaluateEditFailureRate(
        MetricComparison metric,
        IReadOnlyList<List<PairedObservation>> clusters,
        int[][] samples,
        int taskCount,
        int pairCount)
    {
        bool useCounts = false;
        bool allRates = true;
        foreach (List<PairedObservation> cluster in clusters)
        {
            foreach (PairedObservation observation in cluster)
            {
                if (observation.BaselineEditAttempts > 0 || observation.TreatmentEditAttempts > 0
                    || observation.BaselineEditFailures > 0 || observation.TreatmentEditFailures > 0)
                    useCounts = true;
                if (!observation.BaselineEditFailureRate.HasValue || !observation.TreatmentEditFailureRate.HasValue)
                    allRates = false;
            }
        }

        if (useCounts)
        {
            return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
            {
                int attempts = baseline ? observation.BaselineEditAttempts : observation.TreatmentEditAttempts;
                int failures = baseline ? observation.BaselineEditFailures : observation.TreatmentEditFailures;
                return ((double)failures, (double)attempts);
            });
        }

        if (!allRates)
            return MissingData(taskCount, pairCount, "Edit failure rates are missing for at least one paired attempt.");
        return EvaluateRatio(metric, clusters, samples, taskCount, pairCount, (observation, baseline) =>
        {
            double rate = baseline
                ? observation.BaselineEditFailureRate!.Value
                : observation.TreatmentEditFailureRate!.Value;
            return (rate, 1.0);
        });
    }

    private delegate (double Numerator, double Denominator) RatioSelector(PairedObservation observation, bool baseline);

    private ConfidenceInfo EvaluateRatio(
        MetricComparison metric,
        IReadOnlyList<List<PairedObservation>> clusters,
        int[][] samples,
        int taskCount,
        int pairCount,
        RatioSelector selector)
    {
        double[] replicates = new double[samples.Length];
        int validCount = 0;
        foreach (int[] sample in samples)
        {
            double numeratorBaseline = 0.0;
            double denominatorBaseline = 0.0;
            double numeratorTreatment = 0.0;
            double denominatorTreatment = 0.0;
            foreach (int clusterIndex in sample)
            {
                foreach (PairedObservation observation in clusters[clusterIndex])
                {
                    (double bNum, double bDen) = selector(observation, true);
                    (double tNum, double tDen) = selector(observation, false);
                    numeratorBaseline += bNum;
                    denominatorBaseline += bDen;
                    numeratorTreatment += tNum;
                    denominatorTreatment += tDen;
                }
            }

            if (denominatorBaseline <= 0.0 || denominatorTreatment <= 0.0)
                continue;
            double delta = numeratorTreatment / denominatorTreatment - numeratorBaseline / denominatorBaseline;
            if (double.IsFinite(delta))
                replicates[validCount++] = delta;
        }

        return BuildConfidence(metric, replicates, validCount, taskCount, pairCount);
    }

    private delegate double DeltaSelector(PairedObservation observation);

    private ConfidenceInfo EvaluateSum(
        MetricComparison metric,
        IReadOnlyList<List<PairedObservation>> clusters,
        int[][] samples,
        int taskCount,
        int pairCount,
        DeltaSelector selector)
    {
        double[] replicates = new double[samples.Length];
        int validCount = 0;
        foreach (int[] sample in samples)
        {
            double delta = 0.0;
            foreach (int clusterIndex in sample)
            {
                foreach (PairedObservation observation in clusters[clusterIndex])
                    delta += selector(observation);
            }

            if (double.IsFinite(delta))
                replicates[validCount++] = delta;
        }

        return BuildConfidence(metric, replicates, validCount, taskCount, pairCount);
    }

    private delegate double? ClusterValueSelector(IReadOnlyList<PairedObservation> cluster, bool baseline);

    private ConfidenceInfo EvaluateClusterMean(
        MetricComparison metric,
        IReadOnlyList<List<PairedObservation>> clusters,
        int[][] samples,
        int taskCount,
        int pairCount,
        ClusterValueSelector selector)
    {
        var baselineValues = new double?[clusters.Count];
        var treatmentValues = new double?[clusters.Count];
        for (int index = 0; index < clusters.Count; index++)
        {
            baselineValues[index] = selector(clusters[index], true);
            treatmentValues[index] = selector(clusters[index], false);
        }

        double[] replicates = new double[samples.Length];
        int validCount = 0;
        foreach (int[] sample in samples)
        {
            double sumBaseline = 0.0;
            double sumTreatment = 0.0;
            int countBaseline = 0;
            int countTreatment = 0;
            foreach (int clusterIndex in sample)
            {
                if (baselineValues[clusterIndex].HasValue)
                {
                    sumBaseline += baselineValues[clusterIndex]!.Value;
                    countBaseline++;
                }

                if (treatmentValues[clusterIndex].HasValue)
                {
                    sumTreatment += treatmentValues[clusterIndex]!.Value;
                    countTreatment++;
                }
            }

            if (countBaseline == 0 || countTreatment == 0)
                continue;
            double delta = sumTreatment / countTreatment - sumBaseline / countBaseline;
            if (double.IsFinite(delta))
                replicates[validCount++] = delta;
        }

        return BuildConfidence(metric, replicates, validCount, taskCount, pairCount);
    }

    private ConfidenceInfo EvaluateDurationPercentile(
        MetricComparison metric,
        IReadOnlyList<List<PairedObservation>> clusters,
        int[][] samples,
        int taskCount,
        int pairCount,
        double percentile)
    {
        double[] replicates = new double[samples.Length];
        int validCount = 0;
        var baselineValues = new List<double>();
        var treatmentValues = new List<double>();
        foreach (int[] sample in samples)
        {
            baselineValues.Clear();
            treatmentValues.Clear();
            foreach (int clusterIndex in sample)
            {
                foreach (PairedObservation observation in clusters[clusterIndex])
                {
                    baselineValues.Add(observation.BaselineDurationS!.Value);
                    treatmentValues.Add(observation.TreatmentDurationS!.Value);
                }
            }

            if (baselineValues.Count == 0 || treatmentValues.Count == 0)
                continue;
            baselineValues.Sort();
            treatmentValues.Sort();
            double baselineValue = NearestRank(baselineValues, percentile);
            double treatmentValue = NearestRank(treatmentValues, percentile);
            double delta = treatmentValue - baselineValue;
            if (double.IsFinite(delta))
                replicates[validCount++] = delta;
        }

        return BuildConfidence(metric, replicates, validCount, taskCount, pairCount);
    }

    private ConfidenceInfo BuildConfidence(
        MetricComparison metric,
        double[] replicates,
        int validCount,
        int taskCount,
        int pairCount)
    {
        if (validCount == 0)
        {
            return InsufficientSample(
                taskCount,
                pairCount,
                "No bootstrap resample produced a defined delta.");
        }

        Array.Sort(replicates, 0, validCount);
        double min = replicates[0];
        double max = replicates[validCount - 1];
        double pointDelta = metric.Delta!.Value;
        string? skipped = validCount < _options.Resamples
            ? $"{_options.Resamples - validCount} resample(s) had an undefined delta and were skipped."
            : null;
        double scale = Math.Max(1.0, Math.Max(Math.Abs(min), Math.Abs(max)));
        if (max - min <= 1e-12 * scale)
        {
            string note = Math.Abs(pointDelta) <= 1e-12
                ? "All paired deltas are tied at zero; the bootstrap interval is degenerate."
                : "All resampled deltas equal the point estimate; the bootstrap interval is degenerate.";
            if (skipped is not null)
                note = note + " " + skipped;
            return new ConfidenceInfo
            {
                Status = ComparisonConstants.ConfidenceZeroVariance,
                Method = ComparisonConstants.ConfidenceMethodTaskClusterBootstrap,
                Level = _options.ConfidenceLevel,
                Low = pointDelta,
                High = pointDelta,
                Resamples = _options.Resamples,
                ValidResamples = validCount,
                Seed = _options.Seed,
                Tasks = taskCount,
                Pairs = pairCount,
                Note = note,
            };
        }

        double tail = (1.0 - _options.ConfidenceLevel) / 2.0;
        double low = PercentileSorted(replicates, validCount, tail);
        double high = PercentileSorted(replicates, validCount, 1.0 - tail);
        return new ConfidenceInfo
        {
            Status = ComparisonConstants.ConfidenceBootstrapCi,
            Method = ComparisonConstants.ConfidenceMethodTaskClusterBootstrap,
            Level = _options.ConfidenceLevel,
            Low = low,
            High = high,
            Resamples = _options.Resamples,
            ValidResamples = validCount,
            Seed = _options.Seed,
            Tasks = taskCount,
            Pairs = pairCount,
            Note = skipped,
        };
    }

    private ConfidenceInfo InsufficientSample(int taskCount, int pairCount, string note) => new()
    {
        Status = ComparisonConstants.ConfidenceInsufficientSample,
        Method = ComparisonConstants.ConfidenceMethodTaskClusterBootstrap,
        Level = _options.ConfidenceLevel,
        Low = null,
        High = null,
        Resamples = _options.Resamples,
        ValidResamples = 0,
        Seed = _options.Seed,
        Tasks = taskCount,
        Pairs = pairCount,
        Note = note,
    };

    private ConfidenceInfo MissingData(int taskCount, int pairCount, string note) => new()
    {
        Status = ComparisonConstants.ConfidenceMissingData,
        Method = ComparisonConstants.ConfidenceMethodTaskClusterBootstrap,
        Level = _options.ConfidenceLevel,
        Low = null,
        High = null,
        Resamples = _options.Resamples,
        ValidResamples = null,
        Seed = _options.Seed,
        Tasks = taskCount,
        Pairs = pairCount,
        Note = note,
    };

    private static bool AllCostsPresent(IReadOnlyList<List<PairedObservation>> clusters)
    {
        foreach (List<PairedObservation> cluster in clusters)
        {
            foreach (PairedObservation observation in cluster)
            {
                if (!observation.BaselineCostUsd.HasValue || !observation.TreatmentCostUsd.HasValue)
                    return false;
            }
        }

        return true;
    }

    private static bool AllOutputTokensPresent(IReadOnlyList<List<PairedObservation>> clusters)
    {
        foreach (List<PairedObservation> cluster in clusters)
        {
            foreach (PairedObservation observation in cluster)
            {
                if (!observation.BaselineOutputTokens.HasValue || !observation.TreatmentOutputTokens.HasValue)
                    return false;
            }
        }

        return true;
    }

    private static bool AllDurationsPresent(IReadOnlyList<List<PairedObservation>> clusters)
    {
        foreach (List<PairedObservation> cluster in clusters)
        {
            foreach (PairedObservation observation in cluster)
            {
                if (!observation.BaselineDurationS.HasValue || !observation.TreatmentDurationS.HasValue)
                    return false;
            }
        }

        return true;
    }

    private static int MaxClusterCount(IReadOnlyList<List<PairedObservation>> clusters)
    {
        int max = 0;
        foreach (List<PairedObservation> cluster in clusters)
            max = Math.Max(max, cluster.Count);
        return max;
    }

    private static double NearestRank(IReadOnlyList<double> sorted, double percentile)
    {
        int rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Count);
        int index = Math.Clamp(rank - 1, 0, sorted.Count - 1);
        return sorted[index];
    }

    private static double PercentileSorted(double[] sorted, int count, double probability)
    {
        if (count <= 0)
            return double.NaN;
        if (count == 1)
            return sorted[0];
        double clamped = Math.Clamp(probability, 0.0, 1.0);
        double position = clamped * (count - 1);
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper)
            return sorted[lower];
        double weight = position - lower;
        return sorted[lower] * (1.0 - weight) + sorted[upper] * weight;
    }
}
