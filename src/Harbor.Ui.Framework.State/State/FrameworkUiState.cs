using System.Collections.Immutable;

namespace Harbor.Ui.Framework.State;

/// <summary>
///     Minimal generic shell state owned by the framework: text input, focus,
///     scroll/viewport geometry, panel layout and the quit flag. Harbor-specific
///     state composes its own slices beside this one.
/// </summary>
public sealed record FrameworkUiState
{
    /// <summary>The shared empty shell.</summary>
    public static readonly FrameworkUiState Empty = new();

    /// <summary>Editable prompt text.</summary>
    public string InputText { get; init; } = string.Empty;

    /// <summary>Id of the region or panel owning the keyboard, or null for the root.</summary>
    public string? FocusedPanelId { get; init; }

    /// <summary>Registered panel ids in registration order.</summary>
    public ImmutableArray<string> PanelOrder { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Per-panel size overrides keyed by panel id.</summary>
    public ImmutableDictionary<string, int> PanelSizes { get; init; }
        = ImmutableDictionary<string, int>.Empty;

    /// <summary>Scroll offset of the default viewport.</summary>
    public int ScrollOffset { get; init; }

    /// <summary>Visible rows of the default viewport.</summary>
    public int ViewportLines { get; init; }

    /// <summary>Measured total rows of the default viewport.</summary>
    public int TotalLines { get; init; }

    /// <summary>Additional viewport scroll triples keyed by viewport name.</summary>
    public ImmutableDictionary<string, (int Offset, int Viewport, int Total)> Viewports { get; init; }
        = ImmutableDictionary<string, (int Offset, int Viewport, int Total)>.Empty;

    /// <summary>Whether the host has been asked to exit.</summary>
    public bool ShouldQuit { get; init; }
}
