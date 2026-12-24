using System.Globalization;
using Harbor.Tui.CellForge.Raster.Welcome;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>Optional data-file tuning applied to a scene render without recompiling.</summary>
public readonly record struct WelcomeSceneTuning(
    float MotionScale = 1f,
    float Brightness = 1f,
    float Contrast = 1f,
    float TintStrength = 0f,
    uint TintRgb = 0xFFFFFFu)
{
    /// <summary>True when grading differs from identity.</summary>
    public bool HasGrade =>
        Math.Abs(Brightness - 1f) > 0.0001f
        || Math.Abs(Contrast - 1f) > 0.0001f
        || (TintStrength > 0.0001f && TintRgb != 0xFFFFFFu);
}

/// <summary>
///     In-memory scene tuning registry. The composition root may load an
///     optional JSON file (via an infrastructure/config adapter) and call
///     <see cref="Configure"/> once at startup; Presentation never touches the
///     filesystem. With no overrides every lookup returns identity defaults,
///     so scenes render exactly as compiled.
/// </summary>
public static class WelcomeSceneTunings
{
    private static readonly WelcomeSceneTuning Identity = new(1f, 1f, 1f, 0f, 0xFFFFFFu);
    private static IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneTuning> _overrides =
        new Dictionary<WelcomeSceneId, WelcomeSceneTuning>();

    /// <summary>Installs parsed overrides at startup (called by the host composition root).</summary>
    public static void Configure(IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneTuning>? overrides) =>
        _overrides = overrides ?? new Dictionary<WelcomeSceneId, WelcomeSceneTuning>();

    /// <summary>Returns overrides for <paramref name="id"/> or identity defaults.</summary>
    public static WelcomeSceneTuning For(WelcomeSceneId id) =>
        _overrides.TryGetValue(id, out WelcomeSceneTuning tuning) ? tuning : Identity;

    /// <summary>Parses a persisted tuning value string for tests and hosts.</summary>
    public static float ParseFloat(string? raw, float fallback, float min, float max) =>
        float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
            ? Math.Clamp(value, min, max)
            : fallback;

    /// <summary>Parses a persisted hex RGB color (#RRGGBB or RRGGBB).</summary>
    public static uint ParseHex(string? raw, uint fallback)
    {
        string value = (raw ?? string.Empty).Trim();
        if (value.StartsWith('#'))
        {
            value = value[1..];
        }

        return value.Length == 6 && int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
            ? (uint)rgb & 0xFFFFFFu
            : fallback;
    }
}
