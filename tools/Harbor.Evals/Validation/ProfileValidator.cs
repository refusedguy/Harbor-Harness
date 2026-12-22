using CSharpFunctionalExtensions;

namespace Harbor.Evals.Validation;

/// <summary>Deterministic profile validation with no network and no API key requirement.</summary>
internal static class ProfileValidator
{
    public static ValidationReport Validate(string profilePath, string repoRoot)
    {
        var report = new ValidationReport();
        string fullPath = Path.GetFullPath(profilePath);
        if (!File.Exists(fullPath))
        {
            report.Add("profile", fullPath, "profile_missing", "Profile file does not exist.");
            return report;
        }

        Result<EvalProfile> loaded = EvalProfile.Load(fullPath, repoRoot);
        if (loaded.IsFailure)
        {
            report.Add("profile", fullPath, "profile_invalid", loaded.Error);
            return report;
        }

        EvalProfile profile = loaded.Value;
        if (string.IsNullOrWhiteSpace(profile.Provider))
            report.Add("profile", fullPath, "provider_missing", "profile.provider is empty.");
        if (string.IsNullOrWhiteSpace(profile.Model))
            report.Add("profile", fullPath, "model_missing", "profile.model is empty.");
        if (!string.IsNullOrWhiteSpace(profile.Provider) && !string.IsNullOrWhiteSpace(profile.Model))
        {
            int slash = profile.Model.IndexOf('/', StringComparison.Ordinal);
            string prefix = slash > 0 ? profile.Model[..slash] : string.Empty;
            if (!string.Equals(prefix, profile.Provider, StringComparison.OrdinalIgnoreCase))
                report.Add("profile", fullPath, "model_provider_mismatch",
                    $"profile.model '{profile.Model}' is not prefixed by profile.provider '{profile.Provider}'.");
        }

        EvalProfile.HarborEntry harbor = profile.Harbor ?? new EvalProfile.HarborEntry();
        if (string.IsNullOrWhiteSpace(harbor.Dotnet))
            report.Add("profile", fullPath, "dotnet_missing", "harbor.dotnet is empty.");
        if (string.IsNullOrWhiteSpace(harbor.CliDll))
            report.Add("profile", fullPath, "cli_dll_missing", "harbor.cliDll is empty.");
        else if (!Path.IsPathRooted(harbor.CliDll) && harbor.CliDll.Replace('\\', '/').Split('/').Any(s => s == ".."))
            report.Add("profile", fullPath, "cli_dll_unsafe", "harbor.cliDll must not traverse out of the repository.");

        Dictionary<string, string> env = harbor.Env ?? new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in env.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (key.EndsWith("_API_KEY", StringComparison.Ordinal))
                report.Add("profile", fullPath, "profile_secret_env",
                    $"Profile env must not carry API key '{key}'; keys come from the runner environment only.");
        }

        if (env.TryGetValue("HARBOR_MODEL", out string? envModel)
            && envModel is not null
            && !string.IsNullOrWhiteSpace(profile.Model)
            && !string.Equals(envModel, profile.Model, StringComparison.Ordinal))
            report.Add("profile", fullPath, "model_env_mismatch",
                $"harbor.env.HARBOR_MODEL '{envModel}' does not match profile.model '{profile.Model}'.");

        if (env.TryGetValue("HARBOR_REASONING_EFFORT", out string? effort)
            && effort is not null
            && !string.IsNullOrWhiteSpace(effort)
            && !IsReasoningEffort(effort))
            report.Add("profile", fullPath, "reasoning_effort_invalid",
                $"harbor.env.HARBOR_REASONING_EFFORT '{effort}' must be low, medium, high or max.");

        if (!string.IsNullOrWhiteSpace(profile.Provider))
        {
            string providerFile = Path.Combine(repoRoot, "providers", profile.Provider + ".json");
            if (Directory.Exists(Path.Combine(repoRoot, "providers")) && !File.Exists(providerFile))
                report.Add("profile", fullPath, "provider_unknown", $"providers/{profile.Provider}.json does not exist.");
        }

        return report;
    }

    private static bool IsReasoningEffort(string value)
    {
        string normalized = value.Trim();
        return normalized.Equals("low", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("medium", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("high", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("max", StringComparison.OrdinalIgnoreCase);
    }
}
