namespace Harbor.Evals.Reporting;

internal sealed class BudgetGuard
{
    private readonly BudgetLimits _limits;
    private readonly DateTimeOffset _startedUtc;
    private int _executed;
    private int _priced;
    private int _unpriced;
    private decimal _knownCost;

    public BudgetGuard(BudgetLimits limits, DateTimeOffset startedUtc)
    {
        _limits = limits;
        _startedUtc = startedUtc;
    }

    public int ExecutedAttempts => _executed;

    public BudgetStop? CheckBeforeAttempt(DateTimeOffset now)
    {
        if (_limits.MaxAttempts.HasValue && _executed >= _limits.MaxAttempts.Value)
        {
            return new BudgetStop(
                BudgetStopReasons.MaxAttempts,
                $"max attempts reached ({_limits.MaxAttempts.Value})");
        }

        if (_limits.MaxDurationSeconds.HasValue)
        {
            double elapsed = Math.Max(0.0, (now - _startedUtc).TotalSeconds);
            if (elapsed >= _limits.MaxDurationSeconds.Value)
            {
                return new BudgetStop(
                    BudgetStopReasons.MaxDuration,
                    $"max duration reached ({_limits.MaxDurationSeconds.Value}s)");
            }
        }

        if (_limits.MaxEstimatedCostUsd.HasValue)
        {
            if (_unpriced > 0)
            {
                return new BudgetStop(
                    BudgetStopReasons.IncompleteCostCoverage,
                    "cost budget cannot be verified because at least one attempt has incomplete or unknown usage");
            }

            if (_knownCost >= _limits.MaxEstimatedCostUsd.Value)
            {
                return new BudgetStop(
                    BudgetStopReasons.MaxEstimatedCostUsd,
                    $"max estimated cost reached (${_limits.MaxEstimatedCostUsd.Value.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)})");
            }
        }

        return null;
    }

    public void RecordAttempt(decimal? costUsd, bool priced)
    {
        _executed++;
        if (priced && costUsd.HasValue)
        {
            _priced++;
            _knownCost += costUsd.Value;
        }
        else
        {
            _unpriced++;
        }
    }

    public BudgetStatus BuildStatus(
        int skipped,
        DateTimeOffset now,
        bool stoppedEarly,
        string? stopReason)
    {
        var notes = new List<string>();
        if (_limits.HasAnyLimit)
        {
            notes.Add("Budget guards are soft: a started model request may exceed the remaining allowance.");
            if (_unpriced > 0)
                notes.Add("At least one attempt has incomplete or unknown usage; cost coverage is not complete.");
            if (stoppedEarly && !string.IsNullOrWhiteSpace(stopReason))
                notes.Add($"Run stopped early: {stopReason}.");
        }

        return new BudgetStatus
        {
            Limits = _limits,
            AttemptsExecuted = _executed,
            AttemptsSkipped = skipped,
            PricedAttempts = _priced,
            UnpricedAttempts = _unpriced,
            EstimatedCostUsd = _priced > 0 ? _knownCost : null,
            ElapsedSeconds = Math.Round(Math.Max(0.0, (now - _startedUtc).TotalSeconds), 3),
            StoppedEarly = stoppedEarly,
            StopReason = stopReason,
            Notes = notes,
        };
    }

    public RunStatusArtifact BuildRunStatus(
        int skipped,
        DateTimeOffset now,
        bool stoppedEarly,
        string? stopReason,
        string timeoutLane,
        int infrastructureRetryLimit,
        int workers) => new()
    {
        SchemaVersion = ReportingConstants.SchemaVersion,
        Budget = BuildStatus(skipped, now, stoppedEarly, stopReason),
        TimeoutLane = timeoutLane,
        VerifierTimeoutPolicy = ReportingConstants.VerifierTimeoutPolicy,
        InfrastructureRetryLimit = infrastructureRetryLimit,
        Workers = workers,
    };
}
