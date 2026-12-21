namespace Harbor.Evals.Comparison;

internal static class ReliabilityMetrics
{
    public static ReliabilityReport Compute(IReadOnlyList<PairedObservation> observations)
    {
        List<List<PairedObservation>> clusters = ClusterObservations(observations);
        int k = MaxClusterAttempts(clusters);
        ReliabilityArmMetrics baseline = ComputeArm(clusters, k, baseline: true);
        ReliabilityArmMetrics treatment = ComputeArm(clusters, k, baseline: false);
        return new ReliabilityReport
        {
            K = k,
            TaskCount = clusters.Count,
            Baseline = baseline,
            Treatment = treatment,
            Delta = new ReliabilityDeltaMetrics
            {
                PassAtK = Delta(baseline.PassAtK, treatment.PassAtK),
                PassAllK = Delta(baseline.PassAllK, treatment.PassAllK),
                TaskConsistency = Delta(baseline.TaskConsistency, treatment.TaskConsistency),
            },
        };
    }

    public static List<List<PairedObservation>> ClusterObservations(IReadOnlyList<PairedObservation> observations)
    {
        List<PairedObservation> ordered = observations
            .OrderBy(observation => observation.Task, StringComparer.Ordinal)
            .ThenBy(observation => observation.Attempt)
            .ThenBy(observation => observation.PairId, StringComparer.Ordinal)
            .ToList();
        return ordered
            .GroupBy(observation => observation.Task, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group
                .OrderBy(observation => observation.Attempt)
                .ThenBy(observation => observation.PairId, StringComparer.Ordinal)
                .ToList())
            .ToList();
    }

    public static double? TaskPassAtK(IReadOnlyList<PairedObservation> cluster, bool baseline, int k)
    {
        (int valid, int solved) = OutcomeCounts(cluster, baseline);
        return valid == 0 ? (double?)null : PassAtK(valid, solved, k);
    }

    public static double? TaskPassAllK(IReadOnlyList<PairedObservation> cluster, bool baseline)
    {
        (int valid, int solved) = OutcomeCounts(cluster, baseline);
        return valid == 0 ? (double?)null : solved == valid ? 1.0 : 0.0;
    }

    public static double? TaskConsistency(IReadOnlyList<PairedObservation> cluster, bool baseline)
    {
        (int valid, int solved) = OutcomeCounts(cluster, baseline);
        return valid == 0 ? (double?)null : solved == 0 || solved == valid ? 1.0 : 0.0;
    }

    public static (int Valid, int Solved) OutcomeCounts(IReadOnlyList<PairedObservation> cluster, bool baseline)
    {
        int valid = 0;
        int solved = 0;
        foreach (PairedObservation observation in cluster)
        {
            bool inconclusive = baseline ? observation.BaselineInconclusive : observation.TreatmentInconclusive;
            if (inconclusive)
                continue;
            valid++;
            if (baseline ? observation.BaselineSolved : observation.TreatmentSolved)
                solved++;
        }

        return (valid, solved);
    }

    public static double PassAtK(int n, int c, int k)
    {
        int effectiveK = Math.Min(k, n);
        if (effectiveK <= 0 || c <= 0)
            return 0.0;
        if (n - c < effectiveK)
            return 1.0;
        double ratio = 1.0;
        for (int i = 0; i < effectiveK; i++)
            ratio *= (double)(n - c - i) / (n - i);
        return 1.0 - ratio;
    }

    private static ReliabilityArmMetrics ComputeArm(
        IReadOnlyList<List<PairedObservation>> clusters,
        int k,
        bool baseline)
    {
        int validTasks = 0;
        int mixedTasks = 0;
        var passAtK = new List<double>();
        var passAll = new List<double>();
        var consistency = new List<double>();
        foreach (List<PairedObservation> cluster in clusters)
        {
            (int valid, int solved) = OutcomeCounts(cluster, baseline);
            if (valid == 0)
                continue;
            validTasks++;
            if (solved > 0 && solved < valid)
                mixedTasks++;
            passAtK.Add(PassAtK(valid, solved, k));
            passAll.Add(solved == valid ? 1.0 : 0.0);
            consistency.Add(solved == 0 || solved == valid ? 1.0 : 0.0);
        }

        return new ReliabilityArmMetrics
        {
            ValidTaskCount = validTasks,
            PassAtK = passAtK.Count == 0 ? null : passAtK.Average(),
            PassAllK = passAll.Count == 0 ? null : passAll.Average(),
            TaskConsistency = consistency.Count == 0 ? null : consistency.Average(),
            MixedOutcomeTasks = mixedTasks,
        };
    }

    private static int MaxClusterAttempts(IReadOnlyList<List<PairedObservation>> clusters)
    {
        int max = 0;
        foreach (List<PairedObservation> cluster in clusters)
            max = Math.Max(max, cluster.Count);
        return max;
    }

    private static double? Delta(double? baseline, double? treatment) =>
        baseline.HasValue && treatment.HasValue ? treatment.Value - baseline.Value : null;
}
