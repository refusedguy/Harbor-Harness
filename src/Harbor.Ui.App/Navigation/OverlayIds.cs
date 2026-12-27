namespace Harbor.Ui.App.Navigation;

/// <summary>
///     Canonical overlay identifiers passed to <see cref="IShellChrome.OpenOverlay" />
///     / <see cref="IShellChrome.CloseOverlay" /> and registered in the overlay
///     controller. String literals here were a typo away from a silently dead
///     button (33+ scattered copies) — always reference these constants so a
///     rename or typo stops compiling.
/// </summary>
public static class OverlayIds
{
    /// <summary>Command palette (Ctrl+K).</summary>
    public const string Palette = "palette";

    /// <summary>Settings modal.</summary>
    public const string Settings = "settings";

    /// <summary>Diff viewer.</summary>
    public const string Diff = "diff";

    /// <summary>Token usage breakdown.</summary>
    public const string TokenUsage = "tokenUsage";

    /// <summary>Provider browser.</summary>
    public const string ProviderBrowser = "providerBrowser";

    /// <summary>Model picker flyout.</summary>
    public const string ModelPicker = "modelPicker";

    /// <summary>Sessions list flyout.</summary>
    public const string SessionsFlyout = "sessionsFlyout";

    /// <summary>Running sub-agents panel (opencode Subagents-overlay equivalent, read-only).</summary>
    public const string Subagents = "subagents";

    /// <summary>Focus-session overlay.</summary>
    public const string FocusSession = "focusSession";

    /// <summary>Context-window breakdown modal (<c>/context</c>).</summary>
    public const string ContextBreakdown = "context";

    /// <summary>At-mention file picker overlay.</summary>
    public const string FilePicker = "file-picker";

    /// <summary>Setup-guide checklist modal.</summary>
    public const string SetupChecklist = "setup-checklist";

    /// <summary>Fullscreen image zoom viewer.</summary>
    public const string ImageViewer = "image-viewer";

    /// <summary>Screenshot-markup overlay.</summary>
    public const string Markup = "markup";

    /// <summary>Floating terminal pane.</summary>
    public const string FloatingTerminal = "floating-terminal";

    /// <summary>Edge-anchored sheet overlay.</summary>
    public const string Sheet = "sheet";

    /// <summary>Which-key help overlay.</summary>
    public const string WhichKey = "whichkey";

    /// <summary>Transient toast strip.</summary>
    public const string Toast = "toast";

    /// <summary>Modal dialog layer.</summary>
    public const string Dialog = "dialog";
}
