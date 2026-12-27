using Harbor.Ui.App.Overlays;

namespace Harbor.Ui.App.State;

/// <summary>
///     Overlays/toasts slice of the message union (ADR-088 S10). Each message
///     wraps one renderer-neutral overlay message folded by its pure reducer
///     into the matching <see cref="HarborUiState" /> slice.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one semantic overlay-stack message into the shared store.</summary>
    public sealed record Overlay(OverlayMsg Message) : HarborAppMsg;

    /// <summary>Fold one toast-queue message into the shared store.</summary>
    public sealed record Toast(ToastMsg Message) : HarborAppMsg;

    /// <summary>Fold one context-breakdown message into the shared store.</summary>
    public sealed record ContextBreakdown(ContextBreakdownMsg Message) : HarborAppMsg;

    /// <summary>Fold one image-viewer message into the shared store.</summary>
    public sealed record ImageViewer(ImageViewerMsg Message) : HarborAppMsg;

    /// <summary>Fold one file-picker message into the shared store.</summary>
    public sealed record FilePicker(FilePickerMsg Message) : HarborAppMsg;

    /// <summary>Fold one setup-checklist message into the shared store.</summary>
    public sealed record SetupChecklist(SetupChecklistMsg Message) : HarborAppMsg;

    /// <summary>Fold one which-key message into the shared store.</summary>
    public sealed record WhichKey(WhichKeyMsg Message) : HarborAppMsg;
}
