namespace Harbor.Hosting;

/// <summary>Runtime opt-in for hashline line-hash anchors, read once at composition.</summary>
internal static class HashlineMode
{
    internal const string EnvVar = "HARBOR_HASHLINE";

    internal static bool FromEnvironment() => Parse(Environment.GetEnvironmentVariable(EnvVar));

    internal static bool Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string normalized = value.Trim();
        return normalized == "1"
            || normalized.Equals("true", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("on", StringComparison.OrdinalIgnoreCase);
    }
}
