using System.Collections.Generic;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.SessionPicker;

namespace Harbor.Tui.CellForge.Widgets;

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
