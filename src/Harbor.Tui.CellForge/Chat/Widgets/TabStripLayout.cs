using System.Collections.Immutable;
using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Pure tab-strip geometry: the visible fit window, overflow split, title
///     cell budget and trailing chrome positions. The only state held here is
///     the memo of the last plan (#1140), keyed by the strip snapshot and the
///     viewport width; painting, hover and hit-testing stay in
///     <see cref="SessionTabStripPanel" />.
/// </summary>
public sealed class TabStripLayout
{
    /// <summary>Cells for a tab's status dot (colour carries the status; the glyph does not).</summary>
    public const int DotWidth = 1;

    /// <summary>Cells between the leading markers and the title.</summary>
    public const int GapWidth = 1;

    /// <summary>Cells of the pinned marker (only when <see cref="SessionTab.IsPinned" />).</summary>
    public const int PinWidth = 1;

    /// <summary>Cells of the dirty marker (only when <see cref="SessionTab.IsDirty" />).</summary>
    public const int DirtyWidth = 1;

    /// <summary>Padding cells around a tab's text (one left, one right).</summary>
    public const int PadWidth = 2;

    /// <summary>Cells between two adjacent tabs.</summary>
    public const int SeparatorWidth = 1;

    /// <summary>Shortest title the strip will ever draw.</summary>
    public const int MinTitleCells = 1;

    /// <summary>Longest title the strip will draw before the window runs out.</summary>
    public const int MaxTitleCells = 32;

    /// <summary>Cells reserved after the last tab for the gap and new-session button.</summary>
    private const int NewSessionReserve = 2;

    /// <summary>
    ///     Cells the "+N" summary may take: the sign plus the digits of a
    ///     32-bit count.
    /// </summary>
    internal const int OverflowLabelMaxChars = 12;

    // The memoised plan and the inputs it was built from (#1140). The plan is
    // a pure function of (the strip snapshot, the width), and both are stable
    // across the frames of a quiet turn: the strip snapshot is an immutable
    // value the reducer replaces only when a tab really changes.
    private TabStripState? _planStrip;
    private int _planWidth = -1;
    private TabStripPlan _plan = TabStripPlan.Hidden;

    /// <summary>
    ///     Lays <paramref name="strip" /> out for <paramref name="width" />
    ///     columns. Pure: same inputs, same plan, no buffer and no mutation
    ///     beyond the memo.
    /// </summary>
    public TabStripPlan Plan(TabStripState strip, int width)
    {
        var tabs = strip.Tabs;
        if (!strip.ShouldRender || tabs.Length == 0 || width <= 0)
            return TabStripPlan.Hidden;

        // The memo is safe to publish: TabStripPlan.Cells is an
        // ImmutableArray<TabCell>, so the cached plan and a freshly built one
        // are indistinguishable to a reader.
        if (ReferenceEquals(_planStrip, strip) && _planWidth == width)
        {
            return _plan;
        }

        int active = strip.ActiveTabId is { } id ? strip.IndexOf(id) : 0;
        if (active < 0)
            active = 0;

        // Narrowest each tab can be drawn at: status dot, gap, a one-cell title,
        // the two optional markers and the padding around them.
        int[] minima = new int[tabs.Length];
        for (int i = 0; i < tabs.Length; i++)
            minima[i] = DotWidth + GapWidth + PadWidth + MinTitleCells
                        + (tabs[i].IsPinned ? PinWidth : 0)
                        + (tabs[i].HasUnread ? DirtyWidth : 0);

        // Grow a window outwards from the focused tab so it is always inside it,
        // right first then left, alternating: a strip that always shows the tab
        // you are on beats one that always starts at tab 0.
        int lo = active, hi = active;
        int spent = minima[active];
        bool growRight = true;
        while (true)
        {
            // Both sides are tried every step and the preference only breaks
            // ties. Forcing strict alternation would stop the moment one side
            // filled up, which is exactly the case that still has room on the
            // other — the strip would then waste the row it was given.
            bool rightFits = hi + 1 < tabs.Length
                             && spent + SeparatorWidth + minima[hi + 1] + NewSessionReserve <= width;
            bool leftFits = lo > 0
                            && spent + SeparatorWidth + minima[lo - 1] + NewSessionReserve <= width;

            int step;
            if (rightFits && (leftFits == growRight || !leftFits))
                step = 1;
            else if (leftFits)
                step = -1;
            else
                break;

            spent += SeparatorWidth + minima[step > 0 ? hi + 1 : lo - 1];
            if (step > 0)
                hi++;
            else
                lo--;

            growRight = !growRight;
        }

        // The "N more" summary and the "<" hint were not in the growth budget, so
        // shrink until they fit. The focused tab is never dropped, and the side
        // that is farther from it goes first so the scroll tracks the focus.
        //
        // The "+N" summary is measured here, inside the loop, so its buffer is
        // hoisted out: a stack allocation inside a loop is a stack that grows
        // with the loop.
        Span<char> overflowLabel = stackalloc char[OverflowLabelMaxChars];
        int hiddenLeft = lo;
        int hiddenRight = tabs.Length - 1 - hi;
        while (lo < active || hi > active)
        {
            int reserve = MoreLeftCells(hiddenLeft) + OverflowCells(hiddenRight, overflowLabel)
                + NewSessionReserve + (hiddenRight > 0 ? SeparatorWidth : 0);
            if (spent + reserve <= width)
                break;

            if (hi > active && (lo == active || active - lo <= hi - active))
            {
                spent -= SeparatorWidth + minima[hi];
                hi--;
                hiddenRight++;
            }
            else
            {
                spent -= SeparatorWidth + minima[lo];
                lo++;
                hiddenLeft++;
            }
        }

        int moreIndicator = MoreLeftCells(hiddenLeft);
        int overflowCells = OverflowCells(hiddenRight, overflowLabel);
        int overflowGap = hiddenRight > 0 ? SeparatorWidth : 0;
        int available = width - moreIndicator - overflowCells - NewSessionReserve - overflowGap;

        // Hand the slack back as title width, one cell at a time. The focused tab
        // is served first (a focused tab you cannot read is the one failure that
        // matters), then the rest round-robin so no single tab hoards the space.
        int count = hi - lo + 1;
        int[] granted = new int[count];
        for (int i = 0; i < count; i++)
            granted[i] = MinTitleCells;

        int activeSlot = active - lo;
        int slack = available - spent;
        while (slack > 0)
        {
            bool grew = false;

            // The focused tab is served first: an active tab the user cannot read
            // is the one failure that matters.
            if (granted[activeSlot] < MaxTitleCells)
            {
                granted[activeSlot]++;
                slack--;
                grew = true;
            }

            // Then round-robin the rest in tab order, so no single tab hoards
            // the leftover space and the row stays visually even.
            for (int slot = 0; slot < count && slack > 0; slot++)
            {
                if (slot == activeSlot || granted[slot] >= MaxTitleCells)
                    continue;
                granted[slot]++;
                slack--;
                grew = true;
            }

            if (!grew)
                break;
        }

        var cells = ImmutableArray.CreateBuilder<TabCell>(count);
        int x = moreIndicator;
        for (int i = 0; i < count; i++)
        {
            var tab = tabs[lo + i];
            int titleCells = granted[i];
            int cellWidth = minima[lo + i] - MinTitleCells + titleCells;
            cells.Add(new TabCell(
                Index: lo + i,
                Title: Truncate(Clean(tab.Title), titleCells),
                TitleCells: titleCells,
                X: x,
                Width: cellWidth,
                IsActive: lo + i == active,
                HasDirtyMarker: tab.HasUnread,
                HasErrorMarker: tab.HasError,
                HasPinMarker: tab.IsPinned,
                Status: tab.ShortStatus));
            x += cellWidth + SeparatorWidth;
        }

        // The focus is guaranteed a window but not necessarily a whole one, so
        // the trailing chrome is positioned by hand rather than trusted to the
        // cell walk: "+" follows the last visible tab, then "+N" after it.
        // Without the guards a strip narrower than its own chrome would report
        // an x past the row.
        ImmutableArray<TabCell> laidOut = ClampToWidth(cells.ToImmutable(), width);
        int lastEnd = laidOut.Length > 0 ? laidOut[^1].X + laidOut[^1].Width : moreIndicator;
        lastEnd = Math.Min(lastEnd, width);
        int newSessionX = -1;
        int overflowX = -1;
        if (overflowCells > 0)
        {
            int plusX = lastEnd + SeparatorWidth;
            if (plusX + NewSessionReserve - SeparatorWidth + overflowGap + overflowCells <= width)
            {
                newSessionX = plusX;
                overflowX = newSessionX + 1 + overflowGap;
            }
            else if (lastEnd + overflowCells <= width)
            {
                overflowX = lastEnd;
            }
        }
        else
        {
            int plusX = lastEnd + SeparatorWidth;
            if (plusX < width)
                newSessionX = plusX;
        }

        var plan = new TabStripPlan(
            IsVisible: true,
            FirstVisible: lo,
            Cells: laidOut,
            HiddenLeft: hiddenLeft,
            HiddenRight: hiddenRight,
            OverflowX: overflowX,
            MoreLeft: hiddenLeft > 0,
            NewSessionX: newSessionX);

        _planStrip = strip;
        _planWidth = width;
        _plan = plan;
        return plan;
    }

    /// <summary>
    ///     Clamps a laid-out row to <paramref name="width" /> columns. A tab's
    ///     markers and dot are never dropped — only the title shrinks — so the
    ///     leftmost cells of a squeezed strip stay meaningful.
    /// </summary>
    private static ImmutableArray<TabCell> ClampToWidth(ImmutableArray<TabCell> cells, int width)
    {
        if (cells.Length == 0)
            return cells;

        var clamped = cells;
        for (int i = 0; i < clamped.Length; i++)
        {
            var cell = clamped[i];
            // A cell that starts past the row can never be seen, so pin it to the
            // right edge with zero width rather than leaving a negative span.
            int x = Math.Min(cell.X, width);
            int room = Math.Max(0, width - x);
            if (x == cell.X && room >= cell.Width)
                continue;

            int markers = DotWidth + GapWidth
                          + (cell.HasPinMarker ? PinWidth : 0)
                          + (cell.HasDirtyMarker ? DirtyWidth : 0)
                          + PadWidth;
            int titleCells = Math.Clamp(room - markers, 0, cell.TitleCells);
            clamped = clamped.SetItem(
                i,
                cell with
                {
                    X = x,
                    TitleCells = titleCells,
                    Title = Truncate(cell.Title, titleCells),
                    Width = room
                });
        }

        return clamped;
    }

    /// <summary>Cells taken by the "+N" summary, or 0 when everything fits.</summary>
    private static int OverflowCells(int hidden, Span<char> into)
    {
        if (hidden <= 0)
        {
            return 0;
        }

        return 1 + FormatOverflowLabel(hidden, into);
    }

    /// <summary>
    ///     Writes the "+N" summary into <paramref name="into" /> and returns its
    ///     length. The digits are written by hand: <c>int.ToString</c>
    ///     allocates a string, and the summary is painted on every frame that
    ///     hides tabs.
    /// </summary>
    internal static int FormatOverflowLabel(int hidden, Span<char> into)
    {
        if (hidden <= 0)
        {
            return 0;
        }

        into[0] = '+';

        // The digits, most significant first: count them, then write them back.
        int digits = 1;
        for (int probe = hidden; probe >= 10; probe /= 10)
        {
            digits++;
        }

        for (int i = digits - 1; i >= 0; i--)
        {
            into[1 + i] = (char)('0' + (hidden % 10));
            hidden /= 10;
        }

        return 1 + digits;
    }

    /// <summary>Cells taken by the "&lt;" hint, or 0 when nothing is hidden left.</summary>
    private static int MoreLeftCells(int hidden) => hidden > 0 ? 1 : 0;

    /// <summary>
    ///     Drops control characters and collapses newlines so a multi-line
    ///     session title cannot break the single-row strip. Also trims, because a
    ///     stray leading space would otherwise eat a cell of a narrow tab.
    /// </summary>
    internal static string Clean(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "session";

        var sb = new StringBuilder(title.Length);
        bool lastWasSpace = true; // trims the left edge
        for (int i = 0; i < title.Length; i++)
        {
            char c = title[i];
            if (char.IsControl(c))
            {
                sb.Append(' ');
                lastWasSpace = true;
                continue;
            }

            if (c == ' ')
            {
                if (lastWasSpace)
                    continue;
                lastWasSpace = true;
            }
            else
            {
                lastWasSpace = false;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().TrimEnd();
        return cleaned.Length == 0 ? "session" : cleaned;
    }

    /// <summary>
    ///     Truncates to <paramref name="cells" /> display columns, never splitting
    ///     a wide glyph and never returning more cells than asked for — the
    ///     invariant that keeps the strip from painting over its neighbour.
    /// </summary>
    internal static string Truncate(string text, int cells) =>
        UnicodeTruncation.Truncate(text, cells, string.Empty);
}
