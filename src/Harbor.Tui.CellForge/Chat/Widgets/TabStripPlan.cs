using System.Collections.Immutable;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     One tab as the strip will actually paint it: an index into
///     <see cref="TabStripState.Tabs" /> plus the cells it was given.
/// </summary>
/// <param name="Index">Position in tab order — the strip's own identity for the tab.</param>
/// <param name="Title">Sanitised title, already truncated to <paramref name="TitleCells" />.</param>
/// <param name="TitleCells">Cells granted to <paramref name="Title" /> (always >= 1 when rendered).</param>
/// <param name="X">Left cell, absolute (viewport) column.</param>
/// <param name="Width">Total cells reserved: dot + gap + title + markers + padding.</param>
/// <param name="IsActive">Whether this is the focused tab (drives the underline and the style).</param>
/// <param name="HasDirtyMarker">Draw the "uncommitted work" marker after the title.</param>
/// <param name="HasErrorMarker">The unread signal is a failure: the marker paints error, not amber (#1173).</param>
/// <param name="HasPinMarker">Draw the pinned marker before the status dot.</param>
/// <param name="Status">Short status text driving the dot colour (never painted verbatim).</param>
public readonly record struct TabCell(
    int Index,
    string Title,
    int TitleCells,
    int X,
    int Width,
    bool IsActive,
    bool HasDirtyMarker,
    bool HasErrorMarker,
    bool HasPinMarker,
    string Status)
{
    /// <summary>Left cell of the title text (after pin marker, dot and gap).</summary>
    public int TitleX =>
        X + TabStripLayout.PinWidth + TabStripLayout.DotWidth + TabStripLayout.GapWidth;

    /// <summary>Rightmost cell of the tab, where the close glyph paints when it fits.</summary>
    public int CloseX => Width > 0 ? X + Width - 1 : -1;

    /// <summary>True when the tab has a free trailing cell after its title and markers.</summary>
    public bool HasCloseGlyph =>
        CloseX >= 0
        && CloseX >= TitleX + TitleCells + (HasDirtyMarker ? TabStripLayout.DirtyWidth : 0);
}

/// <summary>
///     Immutable result of laying the strip out for one viewport width: which
///     tabs are visible, where each one starts, and how many are off-screen.
///     Pure — no buffer access, no state — so the geometry is testable on its own
///     and the painter stays a dumb writer of this plan.
/// </summary>
/// <param name="IsVisible">False when the strip must not paint at all (see <see cref="TabStripState.ShouldRender" />).</param>
/// <param name="FirstVisible">Index of the leftmost visible tab.</param>
/// <param name="Cells">Visible tabs, left to right, each with its absolute x.</param>
/// <param name="HiddenLeft">Tabs scrolled off the left edge.</param>
/// <param name="HiddenRight">Tabs scrolled off the right edge.</param>
/// <param name="OverflowX">Absolute x of the trailing <c>+N</c> indicator, or -1 when there is none.</param>
/// <param name="MoreLeft">Whether tabs are hidden left of the window (drives the <c>&lt;</c> hint).</param>
/// <param name="NewSessionX">Strip-relative x of the trailing <c>+</c> new-session button, or -1 when it does not fit.</param>
public readonly record struct TabStripPlan(
    bool IsVisible,
    int FirstVisible,
    ImmutableArray<TabCell> Cells,
    int HiddenLeft,
    int HiddenRight,
    int OverflowX,
    bool MoreLeft,
    int NewSessionX = -1)
{
    /// <summary>Empty plan: nothing to paint.</summary>
    public static readonly TabStripPlan Hidden = new(false, 0, ImmutableArray<TabCell>.Empty, 0, 0, -1, false);

    /// <summary>How many tabs the window could not show, from either side.</summary>
    public int HiddenTotal => HiddenLeft + HiddenRight;
}
