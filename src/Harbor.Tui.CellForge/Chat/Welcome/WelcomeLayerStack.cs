using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>One layer of the welcome stage stack, in paint order.</summary>
public enum WelcomeLayerId : byte
{
    /// <summary>Clean scene root, painted first.</summary>
    SceneRoot = 0,

    /// <summary>Lighthouse beam, fog and glow.</summary>
    LightBeamFog = 1,

    /// <summary>Water surface and reflections.</summary>
    WaterReflection = 2,

    /// <summary>Drifting particles, spray and embers.</summary>
    Particles = 3,

    /// <summary>Mascot and accent animation inside the scene root.</summary>
    MascotAccents = 4,

    /// <summary>The single optional CRT, glitch or tear post-effect.</summary>
    PostFx = 5,

    /// <summary>Logo, input card and text. Always painted last, never transformed.</summary>
    Overlay = 6,
}

/// <summary>
/// Ordered welcome layer stack with per-layer enable and intensity switches.
/// The list order is the paint order: scene root first, overlay last. Turning
/// every effect layer off (or its intensity to zero) leaves the clean scene
/// root identity. Reduced motion freezes animated layers at their static
/// frame and forces the post-effect layer off.
/// </summary>
public sealed class WelcomeLayerStack
{
    /// <summary>Number of layers in the stack.</summary>
    public const int Count = 7;

    private readonly bool[] _enabled = [true, true, true, true, true, false, true];
    private readonly float[] _intensity = [1f, 1f, 1f, 1f, 1f, 0.6f, 1f];

    /// <summary>Layer ids in paint order.</summary>
    public static IReadOnlyList<WelcomeLayerId> PaintOrder { get; } =
    [
        WelcomeLayerId.SceneRoot,
        WelcomeLayerId.LightBeamFog,
        WelcomeLayerId.WaterReflection,
        WelcomeLayerId.Particles,
        WelcomeLayerId.MascotAccents,
        WelcomeLayerId.PostFx,
        WelcomeLayerId.Overlay,
    ];

    /// <summary>True when <paramref name="id"/> is painted at all.</summary>
    public bool IsEnabled(WelcomeLayerId id) => _enabled[(int)id];

    /// <summary>Stored intensity (0 to 1) for <paramref name="id"/>, before reduced-motion rules.</summary>
    public float IntensityOf(WelcomeLayerId id) => _intensity[(int)id];

    /// <summary>Enables or disables one layer.</summary>
    public void SetEnabled(WelcomeLayerId id, bool enabled) => _enabled[(int)id] = enabled;

    /// <summary>Sets one layer intensity, clamped to 0 to 1.</summary>
    public void SetIntensity(WelcomeLayerId id, float intensity) =>
        _intensity[(int)id] = Math.Clamp(intensity, 0f, 1f);

    /// <summary>
    /// Effective intensity under <paramref name="reducedMotion"/>: disabled
    /// layers read zero, the post-effect reads zero under reduced motion, and
    /// the scene root and overlay keep their stored value.
    /// </summary>
    public float EffectiveIntensity(WelcomeLayerId id, bool reducedMotion)
    {
        if (!_enabled[(int)id])
        {
            return 0f;
        }

        if (reducedMotion && id == WelcomeLayerId.PostFx)
        {
            return 0f;
        }

        return _intensity[(int)id];
    }

    /// <summary>True when effects may transform scene cells (post-effect on, non-zero, motion allowed).</summary>
    public bool PostFxActive(bool reducedMotion) =>
        EffectiveIntensity(WelcomeLayerId.PostFx, reducedMotion) > 0f;

    /// <summary>Maps the stack onto the raster scene frame intensities.</summary>
    public WelcomeLayerIntensities ToSceneIntensities(bool reducedMotion) => new(
        Light: EffectiveIntensity(WelcomeLayerId.LightBeamFog, reducedMotion),
        Water: EffectiveIntensity(WelcomeLayerId.WaterReflection, reducedMotion),
        Particles: EffectiveIntensity(WelcomeLayerId.Particles, reducedMotion),
        Mascot: EffectiveIntensity(WelcomeLayerId.MascotAccents, reducedMotion),
        PostFx: EffectiveIntensity(WelcomeLayerId.PostFx, reducedMotion));

    /// <summary>Default stack: scene layers on, the optional post-effect off.</summary>
    public static WelcomeLayerStack Default => new();

    /// <summary>Default stack for a motion preference; reduced motion keeps the post-effect off.</summary>
    public static WelcomeLayerStack DefaultFor(bool reducedMotion)
    {
        var stack = new WelcomeLayerStack();
        if (reducedMotion)
        {
            stack.SetEnabled(WelcomeLayerId.PostFx, false);
        }

        return stack;
    }

    /// <summary>
    /// Stack for a welcome-effects preset: off zeroes every animated layer
    /// (clean root identity), light and full enable the post-effect at low
    /// and default strength. Reduced motion always disables the post-effect.
    /// </summary>
    public static WelcomeLayerStack ForEffects(WelcomeEffectsMode mode, bool reducedMotion)
    {
        var stack = new WelcomeLayerStack();
        switch (mode)
        {
            case WelcomeEffectsMode.Off:
                foreach (WelcomeLayerId id in PaintOrder)
                {
                    if (id is WelcomeLayerId.SceneRoot
                        or WelcomeLayerId.Overlay
                        or WelcomeLayerId.MascotAccents)
                    {
                        continue;
                    }

                    stack.SetIntensity(id, 0f);
                }

                break;
            case WelcomeEffectsMode.Light:
                stack.SetEnabled(WelcomeLayerId.PostFx, !reducedMotion);
                stack.SetIntensity(WelcomeLayerId.PostFx, 0.3f);
                break;
            default:
                stack.SetEnabled(WelcomeLayerId.PostFx, !reducedMotion);
                stack.SetIntensity(WelcomeLayerId.PostFx, 0.6f);
                break;
        }

        return stack;
    }

    /// <summary>Copies stored enable and intensity state from <paramref name="other"/>.</summary>
    public void CopyFrom(WelcomeLayerStack other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Array.Copy(other._enabled, _enabled, Count);
        Array.Copy(other._intensity, _intensity, Count);
    }
}
