namespace Harbor.Ui.App.Overlays;

/// <summary>
///     Renderer-neutral fullscreen image viewer state (ADR-088 S10): open flag
///     and clamped zoom. The CellForge overlay keeps the decoded image block,
///     graphics sink, paint and case movement local.
/// </summary>
public sealed record ImageViewerUiState(bool IsOpen, int Zoom)
{
    /// <summary>Lower zoom clamp (percent of the block's fitted size).</summary>
    public const int MinZoom = 25;

    /// <summary>Upper zoom clamp (percent of the block's fitted size).</summary>
    public const int MaxZoom = 400;

    /// <summary>Zoom applied per <c>+</c>/<c>-</c> press (percentage points).</summary>
    public const int ZoomStep = 25;

    /// <summary>Closed viewer at 100% zoom.</summary>
    public static readonly ImageViewerUiState Empty = new(false, 100);
}

/// <summary>Messages folded into <see cref="ImageViewerUiState" />.</summary>
public abstract record ImageViewerMsg
{
    /// <summary>Open the viewer and reset zoom to 100%.</summary>
    public sealed record Open : ImageViewerMsg;

    /// <summary>Close the viewer and reset zoom.</summary>
    public sealed record Close : ImageViewerMsg;

    /// <summary>Zoom in one step.</summary>
    public sealed record ZoomIn : ImageViewerMsg;

    /// <summary>Zoom out one step.</summary>
    public sealed record ZoomOut : ImageViewerMsg;
}

/// <summary>Pure image-viewer transitions.</summary>
public static class ImageViewerReducer
{
    /// <summary>Fold one image-viewer message into the immutable state.</summary>
    public static ImageViewerUiState Reduce(ImageViewerUiState state, ImageViewerMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            ImageViewerMsg.Open => state with { IsOpen = true, Zoom = 100 },
            ImageViewerMsg.Close => state with { IsOpen = false, Zoom = 100 },
            ImageViewerMsg.ZoomIn => state with
            {
                Zoom = Math.Clamp(state.Zoom + ImageViewerUiState.ZoomStep, ImageViewerUiState.MinZoom, ImageViewerUiState.MaxZoom),
            },
            ImageViewerMsg.ZoomOut => state with
            {
                Zoom = Math.Clamp(state.Zoom - ImageViewerUiState.ZoomStep, ImageViewerUiState.MinZoom, ImageViewerUiState.MaxZoom),
            },
            _ => state,
        };
    }
}
