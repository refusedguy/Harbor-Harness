using Harbor.Ui.App.Overlays;

namespace Harbor.Ui.App.State;

/// <summary>
///     Grouped overlay-side slices kept under one reference on <see cref="HarborUiState" />
///     so the hot event-fold copy stays small (perf-gate memory ceiling).
/// </summary>
public sealed record OverlaySlicesState
{
    /// <summary>Empty overlay-side slices.</summary>
    public static OverlaySlicesState Empty { get; } = new();

    /// <summary>Semantic overlay stack (active ids, deterministic order, focus).</summary>
    public OverlayUiState Overlays { get; init; } = OverlayUiState.Empty;

    /// <summary>Transient toast queue (active strip, pending backlog, lifetime tick).</summary>
    public ToastUiState Toasts { get; init; } = ToastUiState.Empty;

    /// <summary>Context-window breakdown modal state and snapshot.</summary>
    public ContextBreakdownUiState ContextBreakdown { get; init; } = ContextBreakdownUiState.Empty;

    /// <summary>Fullscreen image viewer open/zoom state.</summary>
    public ImageViewerUiState ImageViewer { get; init; } = ImageViewerUiState.Empty;

    /// <summary>At-mention file picker state (query, results, selection/scroll).</summary>
    public FilePickerUiState FilePicker { get; init; } = FilePickerUiState.Empty;

    /// <summary>Setup-guide checklist visibility and model state.</summary>
    public SetupChecklistUiState SetupChecklist { get; init; } = SetupChecklistUiState.Empty;

    /// <summary>Which-key help overlay state (shown, context, leader rows, pending chord).</summary>
    public WhichKeyUiState WhichKey { get; init; } = WhichKeyUiState.Empty;
}
