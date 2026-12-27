using System;
using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Welcome;

/// <summary>Renderer-neutral welcome input card projection over the composer slice.</summary>
public readonly record struct WelcomeInputProjection(
    string Text,
    int Cursor,
    string Placeholder,
    string ModelLine,
    string Hints,
    bool Focused,
    bool Visible)
{
    /// <summary>Empty draft, default copy, focused and visible.</summary>
    public static readonly WelcomeInputProjection Default = new(
        string.Empty,
        0,
        WelcomeInputDefaults.Placeholder,
        string.Empty,
        WelcomeInputDefaults.Hints,
        Focused: true,
        Visible: true);

    /// <summary>True when the composer draft is empty (placeholder shows).</summary>
    public bool IsEmpty => Text.Length == 0;
}

/// <summary>Inputs for the pure welcome stage/input projection.</summary>
public readonly record struct WelcomeProjectionInputs(
    long Revision,
    int Cols,
    int Rows,
    WelcomeUiState Welcome,
    string ComposerText,
    int ComposerCursor,
    bool TimelineEmpty,
    bool ChatLinesEmpty,
    bool ShellSupportsShell,
    bool HasActivePanel,
    bool ShellPageActive,
    bool ShellModeIsWelcome,
    bool WindowFocused,
    bool ReducedMotion,
    bool KittyInlineImage,
    bool ImagesEnabled,
    bool NonInputOverlay,
    string? ConnectionBanner,
    long NowMs,
    long LastSceneBucket);

/// <summary>Projected welcome stage, transition and input-card semantics.</summary>
public readonly record struct WelcomeStageProjection(
    bool Active,
    bool StageActive,
    bool StageAnimating,
    bool KittyOwnsStage,
    bool KittyTilesAvailable,
    bool FrameDue,
    bool Leaving,
    long SceneBucket,
    WelcomeSceneChoice Scene,
    string SceneWire,
    WelcomeBackdropMode Backdrop,
    WelcomeEffectsMode Effects,
    WelcomeTransitionStyle Transition,
    WelcomeTransitionPlan TransitionPlan,
    WelcomeInputProjection Input,
    bool SplashEnabled,
    bool StagePainted,
    bool IsFirstRun,
    bool IsWelcomeBack,
    string Banner,
    string ModelLine,
    bool HintsEnabled);

/// <summary>
///     Pure welcome stage/input projection (ADR-088 S12): computes activation,
///     animation cadence, Kitty ownership, leave/handoff and the input card
///     props from app state and renderer-supplied geometry/focus/clock inputs.
/// </summary>
public static class WelcomeProjection
{
    /// <summary>Scene refresh bucket width in milliseconds (Kitty tile cadence).</summary>
    public const int SceneBucketMs = 33;

    /// <summary>Returns the scene refresh bucket for <paramref name="nowMs" />.</summary>
    public static long SceneBucketOf(long nowMs) => Math.Max(0, nowMs) / SceneBucketMs;

    /// <summary>Projects the welcome semantics for one frame.</summary>
    public static WelcomeStageProjection Project(in WelcomeProjectionInputs inputs)
    {
        WelcomeUiState welcome = inputs.Welcome;
        bool empty = inputs.TimelineEmpty && inputs.ChatLinesEmpty && welcome.SplashEnabled;
        bool active = empty && (inputs.ShellSupportsShell || !inputs.HasActivePanel);
        bool stageActive = active && !(inputs.ShellSupportsShell && inputs.ShellPageActive);
        bool stageAnimating = stageActive && inputs.WindowFocused && !inputs.ReducedMotion;
        bool kittyTilesAvailable = inputs.KittyInlineImage && inputs.ImagesEnabled && !inputs.NonInputOverlay;
        bool kittyOwnsStage = stageAnimating && kittyTilesAvailable;
        long sceneBucket = SceneBucketOf(inputs.NowMs);
        bool frameDue = stageAnimating && (!kittyOwnsStage || sceneBucket != inputs.LastSceneBucket);
        bool leaving = !active && (inputs.ShellModeIsWelcome || welcome.StagePainted);
        bool focused = inputs.WindowFocused && !inputs.NonInputOverlay;
        bool showHints = welcome.HintsEnabled;
        string hints = showHints
            ? inputs.ConnectionBanner ?? WelcomeInputDefaults.Hints
            : string.Empty;
        var input = new WelcomeInputProjection(
            inputs.ComposerText,
            inputs.ComposerCursor,
            WelcomeInputDefaults.Placeholder,
            welcome.ModelLine,
            hints,
            focused,
            stageActive);
        WelcomeTransitionPlan plan = WelcomeTransitionTiming.Plan(
            welcome.Transition,
            inputs.ReducedMotion,
            welcome.TransitionEnabled);
        string wire = WelcomeSceneCatalog.ToWire(welcome.ResolvedScene);
        return new WelcomeStageProjection(
            active,
            stageActive,
            stageAnimating,
            kittyOwnsStage,
            kittyTilesAvailable,
            frameDue,
            leaving,
            sceneBucket,
            welcome.ResolvedScene,
            wire,
            welcome.Backdrop,
            welcome.Effects,
            welcome.Transition,
            plan,
            input,
            welcome.SplashEnabled,
            welcome.StagePainted,
            welcome.IsFirstRun,
            welcome.IsWelcomeBack,
            welcome.Banner,
            welcome.ModelLine,
            showHints);
    }
}
