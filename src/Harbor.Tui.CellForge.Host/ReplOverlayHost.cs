using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the CellForge REPL's host-side overlay controllers: lazy creation of
///     the provider auth, file picker, queued dock, model picker, session picker
///     and context breakdown owners, the shared non-input/mouse modal-barrier
///     visibility predicates, and the ordered overlay-stack sync.
/// </summary>
internal sealed class ReplOverlayHost(CellForgeReplRunner host)
{
    private CellForgeProviderAuthController? _providerAuth;
    private ReplFilePickerController? _filePicker;
    private ReplQueuedDockController? _queuedDock;
    private ReplModelPickerController? _modelPicker;
    private ReplSessionPickerController? _sessionPicker;
    private ReplContextBreakdownController? _contextBreakdown;

    /// <summary>Provider auth modal controller (<c>/providers</c>, <c>/auth set</c>).</summary>
    internal CellForgeProviderAuthController ProviderAuth =>
        _providerAuth ??= new CellForgeProviderAuthController(host);

    /// <summary>At-mention file picker controller.</summary>
    internal ReplFilePickerController FilePicker =>
        _filePicker ??= new ReplFilePickerController(host);

    /// <summary>Queued-prompt dock controller.</summary>
    internal ReplQueuedDockController QueuedDock =>
        _queuedDock ??= new ReplQueuedDockController(host);

    /// <summary>Unified model picker controller.</summary>
    internal ReplModelPickerController ModelPicker =>
        _modelPicker ??= new ReplModelPickerController(host);

    /// <summary>Grouped session picker controller.</summary>
    internal ReplSessionPickerController SessionPicker =>
        _sessionPicker ??= new ReplSessionPickerController(host);

    /// <summary>Context-window breakdown controller.</summary>
    internal ReplContextBreakdownController ContextBreakdown =>
        _contextBreakdown ??= new ReplContextBreakdownController(host);

    internal void SetShowHints(bool showHints)
    {
        _modelPicker?.SetShowHints(showHints);
        _sessionPicker?.SetShowHints(showHints);
        _providerAuth?.SetShowHints(showHints);
    }

    internal void CloseProviderAuthIfVisible() =>
        _providerAuth?.CloseIfVisible();

    /// <summary>
    ///     True while any overlay that owns the screen is up, so the cursor parks
    ///     and the welcome stage yields to the modal. Includes the overlay stack's
    ///     own modal barrier.
    /// </summary>
    internal bool HasNonInputOverlay() =>
        host.FloatingTerminal.IsAttached
        || host.Sheet.IsOpen
        || host.Screen.Markup.Visible
        || host.Images.Visible
        || host.Onboarding.Active
        || host._palette.State.Visible
        || host.Screen.SetupChecklist.Visible
        || host.Screen.Dialog.Visible
        || host.SettingsFlow.Window.Visible
        || ModelPicker.Visible
        || ProviderAuth.Visible
        || SessionPicker.Visible
        || QueuedDock.IsOpen
        || ContextBreakdown.Visible
        || FilePicker.Visible
        || host.Tabs.ContextMenu.Visible
        || host.Screen.Tree.Overlays.HasModalBarrier;

    /// <summary>
    ///     True while any overlay barrier is up, so pointer input in the mouse
    ///     branches is an explicit no-op instead of reaching panels beneath.
    /// </summary>
    internal bool HasModalBarrierForMouse() =>
        host.FloatingTerminal.IsAttached
        || host.Sheet.IsOpen
        || host.Annotate.MarkupOpen
        || host.Images.Visible
        || host.Onboarding.Active
        || host._palette.State.Visible
        || host.Screen.SetupChecklist.Visible
        || host.Screen.Dialog.Visible
        || host.SettingsFlow.Window.Visible
        || ModelPicker.Visible
        || ProviderAuth.Visible
        || SessionPicker.Visible
        || QueuedDock.IsOpen
        || ContextBreakdown.Visible
        || FilePicker.Visible
        || host.Tabs.ContextMenu.Visible;

    /// <summary>
    ///     Syncs host-owned overlay layers onto the screen's overlay stack in a
    ///     fixed order (provider auth, settings, model picker, session picker,
    ///     queued dock, context breakdown, file picker, tab context menu).
    ///     Drains queued provider-auth updates first.
    /// </summary>
    internal void Sync(Rect viewport, Rect fullViewport)
    {
        _providerAuth?.DrainPendingUpdates();

        if (ProviderAuth.Visible)
        {
            ProviderAuth.Layer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(ProviderAuth.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(ProviderAuthOverlayLayer.LayerId);
        }

        if (host.SettingsFlow.Window.Visible)
        {
            // Settings dims the entire terminal (sidebar + dock included) and
            // stays centered on the full viewport, like a modal command palette.
            host.SettingsFlow.Layer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.SettingsFlow.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(SettingsWindowLayer.LayerId);
        }

        if (ModelPicker.Visible)
        {
            ModelPicker.Layer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(ModelPicker.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(ModelPickerOverlayLayer.LayerId);
        }

        if (SessionPicker.Visible)
        {
            SessionPicker.Layer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(SessionPicker.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(SessionPickerOverlayLayer.LayerId);
        }

        if (QueuedDock.IsOpen)
        {
            QueuedDock.Dock.Layer.Sync(viewport);
            host.Screen.Tree.Overlays.Push(QueuedDock.Dock.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(QueuedPromptDockLayer.LayerId);
        }

        if (ContextBreakdown.Visible)
        {
            ContextBreakdown.Layer.Sync(viewport);
            host.Screen.Tree.Overlays.Push(ContextBreakdown.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(ContextBreakdownLayer.LayerId);
        }

        if (FilePicker.Visible)
        {
            FilePicker.Layer.Sync(viewport);
            host.Screen.Tree.Overlays.Push(FilePicker.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(FilePickerOverlayLayer.LayerId);
        }

        if (host.Tabs.ContextMenu.Visible)
        {
            host.Tabs.ContextMenuLayer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.Tabs.ContextMenuLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(TabContextMenuLayer.LayerId);
        }
    }
}
