using System;
using System.Security.Cryptography;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Welcome;

/// <summary>
///     Renderer-neutral welcome controller (ADR-088 S12): folds settings-derived
///     welcome config and deterministic/random scene resolution into the shared
///     <see cref="HarborUiStore" />, and publishes splash/transition lifecycle
///     changes. The host persists <c>lastWelcomeScene</c> when
///     <see cref="ResolveScene(UiSettings, RandomNumberGenerator, string?)" />
///     reports a changed canonical wire (non-null return).
/// </summary>
public sealed class WelcomeController
{
    private readonly HarborUiStore _store;

    /// <summary>Create a controller over the shared UI store.</summary>
    public WelcomeController(HarborUiStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Current welcome slice from the shared UI store.</summary>
    public WelcomeUiState State => _store.State.Welcome;

    /// <summary>Fold one semantic welcome message into the shared store.</summary>
    public void Dispatch(WelcomeMsg message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _ = _store.Dispatch(new HarborAppMsg.Welcome(message));
    }

    /// <summary>Fold settings-derived welcome configuration at startup or after a settings edit.</summary>
    public void ApplySettings(UiSettings settings, bool startup)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Dispatch(new WelcomeMsg.ApplySettings(
            UiSettings.ParseWelcomeScene(settings.WelcomeScene),
            UiSettings.ParseLastWelcomeScene(settings.LastWelcomeScene),
            settings.MascotCandidate,
            settings.WelcomeBackdrop,
            settings.WelcomeEffects,
            settings.WelcomeTransition,
            settings.Hints,
            startup));
    }

    /// <summary>
    ///     Resolves the welcome scene with a random generator, records it in the
    ///     store and returns the canonical wire to persist as
    ///     <c>lastWelcomeScene</c>, or null when settings already hold it.
    /// </summary>
    public string? ResolveScene(UiSettings settings, RandomNumberGenerator rng, string? explicitMascot = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rng);
        return ApplyResolution(settings, WelcomeScenePicker.Resolve(settings, explicitMascot, rng));
    }

    /// <summary>Deterministic scene resolution used by tests and UiDebug.</summary>
    public string? ResolveScene(UiSettings settings, int seed, string? explicitMascot = null, string? lastSceneId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ApplyResolution(settings, WelcomeScenePicker.Resolve(settings, explicitMascot, seed, lastSceneId));
    }

    /// <summary>Enable the legacy welcome splash with its banner and model line.</summary>
    public void EnableSplash(string banner, string modelLine) =>
        Dispatch(new WelcomeMsg.EnableSplash(banner, modelLine));

    /// <summary>Record whether the welcome stage was painted (no-op when unchanged).</summary>
    public void SetStagePainted(bool painted)
    {
        if (State.StagePainted != painted)
        {
            Dispatch(new WelcomeMsg.SetStagePainted(painted));
        }
    }

    /// <summary>Enable or disable the welcome-to-workspace reveal (no-op when unchanged).</summary>
    public void SetTransitionEnabled(bool enabled)
    {
        if (State.TransitionEnabled != enabled)
        {
            Dispatch(new WelcomeMsg.SetTransitionEnabled(enabled));
        }
    }

    private string? ApplyResolution(UiSettings settings, WelcomeSceneChoice scene)
    {
        string wire = WelcomeSceneCatalog.ToWire(scene);
        Dispatch(new WelcomeMsg.SceneResolved(scene, wire));
        string persisted = UiSettings.ParseLastWelcomeScene(settings.LastWelcomeScene);
        return string.Equals(wire, persisted, StringComparison.Ordinal) ? null : wire;
    }
}
