using System.Collections.Immutable;
using Harbor.Ui.Framework.Panels;

namespace Harbor.Ui.Framework.State;

/// <summary>
///     Minimal generic shell state owned by the framework: text input, focus,
///     scroll/viewport geometry, panel layout and the quit flag. Harbor-specific
///     state composes its own slices beside this one.
/// </summary>
public sealed record FrameworkUiState
{
    /// <summary>Logical viewport addressed by scroll messages that do not name one explicitly.</summary>
    public const string DefaultViewport = "chat";

    /// <summary>The shared empty shell.</summary>
    public static readonly FrameworkUiState Empty = new();

    /// <summary>Editable prompt text.</summary>
    public string InputText { get; init; } = string.Empty;

    /// <summary>Id of the region or panel owning the keyboard, or null for the root.</summary>
    public string? FocusedPanelId { get; init; }

    /// <summary>Registered panel ids in registration order.</summary>
    public ImmutableArray<string> PanelOrder { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Per-panel runtime visibility and focus state keyed by panel id.</summary>
    public ImmutableDictionary<string, TuiPanelState> PanelStates { get; init; }
        = ImmutableDictionary<string, TuiPanelState>.Empty;

    /// <summary>Per-panel size overrides keyed by panel id.</summary>
    public ImmutableDictionary<string, int> PanelSizes { get; init; }
        = ImmutableDictionary<string, int>.Empty;

    /// <summary>
    ///     Scroll state of additional logical viewports keyed by name (#2357):
    ///     one entry owns the offset and measured geometry of exactly one
    ///     viewport, so two virtualized regions neither share an offset nor
    ///     overwrite each other's scrollbar thumb (hit) range. The
    ///     <see cref="DefaultViewport"/> keeps its scalar fields below.
    /// </summary>
    public ImmutableDictionary<string, (int Offset, int Viewport, int Total)> Viewports { get; init; }
        = ImmutableDictionary<string, (int Offset, int Viewport, int Total)>.Empty;

    /// <summary>
    ///     History scroll-back offset (0 = pinned to newest line, grows toward the
    ///     top). Clamped to <c>TotalLines - ViewportLines</c> by the reducer.
    /// </summary>
    public int ScrollOffset { get; init; }

    /// <summary>Number of history rows currently visible (reported by the renderer).</summary>
    public int ViewportLines { get; init; }

    /// <summary>Total number of wrapped history rows (reported by the renderer).</summary>
    public int TotalLines { get; init; }

    /// <summary>How far the history is scrolled, as a percentage (0 = bottom/live, 100 = top).</summary>
    public int ScrollPercent
    {
        get
        {
            int max = Math.Max(0, TotalLines - ViewportLines);
            if (max == 0) return 0;
            // ScrollOffset is rows lifted from the tail (0 = bottom).
            return (int)Math.Round(100.0 * ScrollOffset / max);
        }
    }

    /// <summary>Whether the host has been asked to exit.</summary>
    public bool ShouldQuit { get; init; }

    /// <summary>Resolve a viewport name; null/empty addresses the default viewport.</summary>
    private static string ViewportKey(string? viewportName)
        => string.IsNullOrEmpty(viewportName) ? DefaultViewport : viewportName;

    private bool IsDefault(string? viewportName) => ViewportKey(viewportName) == DefaultViewport;

    /// <summary>
    ///     The complete scroll triple for <paramref name="viewportName"/>. A
    ///     missing named key is the honest "nothing measured yet" state: zeros.
    /// </summary>
    public (int Offset, int Viewport, int Total) ScrollOf(string? viewportName)
        => IsDefault(viewportName)
            ? (ScrollOffset, ViewportLines, TotalLines)
            : Viewports.TryGetValue(ViewportKey(viewportName), out var s) ? s : (0, 0, 0);

    /// <summary>Set the visible-row count of one viewport, touching no other viewport.</summary>
    public FrameworkUiState SetViewportLines(string? viewportName, int lines)
    {
        if (IsDefault(viewportName)) return this with { ViewportLines = lines };
        var s = ScrollOf(viewportName);
        return this with
        {
            Viewports = Viewports.SetItem(ViewportKey(viewportName), (s.Offset, lines, s.Total))
        };
    }

    /// <summary>Set the measured total of one viewport, touching no other viewport.</summary>
    public FrameworkUiState SetTotalLines(string? viewportName, int total)
    {
        if (IsDefault(viewportName)) return this with { TotalLines = total };
        var s = ScrollOf(viewportName);
        return this with
        {
            Viewports = Viewports.SetItem(ViewportKey(viewportName), (s.Offset, s.Viewport, total))
        };
    }

    /// <summary>Pin one viewport to its live tail, touching no other viewport.</summary>
    public FrameworkUiState ResetScrollToTail(string? viewportName)
    {
        if (IsDefault(viewportName)) return this with { ScrollOffset = 0 };
        var s = ScrollOf(viewportName);
        return this with
        {
            Viewports = Viewports.SetItem(ViewportKey(viewportName), (0, s.Viewport, s.Total))
        };
    }

    /// <summary>Clamp one viewport's offset to a host-measured maximum.</summary>
    public FrameworkUiState ClampScroll(string? viewportName, int maxScroll)
    {
        if (IsDefault(viewportName))
            return this with { ScrollOffset = Math.Clamp(ScrollOffset, 0, Math.Max(0, maxScroll)) };
        var s = ScrollOf(viewportName);
        int clamped = Math.Clamp(s.Offset, 0, Math.Max(0, maxScroll));
        return this with
        {
            Viewports = Viewports.SetItem(ViewportKey(viewportName), (clamped, s.Viewport, s.Total))
        };
    }

    /// <summary>Return a snapshot with one viewport's offset clamped to its own measured range.</summary>
    public FrameworkUiState SetScroll(string? viewportName, int offset)
    {
        if (IsDefault(viewportName)) return SetScroll(offset);
        var s = ScrollOf(viewportName);
        int max = Math.Max(0, s.Total - s.Viewport);
        int clamped = Math.Clamp(offset, 0, max);
        return clamped == s.Offset ? this : this with
        {
            Viewports = Viewports.SetItem(ViewportKey(viewportName), (clamped, s.Viewport, s.Total))
        };
    }

    /// <summary>Return a snapshot with the default viewport's offset clamped to valid range.</summary>
    public FrameworkUiState SetScroll(int offset)
    {
        int max = Math.Max(0, TotalLines - ViewportLines);
        int clamped = Math.Clamp(offset, 0, max);
        return clamped == ScrollOffset ? this : this with { ScrollOffset = clamped };
    }
}
