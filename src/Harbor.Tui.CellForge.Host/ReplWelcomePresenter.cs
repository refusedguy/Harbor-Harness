using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Welcome;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Thin CellForge adapter over the app-owned welcome slice (ADR-088 S12):
///     reads the cached welcome projection, owns the renderer-only transition
///     crossfade/geometry and Kitty tile presenter, and paints the stage. The
///     welcome semantics live in <see cref="HarborUiState.Welcome" />.
/// </summary>
internal sealed class ReplWelcomePresenter(CellForgeReplRunner host)
{
    private readonly WelcomeTransitionController _transition = new();
    private readonly WelcomeStageKittyTiles _tiles = new();
    private readonly WelcomeProjectionCache _projectionCache = new();
    private long _lastSceneBucket = long.MinValue;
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

    private WelcomeProjectionInputs Inputs(long nowMs, bool nonInputOverlay)
    {
        HarborUiState state = host._replStore.State;
        return new WelcomeProjectionInputs(
            Revision: host._replStore.Revision,
            Cols: host.ScreenSession.CurrentCols,
            Rows: host.ScreenSession.CurrentRows,
            Welcome: state.Welcome,
            ComposerText: state.Composer.Draft,
            ComposerCursor: state.Composer.Cursor,
            TimelineEmpty: host._timeline.Count == 0,
            ChatLinesEmpty: state.Chat.Lines.Length == 0,
            ShellSupportsShell: host.Screen.Shell.SupportsShell,
            HasActivePanel: host.Panels.HasActivePanel,
            ShellPageActive: host.Screen.Shell.PageActive,
            ShellModeIsWelcome: host.Screen.Shell.Mode == ChatScreenMode.Welcome,
            WindowFocused: host._windowFocused,
            ReducedMotion: MotionPreference.ReducedMotion,
            KittyInlineImage: host._inlineImage == InlineImageKind.KittyApc,
            ImagesEnabled: host.ScreenSession.Images.Enabled,
            NonInputOverlay: nonInputOverlay,
            ConnectionBanner: host.Connection.BannerText,
            NowMs: nowMs,
            LastSceneBucket: _lastSceneBucket);
    }

    private WelcomeStageProjection Project(long nowMs, bool? nonInputOverlay = null) =>
        _projectionCache.Project(Inputs(nowMs, nonInputOverlay ?? host.Overlays.HasNonInputOverlay()));

    /// <summary>True while the welcome stage owns the screen.</summary>
    internal bool Active => Project(0).Active;

    /// <summary>True while the welcome stage is visible, focused and allowed to animate.</summary>
    internal bool StageAnimating => Project(0).StageAnimating;

    /// <summary>True when Kitty bitmap tiles own the stage and only refresh once per scene bucket.</summary>
    internal bool KittyOwnsStage => Project(0).KittyOwnsStage;

    /// <summary>True while the welcome-to-workspace reveal is active.</summary>
    internal bool TransitionActive => _transition.IsActive;

    /// <summary>Ease-in-out progress of the active reveal in 0..1.</summary>
    internal float TransitionEasedProgress => _transition.EasedProgress;

    /// <summary>True when the last stage paint produced a visible stage.</summary>
    internal bool StagePainted => host.WelcomeController.State.StagePainted;

    /// <summary>
    ///     True when the animating welcome stage owes a frame now. Kitty-owned
    ///     stages only refresh when the scene clock crosses a 33 ms bucket;
    ///     non-Kitty stages animate every due frame.
    /// </summary>
    internal bool IsFrameDue(long nowMs) => Project(nowMs).FrameDue;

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
        && (host.Screen.Shell.Mode == ChatScreenMode.Welcome || StagePainted);

    /// <summary>
    ///     Completes the welcome-to-workspace handoff after layout solve: starts
    ///     the reveal when enabled and a stage was painted, otherwise cancels
    ///     any reveal, and drops the stage tile/paint state.
    /// </summary>
    internal void FinishLeavingWelcome(int cols, int rows)
    {
        WelcomeUiState welcome = host.WelcomeController.State;
        WelcomeTransitionPlan plan = WelcomeTransitionTiming.Plan(
            welcome.Transition,
            MotionPreference.ReducedMotion,
            welcome.TransitionEnabled);
        if (plan.Enabled && welcome.StagePainted)
        {
            WelcomeTransitionLayout layout = WelcomeTransitionLayout.From(
                host.Screen, host.Screen.Timeline.Stage.LastLayout);
            _transition.Begin(host.ScreenSession, layout, plan);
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
        host.WelcomeController.SetStagePainted(false);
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
            host.WelcomeController.SetStagePainted(false);
            _tiles.Reset();
        }

        return stageActive;
    }

    /// <summary>
    ///     Configures the stage from the projected welcome state, paints the
    ///     scene and overlay, places Kitty tiles and records the scene bucket.
    /// </summary>
    internal void PaintStage(int cols, int rows, long nowMs, bool overlayUp)
    {
        WelcomeStagePanel stage = host.Screen.Timeline.Stage;
        WelcomeSplashPanel legacy = host.Screen.Timeline.Welcome;
        WelcomeStageProjection projection = Project(nowMs, overlayUp);
        WelcomeSceneId sceneId = WelcomeSceneIds.ToSceneId(projection.Scene);
        stage.ArtStyle = legacy.ArtStyle;
        stage.SceneId = sceneId;
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(
            projection.Effects,
            MotionPreference.ReducedMotion));

        bool kittyTiles = projection.KittyTilesAvailable;
        stage.KittyAvailable = kittyTiles;
        Rect area = host.Screen.Shell.SupportsShell
            ? host.Screen.Shell.ChatRect
            : new Rect(0, 0, cols, rows);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var frame = new WelcomeStageFrame(
            sceneId,
            nowMs,
            MotionPreference.ReducedMotion,
            CellFallbackMode.Quadrant,
            TrueColor: true);
        stage.PaintStage(host.ScreenSession.PaintBuffer, area, frame, host._composer, projection.Input);
        _tiles.Paint(host.ScreenSession.Images, stage, frame, area, kittyTiles);
        _lastSceneBucket = projection.SceneBucket;
        host.WelcomeController.SetStagePainted(true);
    }
}
