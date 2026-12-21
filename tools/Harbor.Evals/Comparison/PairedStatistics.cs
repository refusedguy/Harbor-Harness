namespace Harbor.Evals.Comparison;

/// <summary>
///     Per-pair observations exposed to the statistics seam. Phase C2 only
///     reports point estimates; Phase C3 can implement paired task-cluster
///     bootstrap against this shape without changing the comparator.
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
    double? TreatmentDurationS);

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
