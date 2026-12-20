namespace Harbor.Tui.CellForge;

/// <summary>
/// Process-wide motion preference shared by terminal widgets.
/// <c>HARBOR_REDUCED_MOTION=1</c> disables entrance, scroll-glide, crossfade
/// and blink animation while keeping every settled frame identical.
/// </summary>
public static class MotionPreference
{
    /// <summary>Environment variable that requests reduced motion.</summary>
    public const string ReducedMotionVariable = "HARBOR_REDUCED_MOTION";

    /// <summary>Resolved once at type init; render paths only read a field (same contract as MascotModeEnv).</summary>
    public static readonly bool EnvironmentValue =
        IsEnabled(Environment.GetEnvironmentVariable(ReducedMotionVariable));

    private static bool? _overrideForTests;

    /// <summary>True when reduced motion is requested by the environment or a test override.</summary>
    public static bool ReducedMotion => _overrideForTests ?? EnvironmentValue;

    /// <summary>Parses a raw environment value; empty/unset/0/false/off mean full motion.</summary>
    public static bool IsEnabled(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        return !(value.Equals("0".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("false".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("off".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("no".AsSpan(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Test/embedding override; null returns to environment resolution.</summary>
    public static void SetOverrideForTests(bool? reduced) => _overrideForTests = reduced;
}
