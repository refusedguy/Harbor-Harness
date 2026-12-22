namespace Harbor.Hosting;

/// <summary>
///     Runtime opt-in for reasoning effort, read once at composition. Applies to
///     the built-in <c>code</c> agent so an eval profile can request reasoning
///     without changing the model or prompt.
/// </summary>
internal static class ReasoningEffortMode
{
    internal const string EnvVar = "HARBOR_REASONING_EFFORT";

    internal static ReasoningEffort? FromEnvironment() => Parse(Environment.GetEnvironmentVariable(EnvVar));

    internal static ReasoningEffort? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string normalized = value.Trim();
        if (normalized.Equals("low", StringComparison.OrdinalIgnoreCase))
            return ReasoningEffort.Low;
        if (normalized.Equals("medium", StringComparison.OrdinalIgnoreCase))
            return ReasoningEffort.Medium;
        if (normalized.Equals("high", StringComparison.OrdinalIgnoreCase))
            return ReasoningEffort.High;
        if (normalized.Equals("max", StringComparison.OrdinalIgnoreCase))
            return ReasoningEffort.Max;
        return null;
    }

    internal static AgentDefinition Apply(AgentDefinition definition)
    {
        if (!string.Equals(definition.Name.Value, "code", StringComparison.Ordinal))
            return definition;

        return FromEnvironment() is { } effort
            ? definition with { ReasoningEffort = effort }
            : definition;
    }
}
