namespace Harbor.App.Cli.Update;

/// <summary>
///     Environment knobs for update checking. The names live here rather than
///     in the frozen HarborEnv contract so adding them needs no public API
///     change. Tests inject options/client instead of setting them.
/// </summary>
internal static class UpdateEnvironment
{
    public const string ApiUrl = "HARBOR_UPDATE_API";
    public const string Disabled = "HARBOR_UPDATE_DISABLED";
    public const string AutoApply = "HARBOR_UPDATE_AUTO_APPLY";
    public const string Script = "HARBOR_UPDATE_SCRIPT";
    public const string InstallDir = "HARBOR_INSTALL_DIR";
    public const string Rid = "HARBOR_UPDATE_RID";
    public const string Repository = "HARBOR_REPO";

    public const string DefaultApiUrl =
        "https://api.github.com/repos/refusedguy/Harbor-Harness/releases/latest";

    public static bool IsTruthy(string? value) =>
        string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);

    public static bool IsFalsy(string? value) =>
        string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase);

    public static string ResolveApiUrl()
    {
        string? configured = Environment.GetEnvironmentVariable(ApiUrl);
        return string.IsNullOrWhiteSpace(configured) ? DefaultApiUrl : configured.Trim();
    }
}
