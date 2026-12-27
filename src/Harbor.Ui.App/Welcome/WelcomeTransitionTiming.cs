using System;
using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Welcome;

/// <summary>Immutable welcome-to-workspace reveal plan owned by the app layer.</summary>
public readonly record struct WelcomeTransitionPlan(
    WelcomeTransitionStyle Style,
    float DurationMs,
    bool ReducedMotion,
    bool Enabled)
{
    /// <summary>True when the reveal runs animated frames; reduced motion or disabled is an immediate swap.</summary>
    public bool Animated => Enabled && !ReducedMotion && DurationMs > 0f;
}

/// <summary>
///     Renderer-neutral welcome transition timing policy (ADR-088 S12): the
///     600-900 ms reveal window, the reduced-motion immediate swap and the
///     enabled switch. CellForge keeps the crossfade buffer, timer and effect
///     registration; it receives the resolved plan.
/// </summary>
public static class WelcomeTransitionTiming
{
    /// <summary>Shortest animated reveal in milliseconds.</summary>
    public const int MinDurationMs = 600;

    /// <summary>Longest animated reveal in milliseconds.</summary>
    public const int MaxDurationMs = 900;

    /// <summary>Default reveal duration in milliseconds.</summary>
    public const int DefaultDurationMs = 750;

    /// <summary>Reduced-motion transition duration: an immediate static swap.</summary>
    public const int ReducedMotionDurationMs = 0;

    /// <summary>Clamps a requested reveal duration into the 600-900 ms window.</summary>
    public static float ClampDuration(float requestedMs) =>
        Math.Clamp(requestedMs, MinDurationMs, MaxDurationMs);

    /// <summary>Resolves the reveal plan from the style, motion preference and enable switch.</summary>
    public static WelcomeTransitionPlan Plan(
        WelcomeTransitionStyle style,
        bool reducedMotion,
        bool enabled,
        float? requestedMs = null)
    {
        if (!enabled || reducedMotion)
        {
            return new WelcomeTransitionPlan(style, ReducedMotionDurationMs, reducedMotion, enabled);
        }

        return new WelcomeTransitionPlan(
            style,
            ClampDuration(requestedMs ?? DefaultDurationMs),
            ReducedMotion: false,
            Enabled: true);
    }
}
