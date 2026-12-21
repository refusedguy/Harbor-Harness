using System.Globalization;
using System.Text.Json.Serialization;
using CSharpFunctionalExtensions;

namespace Harbor.Evals.Reporting;

internal static class ReportingConstants
{
    public const int SchemaVersion = 1;
    public const string RunStatusFileName = "run-status.json";
    public const string ReportJsonFileName = "report.json";
    public const string ReportMarkdownFileName = "REPORT.md";
    public const string VerifierTimeoutPolicy = "task_defined";
}

internal static class TimeoutLanePolicy
{
    public const string Smoke = "smoke";
    public const string Standard = "standard";
    public const string Extended = "extended";
    public const int SmokeCapSeconds = 240;
    public const int StandardCapSeconds = 600;

    public static Result<string> Parse(string? raw)
    {
        string value = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            Smoke => Result.Success(Smoke),
            Standard => Result.Success(Standard),
            Extended => Result.Success(Extended),
            _ => Result.Failure<string>($"Unsupported timeout lane '{raw}'. Supported: smoke, standard, extended."),
        };
    }

    public static int EffectiveAttemptTimeoutSeconds(string lane, int taskTimeoutSeconds) => lane switch
    {
        Smoke => Math.Min(taskTimeoutSeconds, SmokeCapSeconds),
        Standard => Math.Min(taskTimeoutSeconds, StandardCapSeconds),
        Extended => taskTimeoutSeconds,
        _ => taskTimeoutSeconds,
    };
}

internal static class RunPolicyDefaults
{
    public const int Workers = 1;
    public const int InfrastructureRetries = 1;
    public const int MaxInfrastructureRetries = 2;
}

internal static class BudgetStopReasons
{
    public const string MaxAttempts = "max_attempts";
    public const string MaxDuration = "max_duration";
    public const string MaxEstimatedCostUsd = "max_estimated_cost_usd";
    public const string IncompleteCostCoverage = "incomplete_cost_coverage";
    public const string Cancelled = "cancelled";
}

internal sealed class BudgetLimits
{
    [JsonPropertyName("max_estimated_cost_usd")] public decimal? MaxEstimatedCostUsd { get; set; }
    [JsonPropertyName("max_attempts")] public int? MaxAttempts { get; set; }
    [JsonPropertyName("max_duration_seconds")] public int? MaxDurationSeconds { get; set; }

    [JsonIgnore] public bool HasAnyLimit =>
        MaxEstimatedCostUsd.HasValue || MaxAttempts.HasValue || MaxDurationSeconds.HasValue;

    public static Result<BudgetLimits> Create(decimal? maxEstimatedCostUsd, int? maxAttempts, int? maxDurationSeconds)
    {
        if (maxEstimatedCostUsd.HasValue && maxEstimatedCostUsd.Value < 0m)
            return Result.Failure<BudgetLimits>("--max-estimated-cost-usd must be greater than or equal to 0.");
        if (maxAttempts.HasValue && maxAttempts.Value <= 0)
            return Result.Failure<BudgetLimits>("--max-attempts must be a positive integer.");
        if (maxDurationSeconds.HasValue && maxDurationSeconds.Value <= 0)
            return Result.Failure<BudgetLimits>("--max-duration must be a positive duration.");

        return Result.Success(new BudgetLimits
        {
            MaxEstimatedCostUsd = maxEstimatedCostUsd,
            MaxAttempts = maxAttempts,
            MaxDurationSeconds = maxDurationSeconds,
        });
    }
}

internal sealed class BudgetStatus
{
    [JsonPropertyName("limits")] public BudgetLimits Limits { get; set; } = new();
    [JsonPropertyName("attempts_executed")] public int AttemptsExecuted { get; set; }
    [JsonPropertyName("attempts_skipped")] public int AttemptsSkipped { get; set; }
    [JsonPropertyName("priced_attempts")] public int PricedAttempts { get; set; }
    [JsonPropertyName("unpriced_attempts")] public int UnpricedAttempts { get; set; }
    [JsonPropertyName("estimated_cost_usd")] public decimal? EstimatedCostUsd { get; set; }
    [JsonPropertyName("elapsed_seconds")] public double ElapsedSeconds { get; set; }
    [JsonPropertyName("stopped_early")] public bool StoppedEarly { get; set; }
    [JsonPropertyName("stop_reason")] public string? StopReason { get; set; }
    [JsonPropertyName("notes")] public List<string> Notes { get; set; } = [];
}

internal sealed class RunStatusArtifact
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = ReportingConstants.SchemaVersion;
    [JsonPropertyName("budget")] public BudgetStatus Budget { get; set; } = new();
    [JsonPropertyName("timeout_lane")] public string TimeoutLane { get; set; } = TimeoutLanePolicy.Standard;
    [JsonPropertyName("verifier_timeout_policy")] public string VerifierTimeoutPolicy { get; set; } = ReportingConstants.VerifierTimeoutPolicy;
    [JsonPropertyName("infrastructure_retry_limit")] public int InfrastructureRetryLimit { get; set; } = RunPolicyDefaults.InfrastructureRetries;
    [JsonPropertyName("workers")] public int Workers { get; set; } = RunPolicyDefaults.Workers;
}

internal sealed record BudgetStop(string Reason, string Message);

internal sealed class RunPolicyOptions
{
    public BudgetLimits Budget { get; init; } = new();
    public string TimeoutLane { get; init; } = TimeoutLanePolicy.Standard;
    public int InfrastructureRetryLimit { get; init; } = RunPolicyDefaults.InfrastructureRetries;

    public static Result<RunPolicyOptions> ParseFromArgs(string[] args)
    {
        Result<string?> costRaw = OptionValue(args, "--max-estimated-cost-usd");
        if (costRaw.IsFailure)
            return Result.Failure<RunPolicyOptions>(costRaw.Error);
        Result<string?> attemptsRaw = OptionValue(args, "--max-attempts");
        if (attemptsRaw.IsFailure)
            return Result.Failure<RunPolicyOptions>(attemptsRaw.Error);
        Result<string?> durationRaw = OptionValue(args, "--max-duration");
        if (durationRaw.IsFailure)
            return Result.Failure<RunPolicyOptions>(durationRaw.Error);
        Result<string?> laneRaw = OptionValue(args, "--timeout-lane");
        if (laneRaw.IsFailure)
            return Result.Failure<RunPolicyOptions>(laneRaw.Error);
        Result<string?> retriesRaw = OptionValue(args, "--infra-retries");
        if (retriesRaw.IsFailure)
            return Result.Failure<RunPolicyOptions>(retriesRaw.Error);

        decimal? maxCost = null;
        string? costValue = costRaw.Value;
        if (costValue is not null)
        {
            if (!decimal.TryParse(costValue.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedCost))
                return Result.Failure<RunPolicyOptions>("--max-estimated-cost-usd requires a decimal number.");
            maxCost = parsedCost;
        }

        int? maxAttempts = null;
        string? attemptsValue = attemptsRaw.Value;
        if (attemptsValue is not null)
        {
            if (!int.TryParse(attemptsValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedAttempts))
                return Result.Failure<RunPolicyOptions>("--max-attempts requires a positive integer.");
            maxAttempts = parsedAttempts;
        }

        int? maxDurationSeconds = null;
        string? durationValue = durationRaw.Value;
        if (durationValue is not null)
        {
            Result<TimeSpan> duration = ParseDuration(durationValue);
            if (duration.IsFailure)
                return Result.Failure<RunPolicyOptions>(duration.Error);
            TimeSpan parsedDuration = duration.Value;
            maxDurationSeconds = checked((int)parsedDuration.TotalSeconds);
        }

        string timeoutLane = TimeoutLanePolicy.Standard;
        string? laneValue = laneRaw.Value;
        if (laneValue is not null)
        {
            Result<string> parsedLane = TimeoutLanePolicy.Parse(laneValue);
            if (parsedLane.IsFailure)
                return Result.Failure<RunPolicyOptions>(parsedLane.Error);
            timeoutLane = parsedLane.Value;
        }

        int infraRetries = RunPolicyDefaults.InfrastructureRetries;
        string? retriesValue = retriesRaw.Value;
        if (retriesValue is not null)
        {
            if (!int.TryParse(retriesValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out infraRetries)
                || infraRetries < 0
                || infraRetries > RunPolicyDefaults.MaxInfrastructureRetries)
                return Result.Failure<RunPolicyOptions>(
                    $"--infra-retries must be an integer between 0 and {RunPolicyDefaults.MaxInfrastructureRetries}.");
        }

        Result<BudgetLimits> limits = BudgetLimits.Create(maxCost, maxAttempts, maxDurationSeconds);
        if (limits.IsFailure)
            return Result.Failure<RunPolicyOptions>(limits.Error);
        BudgetLimits budgetLimits = limits.Value;

        return Result.Success(new RunPolicyOptions
        {
            Budget = budgetLimits,
            TimeoutLane = timeoutLane,
            InfrastructureRetryLimit = infraRetries,
        });
    }

    private static Result<string?> OptionValue(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        if (index < 0)
            return Result.Success<string?>(null);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            return Result.Failure<string?>($"{name} requires a value.");
        return Result.Success<string?>(args[index + 1]);
    }

    private static Result<TimeSpan> ParseDuration(string raw)
    {
        string value = raw.Trim();
        if (value.Length == 0)
            return Result.Failure<TimeSpan>("--max-duration requires a positive duration such as 90, 90s, 5m or 2h.");

        int multiplier = 1;
        char suffix = char.ToLowerInvariant(value[^1]);
        if (char.IsLetter(suffix))
        {
            multiplier = suffix switch
            {
                's' => 1,
                'm' => 60,
                'h' => 3600,
                _ => 0,
            };
            if (multiplier == 0)
                return Result.Failure<TimeSpan>("--max-duration supports s, m or h suffixes.");
            value = value[..^1];
        }

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amount) || amount <= 0)
            return Result.Failure<TimeSpan>("--max-duration requires a positive duration such as 90, 90s, 5m or 2h.");

        long seconds = (long)amount * multiplier;
        if (seconds > int.MaxValue)
            return Result.Failure<TimeSpan>("--max-duration is too large.");
        return Result.Success(TimeSpan.FromSeconds(seconds));
    }
}
