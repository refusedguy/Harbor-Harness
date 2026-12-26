using System.Collections.Generic;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Panels;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>How sessions are presented by the shell chrome.</summary>
public enum ShellSessionsStyle : byte
{
    /// <summary>Vertical list in the expanded left sidebar.</summary>
    List = 0,

    /// <summary>Compact single-line strip on top (L2).</summary>
    Strip = 1,

    /// <summary>Sessions live behind the picker/header buttons (L4).</summary>
    Overlay = 2,
}

/// <summary>Where shell panels open.</summary>
public enum ShellPanelsPlacement : byte
{
    /// <summary>Legacy alias for <see cref="Dock" />; kept readable from old configs.</summary>
    Auto = 0,

    /// <summary>Legacy wire name for <see cref="Dock" />.</summary>
    Sidebar = Auto,

    /// <summary>Explicit right dock at every viewport width (never switches to page on resize).</summary>
    Dock = 1,

    /// <summary>Explicit full page replacing the main area.</summary>
    Page = 2,
}

/// <summary>
/// Configuration snapshot for the W16 shell chrome. Derived from the persisted
/// sidebar/preset fields, but kept as one immutable value the screen can apply
/// live without rebuilding panels.
/// </summary>
public sealed record ShellChromeConfig(
    SidebarMode Mode = SidebarMode.Always,
    SidebarSide Side = SidebarSide.Left,
    int Width = 28,
    ShellSessionsStyle Sessions = ShellSessionsStyle.List,
    ShellPanelsPlacement Panels = ShellPanelsPlacement.Sidebar)
{
    /// <summary>Sidebar width floor (columns) in the W16 shell.</summary>
    public const int MinWidth = 22;

    /// <summary>Sidebar width ceiling (columns) in the W16 shell.</summary>
    public const int MaxWidth = 40;

    /// <summary>Default expanded sidebar width (L1).</summary>
    public const int DefaultWidth = 28;

    /// <summary>Icon-only rail width (L3 / collapsed L1).</summary>
    public const int RailWidth = 5;

    /// <summary>Panel dock width floor (columns) when resized by drag or config.</summary>
    public const int MinPanelWidth = 22;

    /// <summary>Panel dock width ceiling (columns) when resized by drag or config.</summary>
    public const int MaxPanelWidth = 80;

    /// <summary>Chat columns kept free when a panel dock or sidebar expands.</summary>
    public const int MinChatColumns = 40;

    /// <summary>Default right context sidebar width (columns) in the W16 shell.</summary>
    public const int ContextSidebarWidth = 36;

    /// <summary>Compact right context rail width (columns) when collapsed.</summary>
    public const int ContextRailWidth = 5;

    /// <summary>Minimum rows for the compact context rail handle.</summary>
    public const int ContextRailMinRows = 6;

    /// <summary>Minimum main-column width kept when the context sidebar is shown.</summary>
    public const int ContextSidebarMinChatColumns = 60;

    /// <summary>Legacy W15 compact-chrome height floor for the expanded context sidebar.</summary>
    public const int ContextSidebarMinRows = 30;

    /// <summary>
    /// Responsive rule for the right context sidebar: keep at least
    /// <see cref="ContextSidebarMinChatColumns"/> for the main column after the
    /// left shell sidebar and the context sidebar, and honor the legacy 30-row
    /// compact floor when expanded. With the 36-column context sidebar this
    /// shows the panel at 140 cols with the 28-column left sidebar expanded,
    /// hides it at 108 with that sidebar expanded (108 - 28 - 36 = 44), and
    /// shows it at 108 with the 5-column rail or Top/Off (108 - 5 - 36 = 67,
    /// 108 - 0 - 36 = 72). Collapsed mode keeps the same chat floor around the
    /// 5-column rail and only needs <see cref="ContextRailMinRows"/> rows.
    /// </summary>
    public static bool ShouldShowContextSidebar(
        int cols, int rows, int leftSidebarWidth, int contextWidth, bool collapsed) =>
        collapsed
            ? cols > 0
                && rows >= ContextRailMinRows
                && cols - leftSidebarWidth - ContextRailWidth >= ContextSidebarMinChatColumns
            : cols > 0
                && rows >= ContextSidebarMinRows
                && cols - leftSidebarWidth - contextWidth >= ContextSidebarMinChatColumns;

    /// <summary>Responsive rule for the default expanded 36-column context sidebar.</summary>
    public static bool ShouldShowContextSidebar(int cols, int rows, int leftSidebarWidth) =>
        ShouldShowContextSidebar(cols, rows, leftSidebarWidth, ContextSidebarWidth, collapsed: false);

    /// <summary>Default W16 shell config (L1 Left Rail).</summary>
    public static readonly ShellChromeConfig Default = new();

    /// <summary>Sentinel that keeps the legacy pre-W16 layout path.</summary>
    public static readonly ShellChromeConfig None = new(
        Mode: SidebarMode.Auto,
        Side: SidebarSide.Right,
        Width: 42,
        Sessions: ShellSessionsStyle.List,
        Panels: ShellPanelsPlacement.Auto);

    /// <summary>Whether the shell paints its inline keyboard hints.</summary>
    public bool ShowHints { get; init; } = true;

    /// <summary>Expanded right context sidebar width (22..40), default 36.</summary>
    public int ContextWidth { get; init; } = ContextSidebarWidth;

    /// <summary>True when the right context sidebar is folded to its compact rail.</summary>
    public bool ContextCollapsed { get; init; }

    /// <summary>Edge the W16 panel dock occupies: left or right of the main column.</summary>
    public SidebarSide PanelsSide { get; init; } = SidebarSide.Right;

    /// <summary>Explicit panel dock width (22..80); 0 keeps the responsive 36/40 default.</summary>
    public int PanelWidth { get; init; }

    /// <summary>True when this configuration asks for the W16 shell layout.</summary>
    public bool UsesShellChrome =>
        Mode != SidebarMode.Auto;

    /// <summary>Clamps a width to the W16 shell range (22..40).</summary>
    public static int ClampWidth(int width) => Math.Clamp(width, MinWidth, MaxWidth);

    /// <summary>
    /// Resolves whether panels open as a right dock or a main-area page.
    /// Placement is explicit and stable: <see cref="ShellPanelsPlacement.Page" />
    /// always pages, and <see cref="ShellPanelsPlacement.Dock" /> (including the
    /// legacy <see cref="ShellPanelsPlacement.Auto" /> alias) always docks right.
    /// A viewport resize never switches the placement.
    /// </summary>
    public ShellPanelsPlacement ResolvePanelsPlacement(int cols)
    {
        _ = cols;
        return Panels == ShellPanelsPlacement.Page
            ? ShellPanelsPlacement.Page
            : ShellPanelsPlacement.Dock;
    }

    /// <summary>Clamps a panel dock width to the W16 resize range (22..80).</summary>
    public static int ClampPanelWidth(int width) => Math.Clamp(width, MinPanelWidth, MaxPanelWidth);

    /// <summary>Right-dock width for the current viewport (40 at 140+, 36 below).</summary>
    public static int ResolveDockWidth(int cols) => cols >= 140 ? 40 : 36;

    /// <summary>
    ///     Effective dock width before the chat-floor clamp: an explicit
    ///     <see cref="PanelWidth" /> wins over the responsive default.
    /// </summary>
    public int ResolvePanelDockWidth(int cols) =>
        PanelWidth > 0 ? ClampPanelWidth(PanelWidth) : ResolveDockWidth(cols);

    /// <summary>
    ///     Effective dock width after keeping <see cref="MinChatColumns" /> free
    ///     beside the shell sidebar.
    /// </summary>
    public int ResolvePanelDockWidth(int cols, int shellSidebarWidth)
    {
        int desired = ResolvePanelDockWidth(cols);
        int maxForChat = cols - shellSidebarWidth - MinChatColumns;
        return Math.Min(desired, Math.Max(MinPanelWidth, maxForChat));
    }

    /// <summary>Expanded or rail sidebar columns for this viewport, without a dock.</summary>
    public int ResolveSidebarColumns(int cols, bool collapsed)
    {
        if (Mode is not (SidebarMode.Always or SidebarMode.Rail) || IsNarrow(cols))
        {
            return 0;
        }

        return collapsed ? RailWidth : ClampWidth(Width);
    }

    /// <summary>Dock width for this viewport and collapsed sidebar state.</summary>
    public int ResolvePanelDockColumns(int cols, bool collapsed) =>
        ResolvePanelDockWidth(cols, ResolveSidebarColumns(cols, collapsed));

    /// <summary>True when the shell collapses to the compact header at this width.</summary>
    public static bool IsNarrow(int cols) => cols < 100;

    /// <summary>
    ///     Resolves the right context sidebar for the current viewport using
    ///     the 60-column chat floor and 30-row expanded floor. An explicit
    ///     compact preference fits the 5-column rail instead.
    /// </summary>
    public ShellContextSidebarLayout ResolveContextSidebar(int cols, int rows, int shellSidebarWidth, bool rightDockOpen = false)
    {
        if (rightDockOpen)
        {
            return ShellContextSidebarLayout.Hidden;
        }

        bool collapsed = ContextCollapsed;
        int width = collapsed ? ContextRailWidth : ClampWidth(ContextWidth);
        return ShouldShowContextSidebar(cols, rows, shellSidebarWidth, width, collapsed)
            ? new ShellContextSidebarLayout(true, collapsed, width)
            : ShellContextSidebarLayout.Hidden;
    }
}

/// <summary>Resolved right context sidebar geometry for one viewport.</summary>
public readonly record struct ShellContextSidebarLayout(
    bool Visible,
    bool Collapsed,
    int Width)
{
    /// <summary>No context sidebar slot.</summary>
    public static readonly ShellContextSidebarLayout Hidden = new(false, false, 0);
}

/// <summary>Hit-test result for the shell sidebar/rail/header.</summary>
public enum ShellSidebarZone : byte
{
    None = 0,
    NewSession = 1,
    Search = 2,
    Session = 3,
    Panel = 4,
    SessionsPicker = 5,
    Panels = 6,
    Settings = 7,
    Brand = 8,
    Overflow = 9,
    Update = 10,
    SessionClose = 11,
}

/// <summary>One clickable shell chrome target.</summary>
public readonly record struct ShellSidebarHit(
    ShellSidebarZone Zone,
    int Index = -1,
    string Id = "",
    int NavIndex = -1);

/// <summary>A session row rendered by the shell sidebar/strip.</summary>
public sealed record ShellSessionRow(
    string Id,
    string Title,
    string RelativeTime = "",
    string Status = "",
    bool IsActive = false,
    bool IsPinned = false,
    bool IsDirty = false,
    SessionPickerStatus StatusKind = SessionPickerStatus.None,
    bool IsOpenTab = false);

/// <summary>A panel row rendered by the shell sidebar.</summary>
public sealed record ShellPanelRow(
    string Id,
    string Title,
    bool IsOpen,
    bool IsFocused = false,
    TuiPanelPlacement Placement = TuiPanelPlacement.Bottom);

/// <summary>Immutable snapshot painted by the shell sidebar and activity rail.</summary>
public sealed record ShellSidebarState(
    string Query = "",
    IReadOnlyList<ShellSessionRow> Sessions = null!,
    IReadOnlyList<ShellPanelRow> Panels = null!,
    int SelectedIndex = -1,
    bool IsFocused = false,
    bool SearchFocused = false,
    string ActiveIcon = "sessions",
    string Hint = "",
    string? UpdateVersion = null)
{
    /// <summary>Static empty snapshot.</summary>
    public static readonly ShellSidebarState Empty = new(
        Sessions: Array.Empty<ShellSessionRow>(),
        Panels: Array.Empty<ShellPanelRow>());

    /// <summary>Session rows.</summary>
    public IReadOnlyList<ShellSessionRow> SessionRows =>
        Sessions ?? Array.Empty<ShellSessionRow>();

    /// <summary>Session id whose inline rename is open; empty when no rename is open.</summary>
    public string RenamingSessionId { get; init; } = string.Empty;

    /// <summary>Current inline rename draft while <see cref="RenamingSessionId" /> is set.</summary>
    public string RenameDraft { get; init; } = string.Empty;

    /// <summary>Session id whose delete confirmation is armed; empty when disarmed.</summary>
    public string DeleteArmedSessionId { get; init; } = string.Empty;

    /// <summary>Panel rows.</summary>
    public IReadOnlyList<ShellPanelRow> PanelRows =>
        Panels ?? Array.Empty<ShellPanelRow>();

    /// <summary>True when a newer release with a matching asset is waiting (indicator visible).</summary>
    public bool HasUpdate => !string.IsNullOrWhiteSpace(UpdateVersion);
}

/// <summary>Immutable snapshot painted by the top strip/header.</summary>
public sealed record ShellHeaderState(
    SidebarMode Mode = SidebarMode.Always,
    string Title = "",
    IReadOnlyList<ShellSessionRow> Tabs = null!,
    bool IsCompact = false,
    string Hint = "")
{
    /// <summary>Static empty snapshot.</summary>
    public static readonly ShellHeaderState Empty = new(
        Tabs: Array.Empty<ShellSessionRow>());

    /// <summary>Open tabs.</summary>
    public IReadOnlyList<ShellSessionRow> TabRows =>
        Tabs ?? Array.Empty<ShellSessionRow>();
}

/// <summary>Draw mode for the reusable sidebar panel leaf.</summary>
public enum ShellSidebarDisplayMode : byte
{
    Context = 0,
    Expanded = 1,
    Rail = 2,
    Header = 3,
    ContextRail = 4,
}

/// <summary>
/// Compact right rail for a collapsed context sidebar: a clear expand handle
/// plus a compact context summary so the collapsed state stays discoverable.
/// </summary>
public static class ContextSidebarRailView
{
    private static readonly CellStyle HandleStyle = new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle LabelStyle = new(ChatPalette.Muted, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle ValueStyle = new(ChatPalette.Text, ChatPalette.Panel);
    private static readonly CellStyle WarnStyle = new(ChatPalette.Warning, ChatPalette.Panel);
    private static readonly CellStyle BorderStyle = new(ChatPalette.Border, ChatPalette.Panel);

    /// <summary>Paints the compact rail into <paramref name="rect"/>.</summary>
    public static void Paint(ScreenBuffer buffer, Rect rect, SideBarState state)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        buffer.Fill(rect, Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            buffer.SetRune(rect.X, y, new System.Text.Rune('│'), BorderStyle);
        }

        int innerX = rect.X + 1;
        int innerW = rect.Width - 1;
        if (innerW <= 0)
        {
            return;
        }

        int row = rect.Y;
        if (row < rect.Bottom)
        {
            buffer.SetRune(innerX + Math.Max(0, (innerW - 1) / 2), row, new System.Text.Rune('‹'), HandleStyle);
            row++;
        }

        if (row >= rect.Bottom)
        {
            return;
        }

        string label = PanelChrome.FitOverlayText("CTX", innerW);
        buffer.SetText(innerX + Math.Max(0, (innerW - UnicodeWidth.Width(label)) / 2), row, label, LabelStyle);
        row++;

        if (row >= rect.Bottom)
        {
            return;
        }

        int pct = state.ContextWindow > 0 ? state.ContextPercent : -1;
        string value = pct >= 0 ? pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%" : "--";
        value = PanelChrome.FitOverlayText(value, innerW);
        CellStyle valueStyle = pct >= 80 ? WarnStyle : ValueStyle;
        buffer.SetText(innerX + Math.Max(0, (innerW - UnicodeWidth.Width(value)) / 2), row, value, valueStyle);

        // The whole rail is the expand affordance; no secondary hit target
        // competes with the handle glyph.
    }

    /// <summary>True when the click lands on the collapsed rail expand affordance.</summary>
    public static bool TryHitExpandHandle(Rect rect, int col, int row) =>
        rect.Width > 0 && rect.Height > 0 && rect.Contains(col, row);
}

/// <summary>
/// Pure painter and hit-tester for the W16 shell chrome: expanded left
/// sidebar, 5-column icon rail, and single-line top strip/header.
/// </summary>
public static class ShellSidebarView
{
    private const int RailRowHeight = 3;
    private const int RailIconWidth = 3;
    private const int RailIconHeight = 2;
    private const string UpdateGlyph = "\u2191";

    private sealed record RailItem(ShellSidebarZone Zone, string Id, string[] Rows);

    // Harbor's custom sharp-cell icon set: a 3x2 block grid per action, drawn
    // with single-cell block/box glyphs so the rail reads as one family and
    // never depends on a Nerd Font. Row strings are 3 cells wide.
    private static readonly RailItem[] RailItems =
    [
        new(ShellSidebarZone.Brand, "brand", ["█ █", "█▀█"]),
        new(ShellSidebarZone.SessionsPicker, "sessions", ["▛▀▜", "▙▄▟"]),
        new(ShellSidebarZone.NewSession, "new", ["▄█▄", "▀█▀"]),
        new(ShellSidebarZone.Search, "search", ["▄▀▄", "▀▄█"]),
        new(ShellSidebarZone.Panels, "panels", ["█▐█", "█▐█"]),
        new(ShellSidebarZone.Settings, "settings", ["█▄█", "▀█▀"]),
    ];

    private static readonly CellStyle BorderStyle = new(ChatPalette.Border, ChatPalette.Panel);
    private static readonly CellStyle DimStyle = new(ChatPalette.Muted, ChatPalette.Panel);
    private static readonly CellStyle TextStyle = new(ChatPalette.Text, ChatPalette.Panel);
    private static readonly CellStyle ActiveRowStyle = new(ChatPalette.Text, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle ActiveStyle = new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle RailActiveStyle = new(ChatPalette.Accent, ChatPalette.Surface2, StyleAttr.Bold);
    private static readonly CellStyle RailSelectedStyle = new(ChatPalette.Text, ChatPalette.Surface2, StyleAttr.Bold);
    private static readonly CellStyle RailFocusBorderStyle = new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle SelectedStyle = new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle UpdateStyle = new(ChatPalette.Warning, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle HeaderStyle = new(ChatPalette.Text, ChatPalette.Panel);
    private static readonly CellStyle CloseStyle = new(ChatPalette.Muted, ChatPalette.Panel);

    private sealed record Row(
        int Y,
        string Text,
        CellStyle Style,
        ShellSidebarHit Hit,
        bool Selected,
        bool RightHint,
        bool IsTitle = false,
        ShellSidebarHit CloseHit = default);

    private readonly record struct HeaderSegment(
        string Text,
        ShellSidebarHit Hit,
        bool HasHit,
        ShellSidebarHit CloseHit = default,
        int CloseOffset = -1);

    /// <summary>Paints the expanded sidebar, activity rail, or header into <paramref name="rect"/>.</summary>
    public static void Paint(
        ScreenBuffer buffer,
        Rect rect,
        ShellSidebarDisplayMode mode,
        ShellSidebarState state,
        ShellHeaderState header,
        ShellChromeConfig config)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        switch (mode)
        {
            case ShellSidebarDisplayMode.Expanded:
                PaintExpanded(buffer, rect, state, config.ShowHints, config.Side);
                break;
            case ShellSidebarDisplayMode.Rail:
                PaintRail(buffer, rect, state, config.Side);
                break;
            case ShellSidebarDisplayMode.Header:
                PaintHeader(buffer, rect, header);
                break;
            default:
                SideBarView.Paint(buffer, rect, SideBarState.Empty);
                break;
        }
    }

    /// <summary>Hit-tests a cell in the expanded sidebar (or rail).</summary>
    public static ShellSidebarHit HitTest(
        Rect rect,
        ShellSidebarDisplayMode mode,
        ShellSidebarState state,
        int col,
        int row,
        bool showHints = true,
        SidebarSide side = SidebarSide.Left)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(col, row))
        {
            return default;
        }

        if (mode == ShellSidebarDisplayMode.Rail)
        {
            int innerStart = side == SidebarSide.Right ? rect.X + 1 : rect.X;
            int innerEnd = side == SidebarSide.Right ? rect.Right : rect.Right - 1;
            if (rect.Width < 2 || col < innerStart || col >= innerEnd)
            {
                return default;
            }

            if (state.HasUpdate && row == rect.Bottom - 1)
            {
                return new ShellSidebarHit(ShellSidebarZone.Update, 0, "update");
            }

            int offset = row - rect.Y;
            if (offset < 0)
            {
                return default;
            }

            int index = offset / RailRowHeight;
            if (index < 0 || index >= RailItems.Length || RailRowY(rect, index) >= rect.Bottom)
            {
                return default;
            }

            RailItem item = RailItems[index];
            return new ShellSidebarHit(item.Zone, index, item.Id, index);
        }

        if (mode != ShellSidebarDisplayMode.Expanded)
        {
            return default;
        }

        int closeCol = CloseColumn(rect, side);
        foreach (Row entry in BuildExpandedRows(rect, state, showHints))
        {
            if (entry.Y != row)
            {
                continue;
            }

            if (entry.CloseHit.Zone != ShellSidebarZone.None && col == closeCol)
            {
                return entry.CloseHit;
            }

            if (entry.Hit.Zone != ShellSidebarZone.None)
            {
                return entry.Hit;
            }
        }

        return default;
    }

    /// <summary>Cell column of the per-row close glyph in the expanded sidebar.</summary>
    private static int CloseColumn(Rect rect, SidebarSide side) =>
        side == SidebarSide.Left ? rect.Right - 2 : rect.Right - 1;

    /// <summary>Hit-tests the top strip/header; returns the action under the cell.</summary>
    public static ShellSidebarHit HitTestHeader(Rect rect, ShellHeaderState state, int col, int row)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(col, row))
        {
            return default;
        }

        int x = rect.X;
        foreach (HeaderSegment segment in BuildHeaderSegments(state))
        {
            int width = UnicodeWidth.Width(segment.Text);
            if (segment.CloseHit.Zone != ShellSidebarZone.None
                && segment.CloseOffset >= 0
                && col == x + segment.CloseOffset
                && x + segment.CloseOffset < rect.Right)
            {
                return segment.CloseHit;
            }

            if (segment.HasHit && col >= x && col < x + width && x < rect.Right)
            {
                return segment.Hit;
            }

            x += width;
            if (x >= rect.Right)
            {
                break;
            }
        }

        return default;
    }

    private static void PaintExpanded(
        ScreenBuffer buffer,
        Rect rect,
        ShellSidebarState state,
        bool showHints,
        SidebarSide side)
    {
        var fill = Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel));
        buffer.Fill(rect, fill);
        int borderX = side == SidebarSide.Left ? rect.Right - 1 : rect.X;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            buffer.SetRune(borderX, y, new System.Text.Rune('│'), BorderStyle);
        }

        // SideBarView language: border + one margin, title row with rules,
        // dot section headings, then compact rows.
        int contentX = side == SidebarSide.Right ? rect.X + 1 : rect.X;
        int contentWidth = Math.Max(1, rect.Width - 1);
        int x = contentX + 1;
        int width = Math.Max(1, contentWidth - 2);
        int closeX = CloseColumn(rect, side);
        foreach (Row entry in BuildExpandedRows(rect, state, showHints))
        {
            if (entry.Y < rect.Y || entry.Y >= rect.Bottom)
            {
                continue;
            }

            if (entry.IsTitle)
            {
                PanelChrome.PaintTitleRow(buffer, contentX, entry.Y, Math.Max(0, contentWidth - 1), "HARBOR");
                continue;
            }

            if (entry.Selected)
            {
                // Keep a stable one-cell selection gutter on the left.
                string body = PanelChrome.FitOverlayText(entry.Text, Math.Max(0, width - 1));
                buffer.SetText(x, entry.Y, PanelChrome.FitOverlayText("▌" + body, width), SelectedStyle);
            }
            else
            {
                string text = PanelChrome.FitOverlayText(entry.Text, width);
                buffer.SetText(x, entry.Y, text, entry.Style);
            }

            if (entry.CloseHit.Zone != ShellSidebarZone.None)
            {
                buffer.SetText(closeX, entry.Y, "×", entry.Selected ? TextStyle : CloseStyle);
            }

            if (entry.RightHint)
            {
                string hint = PanelChrome.FitOverlayText("Ctrl+N", Math.Max(0, width - entry.Text.Length - 2));
                if (hint.Length > 0 && x + width >= hint.Length)
                {
                    buffer.SetText(x + width - hint.Length, entry.Y, hint, DimStyle);
                }
            }
        }
    }

    private static void PaintRail(ScreenBuffer buffer, Rect rect, ShellSidebarState state, SidebarSide side)
    {
        var fill = Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel));
        buffer.Fill(rect, fill);
        bool focused = state.IsFocused || state.SearchFocused;
        CellStyle borderStyle = focused ? RailFocusBorderStyle : BorderStyle;
        int borderX = side == SidebarSide.Left ? rect.Right - 1 : rect.X;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            buffer.SetRune(borderX, y, new System.Text.Rune('│'), borderStyle);
        }

        if (!TryRailGlyphX(rect, side, out int x))
        {
            return;
        }

        int innerX = side == SidebarSide.Right ? rect.X + 1 : rect.X;
        int itemLimit = rect.Bottom - (state.HasUpdate ? 1 : 0);
        for (int i = 0; i < RailItems.Length; i++)
        {
            int y = RailRowY(rect, i);
            if (y >= itemLimit)
            {
                break;
            }

            RailItem item = RailItems[i];
            bool active = string.Equals(state.ActiveIcon, item.Id, StringComparison.Ordinal);
            bool selected = focused && state.SelectedIndex == i;
            CellStyle iconStyle = active
                ? RailActiveStyle
                : selected ? RailSelectedStyle : TextStyle;

            if (active || selected)
            {
                var tile = Cell.From(
                    new System.Text.Rune(' '),
                    new CellStyle(iconStyle.Fg, ChatPalette.Surface2, iconStyle.Attrs));
                buffer.Fill(new Rect(x, y, RailIconWidth, Math.Min(RailIconHeight, itemLimit - y)), tile);
                buffer.SetRune(
                    innerX,
                    y,
                    new System.Text.Rune('▌'),
                    active ? RailActiveStyle : RailSelectedStyle);
            }

            int rows = Math.Min(RailIconHeight, item.Rows.Length);
            for (int row = 0; row < rows && y + row < itemLimit; row++)
            {
                string line = item.Rows[row];
                for (int col = 0; col < line.Length && col < RailIconWidth; col++)
                {
                    char glyph = line[col];
                    if (glyph != ' ')
                    {
                        buffer.SetRune(x + col, y + row, new System.Text.Rune(glyph), iconStyle);
                    }
                }
            }
        }

        if (state.HasUpdate)
        {
            buffer.SetText(x + 1, rect.Bottom - 1, UpdateGlyph, UpdateStyle);
        }
    }

    private static int RailRowY(Rect rect, int index) => rect.Y + (index * RailRowHeight);

    private static bool TryRailGlyphX(Rect rect, SidebarSide side, out int x)
    {
        x = 0;
        if (rect.Width < 2)
        {
            return false;
        }

        int innerX = side == SidebarSide.Right ? rect.X + 1 : rect.X;
        int innerWidth = Math.Max(1, rect.Width - 1);
        int offset = Math.Max(0, (innerWidth - RailIconWidth + 1) / 2);
        x = Math.Min(innerX + offset, Math.Max(innerX, innerX + innerWidth - RailIconWidth));
        return x >= innerX;
    }

    private static void PaintHeader(ScreenBuffer buffer, Rect rect, ShellHeaderState state)
    {
        var fill = Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel));
        buffer.Fill(rect, fill);
        int x = rect.X;
        foreach (HeaderSegment segment in BuildHeaderSegments(state))
        {
            if (x >= rect.Right)
            {
                break;
            }

            string clipped = PanelChrome.FitOverlayText(segment.Text, rect.Right - x);
            buffer.SetText(x, rect.Y, clipped, HeaderStyle);
            x += UnicodeWidth.Width(segment.Text);
        }
    }

    private static List<Row> BuildExpandedRows(
        Rect rect,
        ShellSidebarState state,
        bool showHints = true)
    {
        var rows = new List<Row>();
        int y = rect.Y;
        int bottom = rect.Bottom;
        bool footer = HasFooterHint(rect, state, showHints);
        int bottomLimit = bottom - (footer ? 1 : 0) - (state.HasUpdate ? 1 : 0);
        int nav = 0;

        if (y < bottomLimit)
        {
            rows.Add(new Row(y, string.Empty, BorderStyle, default, false, false, IsTitle: true));
            y++;
        }

        if (y < bottomLimit)
        {
            rows.Add(new Row(y, "+ New session", ActiveStyle, new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new", nav++), state.SelectedIndex == 0, showHints));
            y++;
        }

        if (y < bottomLimit)
        {
            string search = state.Query.Length > 0 ? "Search: " + state.Query : "Search sessions…";
            rows.Add(new Row(y, search, state.SearchFocused || state.Query.Length > 0 ? TextStyle : DimStyle,
                new ShellSidebarHit(ShellSidebarZone.Search, 0, "search", nav++), state.SelectedIndex == 1, false));
            y++;
        }

        if (y < bottomLimit)
        {
            string heading = state.SessionRows.Count > 0
                ? $"● Sessions ({state.SessionRows.Count})"
                : "● Sessions";
            rows.Add(new Row(y, heading, ActiveStyle, default, false, false));
            y++;
        }

        int contentWidth = Math.Max(1, rect.Width - 3);
        int maxSessions = Math.Max(0, bottomLimit - y);
        int sessionCount = Math.Min(state.SessionRows.Count, maxSessions);
        for (int i = 0; i < sessionCount && y < bottomLimit; i++)
        {
            ShellSessionRow session = state.SessionRows[i];
            int navIndex = nav++;
            bool selected = state.SelectedIndex == navIndex;
            bool renaming = string.Equals(state.RenamingSessionId, session.Id, StringComparison.Ordinal);
            bool armed = string.Equals(state.DeleteArmedSessionId, session.Id, StringComparison.Ordinal);
            string markers = (session.IsActive ? "●" : " ")
                + SessionRowProjection.StatusGlyphChar(session.StatusKind)
                + (session.IsPinned ? "*" : " ")
                + (session.IsDirty ? "~" : " ");
            string title = renaming
                ? state.RenameDraft + "▌"
                : session.Title;
            string tail = armed
                ? "delete?"
                : renaming ? string.Empty : session.RelativeTime;
            if (!armed && !renaming && session.Status.Length > 0 && session.StatusKind == SessionPickerStatus.None)
            {
                tail = string.IsNullOrEmpty(tail) ? session.Status : tail + " " + session.Status;
            }

            int bodyWidth = Math.Max(1, contentWidth - (selected ? 1 : 0));
            string prefix = " " + markers + " ";
            int tailWidth = tail.Length > 0 ? UnicodeWidth.Width(tail) + 1 : 0;
            int titleWidth = Math.Max(1, bodyWidth - prefix.Length - tailWidth);
            string text = prefix + PanelChrome.FitOverlayText(title, titleWidth)
                + (tail.Length > 0 ? " " + tail : string.Empty);
            CellStyle style = selected
                ? SelectedStyle
                : armed
                    ? new CellStyle(ChatPalette.Warning, ChatPalette.Panel)
                    : renaming
                        ? TextStyle
                        : session.IsActive
                            ? ActiveRowStyle
                            : DimStyle;
            rows.Add(new Row(y, text, style,
                new ShellSidebarHit(ShellSidebarZone.Session, i, session.Id, navIndex),
                selected,
                false,
                CloseHit: session.IsOpenTab
                    ? new ShellSidebarHit(ShellSidebarZone.SessionClose, i, session.Id, navIndex)
                    : default));
            y++;
        }

        if (sessionCount == 0 && y < bottomLimit)
        {
            string empty = state.Query.Length > 0
                ? $"(no matches for \"{state.Query}\")"
                : "(no sessions)";
            rows.Add(new Row(y, PanelChrome.FitOverlayText(empty, contentWidth), DimStyle, default, false, false));
            y++;
        }

        if (state.HasUpdate)
        {
            int updateY = bottom - 1 - (footer ? 1 : 0);
            if (updateY >= rect.Y && updateY >= y)
            {
                int updateNav = 2 + state.SessionRows.Count;
                string version = state.UpdateVersion ?? string.Empty;
                string label = version.StartsWith('v') || version.StartsWith('V')
                    ? "↑ Update available " + version
                    : "↑ Update available v" + version;
                rows.Add(new Row(
                    updateY,
                    label,
                    UpdateStyle,
                    new ShellSidebarHit(ShellSidebarZone.Update, 0, "update", updateNav),
                    state.SelectedIndex == updateNav,
                    false));
            }
        }

        if (footer)
        {
            rows.Add(new Row(bottom - 1, state.Hint, DimStyle, default, false, false));
        }

        return rows;
    }

    private static bool HasFooterHint(Rect rect, ShellSidebarState state, bool showHints) =>
        showHints
        && rect.Height > 8
        && state.Hint.Length > 0
        && (state.IsFocused || state.SearchFocused);

    private static List<HeaderSegment> BuildHeaderSegments(ShellHeaderState state)
    {
        var segments = new List<HeaderSegment>();
        if (state.IsCompact)
        {
            string title = string.IsNullOrWhiteSpace(state.Title) ? "" : " │ " + state.Title;
            segments.Add(new HeaderSegment(" ☰ Sessions", new ShellSidebarHit(ShellSidebarZone.SessionsPicker, 0, "sessions"), true));
            segments.Add(new HeaderSegment("  + New", new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new"), true));
            segments.Add(new HeaderSegment("  ⌕", new ShellSidebarHit(ShellSidebarZone.Search, 0, "search"), true));
            segments.Add(new HeaderSegment(title, default, false));
            return segments;
        }

        if (state.Mode == SidebarMode.Hidden)
        {
            string title = string.IsNullOrWhiteSpace(state.Title) ? "" : " │ " + state.Title;
            segments.Add(new HeaderSegment(" HARBOR", new ShellSidebarHit(ShellSidebarZone.Brand, 0, "brand"), true));
            segments.Add(new HeaderSegment(title, default, false));
            segments.Add(new HeaderSegment(" │ ☰ Sessions", new ShellSidebarHit(ShellSidebarZone.SessionsPicker, 0, "sessions"), true));
            segments.Add(new HeaderSegment("  + New", new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new"), true));
            segments.Add(new HeaderSegment("  ⌕", new ShellSidebarHit(ShellSidebarZone.Search, 0, "search"), true));
            return segments;
        }

        segments.Add(new HeaderSegment(" ☰ HARBOR", new ShellSidebarHit(ShellSidebarZone.Brand, 0, "brand"), true));
        segments.Add(new HeaderSegment(" │ ", default, false));
        segments.Add(new HeaderSegment("+ New", new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new"), true));
        segments.Add(new HeaderSegment(" ", default, false));
        segments.Add(new HeaderSegment("⌕", new ShellSidebarHit(ShellSidebarZone.Search, 0, "search"), true));
        segments.Add(new HeaderSegment(" │ ", default, false));

        IReadOnlyList<ShellSessionRow> tabs = state.TabRows;
        const int maxVisibleTabs = 4;
        int shown = Math.Min(tabs.Count, maxVisibleTabs);
        if (shown == 0 && state.Title.Length > 0)
        {
            segments.Add(new HeaderSegment(
                state.Title,
                new ShellSidebarHit(ShellSidebarZone.Session, 0, state.Title, 0),
                true));
            return segments;
        }

        for (int i = 0; i < shown; i++)
        {
            ShellSessionRow tab = tabs[i];
            string label = tab.Title.Length > 15 ? tab.Title[..14] + "…" : tab.Title;
            string text = (tab.IsActive ? "▌ " : "  ") + label + " ×";
            if (i > 0)
            {
                text = " " + text;
            }

            int closeOffset = UnicodeWidth.Width(text) - 1;
            segments.Add(new HeaderSegment(
                text,
                new ShellSidebarHit(ShellSidebarZone.Session, i, tab.Id, i),
                true,
                new ShellSidebarHit(ShellSidebarZone.SessionClose, i, tab.Id, i),
                closeOffset));
        }

        int hidden = tabs.Count - shown;
        if (hidden > 0)
        {
            segments.Add(new HeaderSegment(
                $" +{hidden} ▾",
                new ShellSidebarHit(ShellSidebarZone.Overflow, hidden, "overflow"),
                true));
        }

        return segments;
    }
}
