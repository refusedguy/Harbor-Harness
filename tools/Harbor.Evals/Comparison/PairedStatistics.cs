namespace Harbor.Evals.Comparison;

/// <summary>
///     Per-pair observations exposed to the statistics seam. Phase C2 reports
///     point estimates; Phase C3 implements paired task-cluster bootstrap and
///     reliability metrics against this shape without changing the comparator.
/// </summary>
internal sealed record PairedObservation(
    string Task,
    string PairId,
    int Attempt,
    bool BaselineSolved,
    bool TreatmentSolved,
    bool BaselineInconclusive,
    bool TreatmentInconclusive,
    decimal? BaselineCostUsd,
    decimal? TreatmentCostUsd,
    long? BaselineOutputTokens,
    long? TreatmentOutputTokens,
    int BaselineNonPolicyErrors,
    int TreatmentNonPolicyErrors,
    int BaselinePermissionDenies,
    int TreatmentPermissionDenies,
    double? BaselineEditFailureRate,
    double? TreatmentEditFailureRate,
    double? BaselineDurationS,
    double? TreatmentDurationS)
{
    public int BaselineEditAttempts { get; init; }
    public int BaselineEditFailures { get; init; }
    public int TreatmentEditAttempts { get; init; }
    public int TreatmentEditFailures { get; init; }
    public bool BaselineConstraintViolated { get; init; }
    public bool TreatmentConstraintViolated { get; init; }
}

internal interface IPairedStatistics
{
    IReadOnlyDictionary<string, ConfidenceInfo> Evaluate(
        IReadOnlyList<PairedObservation> observations,
        IReadOnlyList<MetricComparison> metrics);
}

internal sealed class DescriptivePairedStatistics : IPairedStatistics
{
    public IReadOnlyDictionary<string, ConfidenceInfo> Evaluate(
        IReadOnlyList<PairedObservation> observations,
        IReadOnlyList<MetricComparison> metrics)
    {
        var result = new Dictionary<string, ConfidenceInfo>(StringComparer.Ordinal);
        foreach (MetricComparison metric in metrics)
        {
            result[metric.Id] = new ConfidenceInfo
            {
                Status = ComparisonConstants.ConfidenceNotComputed,
                Method = ComparisonConstants.ConfidenceMethodNone,
                Level = null,
                Low = null,
                High = null,
            };
        }

        return result;
    }
}
