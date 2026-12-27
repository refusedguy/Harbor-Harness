using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the CellForge REPL's welcome stage state: activation and animation
///     predicates, the welcome-to-workspace transition controller and its
///     geometry, the Kitty tile presenter, and the last painted scene bucket.
///     The frame renderer reads this state and keeps paint, damage, overlay
///     and cursor orchestration.
/// </summary>
internal sealed class ReplWelcomePresenter(CellForgeReplRunner host)
{
    private readonly WelcomeTransitionController _transition = new();
    private readonly WelcomeStageKittyTiles _tiles = new();
    private long _lastSceneBucket = long.MinValue;
    private bool _stagePainted;
    private int _transitionCols = -1;
    private int _transitionRows = -1;

    /// <summary>
    ///     Computes the startup model line, enables the welcome splash and stage,
    ///     seeds the status model before the first frame and hydrates the sidebar
    ///     chrome. The status model seeds assistant bubble headers because the
    ///     bridge reads it.
    /// </summary>
    internal async Task PrepareStartupAsync()
    {
        string model = $"{host.SessionModel.ProviderId}/{host.SessionModel.Model}";
        host.EnableWelcomeSplash($"model: {model}");

        // Sidebar context (sprint UI-V2 P4): session identity + model before
        // the first frame paints; tokens arrive via the pipeline feed per turn.
        // StatusViewModel.Model seeds assistant bubble headers (bridge reads it).
        host._status.Model = model;
        await host.Sessions.SeedWelcomeChromeAsync(model).ConfigureAwait(false);
    }

    private bool Empty =>
        host._timeline.Count == 0
        && host._replStore.State.Chat.Lines.Length == 0
        && host.Screen.Timeline.Welcome.Enabled;

    /// <summary>True while the welcome stage owns the screen.</summary>
    internal bool Active =>
        Empty && (host.Screen.Shell.SupportsShell || !host.Panels.HasActivePanel);

    /// <summary>True while the welcome stage is visible, focused and allowed to animate.</summary>
    internal bool StageAnimating =>
        Active
        && !(host.Screen.Shell.SupportsShell && host.Screen.Shell.PageActive)
        && host._windowFocused
        && !MotionPreference.ReducedMotion;

    /// <summary>True when Kitty bitmap tiles own the stage and only refresh once per scene bucket.</summary>
    internal bool KittyOwnsStage =>
        StageAnimating
        && host._inlineImage == InlineImageKind.KittyApc
        && host.ScreenSession.Images.Enabled
        && !host.Overlays.HasNonInputOverlay();

    /// <summary>True while the welcome-to-workspace reveal is active.</summary>
    internal bool TransitionActive => _transition.IsActive;

    /// <summary>Ease-in-out progress of the active reveal in 0..1.</summary>
    internal float TransitionEasedProgress => _transition.EasedProgress;

    /// <summary>True when the last stage paint produced a visible stage.</summary>
    internal bool StagePainted => _stagePainted;

    private static long SceneBucket(long nowMs) =>
        Math.Max(0, nowMs) / WelcomeStageKittyTiles.RefreshBucketMs;

    /// <summary>
    ///     True when the animating welcome stage owes a frame now. Kitty-owned
    ///     stages only refresh when the scene clock crosses a 33 ms bucket;
    ///     non-Kitty stages animate every due frame.
    /// </summary>
    internal bool IsFrameDue(long nowMs) =>
        StageAnimating
        && (!KittyOwnsStage || SceneBucket(nowMs) != _lastSceneBucket);

    /// <summary>Cancels an active reveal and drops tiles when the terminal resized.</summary>
    internal void CancelTransitionOnResize(int cols, int rows)
    {
        if (_transition.IsActive && (cols != _transitionCols || rows != _transitionRows))
        {
            _transition.Cancel(host.ScreenSession);
            _tiles.Reset();
        }
    }

    /// <summary>True when the screen is leaving the welcome stage this frame.</summary>
    internal bool IsLeaving(bool welcomeActive) =>
        !welcomeActive
        && (host.Screen.Shell.Mode == ChatScreenMode.Welcome || _stagePainted);

    /// <summary>
    ///     Completes the welcome-to-workspace handoff after layout solve: starts
    ///     the reveal when enabled and a stage was painted, otherwise cancels
    ///     any reveal, and drops the stage tile/paint state.
    /// </summary>
    internal void FinishLeavingWelcome(int cols, int rows)
    {
        if (host.WelcomeTransitionEnabled && _stagePainted)
        {
            WelcomeTransitionLayout layout = WelcomeTransitionLayout.From(
                host.Screen, host.Screen.Timeline.Stage.LastLayout);
            _transition.Begin(
                host.ScreenSession,
                layout,
                MotionPreference.ReducedMotion,
                style: host.SettingsFlow.Current.WelcomeTransition);
            if (_transition.IsActive)
            {
                _transitionCols = cols;
                _transitionRows = rows;
            }
        }
        else
        {
            _transition.Cancel(host.ScreenSession);
        }

        _tiles.Reset();
        _stagePainted = false;
    }

    /// <summary>
    ///     Resolves whether the stage is still visible this frame and drops its
    ///     painted/tile state when welcome stays active but a shell page covers
    ///     the main area.
    /// </summary>
    internal bool ResolveStageActive(bool welcomeActive)
    {
        bool stageActive = welcomeActive
            && !(host.Screen.Shell.SupportsShell && host.Screen.Shell.PageActive);
        if (welcomeActive && !stageActive)
        {
            _stagePainted = false;
            _tiles.Reset();
        }

        return stageActive;
    }

    /// <summary>
    ///     Configures the stage from the current settings and legacy splash,
    ///     paints the scene and overlay, places Kitty tiles and records the
    ///     scene bucket.
    /// </summary>
    internal void PaintStage(int cols, int rows, long nowMs, bool overlayUp)
    {
        WelcomeStagePanel stage = host.Screen.Timeline.Stage;
        WelcomeSplashPanel legacy = host.Screen.Timeline.Welcome;
        stage.InputCard.ModelLine = legacy.ModelLine;
        stage.InputCard.Hints = host.SettingsFlow.Current.Hints
            ? host.Connection.BannerText ?? WelcomeInputCard.DefaultHints
            : string.Empty;
        stage.ArtStyle = legacy.ArtStyle;
        stage.SceneId = host.SettingsFlow.ResolvedWelcomeScene;
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(
            host.SettingsFlow.Current.WelcomeEffects,
            MotionPreference.ReducedMotion));

        bool kitty = host._inlineImage == InlineImageKind.KittyApc && host.ScreenSession.Images.Enabled;
        bool kittyTiles = kitty && !overlayUp;
        stage.KittyAvailable = kittyTiles;
        Rect area = host.Screen.Shell.SupportsShell
            ? host.Screen.Shell.ChatRect
            : new Rect(0, 0, cols, rows);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var frame = new WelcomeStageFrame(
            stage.SceneId,
            nowMs,
            MotionPreference.ReducedMotion,
            CellFallbackMode.Quadrant,
            TrueColor: true,
            Focused: host._windowFocused && !overlayUp);
        stage.PaintStage(host.ScreenSession.PaintBuffer, area, frame, host._composer);
        _tiles.Paint(host.ScreenSession.Images, stage, frame, area, kittyTiles);
        _lastSceneBucket = SceneBucket(nowMs);
        _stagePainted = true;
    }
}
