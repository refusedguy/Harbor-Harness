using System;

namespace Harbor.Ui.App.Welcome;

/// <summary>
///     Single-slot memo for <see cref="WelcomeProjection.Project" /> (ADR-088
///     S12). The projected welcome semantics are a pure function of the welcome
///     slice, the composer draft/cursor, store revision, viewport geometry,
///     renderer focus/motion/overlay/Kitty inputs, connection banner and clock
///     bucket. Reuses the previous projection while every key matches so steady
///     frames do no string/projection work. Not thread-safe: the render thread
///     owns the cache.
/// </summary>
public sealed class WelcomeProjectionCache
{
    private bool _has;
    private long _revision;
    private int _cols;
    private int _rows;
    private WelcomeUiState? _welcome;
    private string _composerText = string.Empty;
    private int _composerCursor;
    private bool _timelineEmpty;
    private bool _chatLinesEmpty;
    private bool _shellSupportsShell;
    private bool _hasActivePanel;
    private bool _shellPageActive;
    private bool _shellModeIsWelcome;
    private bool _windowFocused;
    private bool _reducedMotion;
    private bool _kittyInlineImage;
    private bool _imagesEnabled;
    private bool _nonInputOverlay;
    private string? _connectionBanner;
    private long _sceneBucket;
    private long _lastSceneBucket;
    private WelcomeStageProjection _projection;

    /// <summary>Projections actually computed (cache misses) since construction.</summary>
    public int MissCount { get; private set; }

    /// <summary>Returns the cached projection when every key input matches, otherwise recomputes it.</summary>
    public WelcomeStageProjection Project(in WelcomeProjectionInputs inputs)
    {
        long sceneBucket = WelcomeProjection.SceneBucketOf(inputs.NowMs);
        if (_has
            && _revision == inputs.Revision
            && _cols == inputs.Cols
            && _rows == inputs.Rows
            && Equals(_welcome, inputs.Welcome)
            && string.Equals(_composerText, inputs.ComposerText, StringComparison.Ordinal)
            && _composerCursor == inputs.ComposerCursor
            && _timelineEmpty == inputs.TimelineEmpty
            && _chatLinesEmpty == inputs.ChatLinesEmpty
            && _shellSupportsShell == inputs.ShellSupportsShell
            && _hasActivePanel == inputs.HasActivePanel
            && _shellPageActive == inputs.ShellPageActive
            && _shellModeIsWelcome == inputs.ShellModeIsWelcome
            && _windowFocused == inputs.WindowFocused
            && _reducedMotion == inputs.ReducedMotion
            && _kittyInlineImage == inputs.KittyInlineImage
            && _imagesEnabled == inputs.ImagesEnabled
            && _nonInputOverlay == inputs.NonInputOverlay
            && string.Equals(_connectionBanner, inputs.ConnectionBanner, StringComparison.Ordinal)
            && _sceneBucket == sceneBucket
            && _lastSceneBucket == inputs.LastSceneBucket)
        {
            return _projection;
        }

        MissCount++;
        _projection = WelcomeProjection.Project(inputs);
        _has = true;
        _revision = inputs.Revision;
        _cols = inputs.Cols;
        _rows = inputs.Rows;
        _welcome = inputs.Welcome;
        _composerText = inputs.ComposerText;
        _composerCursor = inputs.ComposerCursor;
        _timelineEmpty = inputs.TimelineEmpty;
        _chatLinesEmpty = inputs.ChatLinesEmpty;
        _shellSupportsShell = inputs.ShellSupportsShell;
        _hasActivePanel = inputs.HasActivePanel;
        _shellPageActive = inputs.ShellPageActive;
        _shellModeIsWelcome = inputs.ShellModeIsWelcome;
        _windowFocused = inputs.WindowFocused;
        _reducedMotion = inputs.ReducedMotion;
        _kittyInlineImage = inputs.KittyInlineImage;
        _imagesEnabled = inputs.ImagesEnabled;
        _nonInputOverlay = inputs.NonInputOverlay;
        _connectionBanner = inputs.ConnectionBanner;
        _sceneBucket = sceneBucket;
        _lastSceneBucket = inputs.LastSceneBucket;
        return _projection;
    }
}
