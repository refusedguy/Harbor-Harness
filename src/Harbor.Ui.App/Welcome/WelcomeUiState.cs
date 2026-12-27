using System;
using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Welcome;

/// <summary>Renderer-neutral welcome copy shared by the splash and input card.</summary>
public static class WelcomeInputDefaults
{
    /// <summary>Placeholder shown when the composer buffer is empty.</summary>
    public const string Placeholder = "Ask anything...";

    /// <summary>Default hints line under the model line.</summary>
    public const string Hints = "@file attach · !cmd shell · Ctrl+P commands";

    /// <summary>Default legacy splash banner.</summary>
    public const string Banner = "Harbor — modular AI coding agent [cellforge]";
}

/// <summary>
///     Renderer-neutral welcome state (ADR-088 S12): settings-derived welcome
///     choice (scene/backdrop/effects/transition/hints), the last persisted and
///     currently resolved scene, splash lifecycle flags and first-run vs
///     welcome-back history. Stored in <c>HarborUiState.Welcome</c> and folded
///     only by <see cref="WelcomeReducer" />. Scene DSL, painters, Raster/Kitty
///     drawing, animation clocks and transition effects stay in CellForge.
/// </summary>
public sealed record WelcomeUiState
{
    /// <summary>Empty state before the host applies settings.</summary>
    public static readonly WelcomeUiState Empty = new();

    /// <summary>Canonical pinned welcome scene setting: "auto" or a catalog wire name.</summary>
    public string SceneSetting { get; init; } = "auto";

    /// <summary>Canonical persisted last welcome scene wire name, or empty when unset.</summary>
    public string LastScene { get; init; } = string.Empty;

    /// <summary>Persisted mascot candidate wire name used by auto scene resolution.</summary>
    public string MascotCandidate { get; init; } = "portopus";

    /// <summary>Resolved scene choice for the current welcome launch/session.</summary>
    public WelcomeSceneChoice ResolvedScene { get; init; } = WelcomeSceneChoice.BeaconHeart;

    /// <summary>Welcome stage backdrop mode.</summary>
    public WelcomeBackdropMode Backdrop { get; init; } = WelcomeBackdropMode.Swirl;

    /// <summary>Welcome stage effects preset.</summary>
    public WelcomeEffectsMode Effects { get; init; } = WelcomeEffectsMode.Full;

    /// <summary>Welcome-to-workspace transition style.</summary>
    public WelcomeTransitionStyle Transition { get; init; } = WelcomeTransitionStyle.Defocus;

    /// <summary>Whether the hints line is painted under the welcome input card.</summary>
    public bool HintsEnabled { get; init; } = true;

    /// <summary>Whether the welcome-to-workspace reveal may run (host/test seam).</summary>
    public bool TransitionEnabled { get; init; } = true;

    /// <summary>True when the legacy timeline welcome splash is enabled for this session.</summary>
    public bool SplashEnabled { get; init; }

    /// <summary>True when the welcome stage was painted and may still hand off to the workspace.</summary>
    public bool StagePainted { get; init; }

    /// <summary>True when no previous welcome scene was persisted at startup.</summary>
    public bool IsFirstRun { get; init; } = true;

    /// <summary>True when a previous welcome scene was persisted at startup.</summary>
    public bool IsWelcomeBack => !IsFirstRun;

    /// <summary>Legacy splash banner text.</summary>
    public string Banner { get; init; } = WelcomeInputDefaults.Banner;

    /// <summary>Model line shown by the legacy splash and the welcome input card.</summary>
    public string ModelLine { get; init; } = string.Empty;

    /// <summary>Canonical wire spelling of <see cref="ResolvedScene" />.</summary>
    public string ResolvedSceneWire => WelcomeSceneCatalog.ToWire(ResolvedScene);
}

/// <summary>Renderer-neutral welcome messages folded into <see cref="WelcomeUiState" />.</summary>
public abstract record WelcomeMsg
{
    /// <summary>Apply settings-derived welcome configuration.</summary>
    public sealed record ApplySettings(
        string SceneSetting,
        string LastScene,
        string MascotCandidate,
        WelcomeBackdropMode Backdrop,
        WelcomeEffectsMode Effects,
        WelcomeTransitionStyle Transition,
        bool HintsEnabled,
        bool Startup) : WelcomeMsg;

    /// <summary>Record the scene resolved for the current launch/session.</summary>
    public sealed record SceneResolved(WelcomeSceneChoice Scene, string LastScene) : WelcomeMsg;

    /// <summary>Enable the legacy welcome splash and publish its banner/model line.</summary>
    public sealed record EnableSplash(string Banner, string ModelLine) : WelcomeMsg;

    /// <summary>Record whether the welcome stage was painted.</summary>
    public sealed record SetStagePainted(bool Painted) : WelcomeMsg;

    /// <summary>Enable or disable the welcome-to-workspace transition.</summary>
    public sealed record SetTransitionEnabled(bool Enabled) : WelcomeMsg;
}

/// <summary>Pure reducer for <see cref="WelcomeUiState" />.</summary>
public static class WelcomeReducer
{
    /// <summary>Fold one welcome message into the welcome slice.</summary>
    public static WelcomeUiState Reduce(WelcomeUiState state, WelcomeMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);
        return msg switch
        {
            WelcomeMsg.ApplySettings settings => ApplySettings(state, settings),
            WelcomeMsg.SceneResolved resolved => state.ResolvedScene == resolved.Scene
                && string.Equals(state.LastScene, resolved.LastScene, StringComparison.Ordinal)
                    ? state
                    : state with { ResolvedScene = resolved.Scene, LastScene = resolved.LastScene },
            WelcomeMsg.EnableSplash splash => state.SplashEnabled
                && string.Equals(state.Banner, splash.Banner, StringComparison.Ordinal)
                && string.Equals(state.ModelLine, splash.ModelLine, StringComparison.Ordinal)
                    ? state
                    : state with { SplashEnabled = true, Banner = splash.Banner, ModelLine = splash.ModelLine },
            WelcomeMsg.SetStagePainted painted => state.StagePainted == painted.Painted
                ? state
                : state with { StagePainted = painted.Painted },
            WelcomeMsg.SetTransitionEnabled transition => state.TransitionEnabled == transition.Enabled
                ? state
                : state with { TransitionEnabled = transition.Enabled },
            _ => state,
        };
    }

    private static WelcomeUiState ApplySettings(WelcomeUiState state, WelcomeMsg.ApplySettings settings)
    {
        bool firstRun = settings.Startup ? settings.LastScene.Length == 0 : state.IsFirstRun;
        if (string.Equals(state.SceneSetting, settings.SceneSetting, StringComparison.Ordinal)
            && string.Equals(state.LastScene, settings.LastScene, StringComparison.Ordinal)
            && string.Equals(state.MascotCandidate, settings.MascotCandidate, StringComparison.Ordinal)
            && state.Backdrop == settings.Backdrop
            && state.Effects == settings.Effects
            && state.Transition == settings.Transition
            && state.HintsEnabled == settings.HintsEnabled
            && state.IsFirstRun == firstRun)
        {
            return state;
        }

        return state with
        {
            SceneSetting = settings.SceneSetting,
            LastScene = settings.LastScene,
            MascotCandidate = settings.MascotCandidate,
            Backdrop = settings.Backdrop,
            Effects = settings.Effects,
            Transition = settings.Transition,
            HintsEnabled = settings.HintsEnabled,
            IsFirstRun = firstRun,
        };
    }
}
