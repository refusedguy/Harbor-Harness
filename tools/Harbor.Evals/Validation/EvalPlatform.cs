using CSharpFunctionalExtensions;

namespace Harbor.Evals.Validation;

/// <summary>Evals run on Linux only; unsupported platforms fail with an explicit error.</summary>
internal static class EvalPlatform
{
    public const string Linux = "linux";

    public static string CurrentName() =>
        OperatingSystem.IsLinux() ? Linux
        : OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "macos"
        : "unknown";

    public static Result ValidatePlatformName(string? platform)
    {
        if (string.Equals(platform, Linux, StringComparison.OrdinalIgnoreCase))
            return Result.Success();

        string name = string.IsNullOrWhiteSpace(platform) ? CurrentName() : platform;
        return Result.Failure(
            $"Evals are Linux-only; unsupported platform '{name}'. Windows verifiers are intentionally unsupported and an empty verifier is never a pass.");
    }
}
