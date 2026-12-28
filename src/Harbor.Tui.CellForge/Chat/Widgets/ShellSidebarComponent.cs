using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;

namespace Harbor.Tui.CellForge.Widgets;

internal readonly record struct ShellSidebarProps(
    ShellSidebarDisplayMode Mode,
    ShellSidebarState State,
    ShellHeaderState Header,
    bool ShowHints,
    SidebarSide Side,
    int Height,
    HarborTheme Theme);

/// <summary>
///     Pure layout for the W16 shell chrome (expanded sidebar, icon rail, top
///     strip/header). Hit regions carry the same <see cref="ShellSidebarHit" />
///     actions the adapter returns from <see cref="ShellSidebarLayout.HitTest" />.
/// </summary>
internal sealed class ShellSidebarComponent
    : CellComponent<ShellSidebarProps, ShellSidebarHit>
{
    private const int RailRowHeight = 3;
    private const int RailIconWidth = 3;
    private const int RailIconHeight = 2;
    private const string UpdateGlyph = "\u2191";
    private const string TitleText = "HARBOR";
    private const string CloseGlyphText = "×";
    private const string NewSessionHintText = "Ctrl+N";
    private const char RuleGlyph = '─';

    private sealed record RailItem(ShellSidebarZone Zone, string Id, string[] Rows);

    private static readonly RailItem[] RailItems =
    [
        new(ShellSidebarZone.Brand, "brand", ["█ █", "█▀█"]),
        new(ShellSidebarZone.SessionsPicker, "sessions", ["▛▀▜", "▙▄▟"]),
        new(ShellSidebarZone.NewSession, "new", ["▄█▄", "▀█▀"]),
        new(ShellSidebarZone.Search, "search", ["▄▀▄", "▀▄█"]),
        new(ShellSidebarZone.Panels, "panels", ["█▐█", "█▐█"]),
        new(ShellSidebarZone.Settings, "settings", ["█▄█", "▀█▀"]),
    ];

    private static CellStyle BorderStyle => new(ChatPalette.Border, ChatPalette.Panel);
    private static CellStyle DimStyle => new(ChatPalette.Muted, ChatPalette.Panel);
    private static CellStyle TextStyle => new(ChatPalette.Text, ChatPalette.Panel);
    private static CellStyle ActiveRowStyle => new(ChatPalette.Text, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle ActiveStyle => new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle RailActiveStyle => new(ChatPalette.Accent, ChatPalette.Surface2, StyleAttr.Bold);
    private static CellStyle RailSelectedStyle => new(ChatPalette.Text, ChatPalette.Surface2, StyleAttr.Bold);
    private static CellStyle RailFocusBorderStyle => new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle SelectedStyle => new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle UpdateStyle => new(ChatPalette.Warning, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle HeaderStyle => new(ChatPalette.Text, ChatPalette.Panel);
    private static CellStyle CloseStyle => new(ChatPalette.Muted, ChatPalette.Panel);
    private static CellStyle TitleRuleStyle => PanelChrome.BorderStyle;
    private static CellStyle TitleStyle => PanelChrome.TitleStyle;

    public override CellLayout<ShellSidebarHit> Build(in ShellSidebarProps props, int width)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(0, props.Height);
        return props.Mode switch
        {
            ShellSidebarDisplayMode.Expanded => BuildExpanded(in props, w, h),
            ShellSidebarDisplayMode.Rail => BuildRail(in props, w, h),
            ShellSidebarDisplayMode.Header => BuildHeader(in props, w, h),
            _ => new CellCard<ShellSidebarHit>(w).Build(height: h),
        };
    }

    private static CellLayout<ShellSidebarHit> BuildExpanded(in ShellSidebarProps props, int w, int h)
    {
        ShellSidebarState state = props.State;
        SidebarSide side = props.Side;
        bool showHints = props.ShowHints;
        var card = new CellCard<ShellSidebarHit>(w);
        var fillStyle = new CellStyle(bg: ChatPalette.Panel);
        card.Fill(0, 0, w, h, new Rune(' '), fillStyle);

        int borderX = side == SidebarSide.Left ? w - 1 : 0;
        card.Rail(new Rune('│'), BorderStyle, height: h, x: borderX);

        int contentX = side == SidebarSide.Right ? 1 : 0;
        int contentWidth = Math.Max(1, w - 1);
        int x = contentX + 1;
        int width = Math.Max(1, contentWidth - 2);
        int closeX = side == SidebarSide.Left ? w - 2 : w - 1;
        int paintWidth = Math.Max(1, contentWidth - 2);
        int bottom = h;
        bool footer = HasFooterHint(h, state, showHints);
        int bottomLimit = bottom - (footer ? 1 : 0) - (state.HasUpdate ? 1 : 0);
        int y = 0;
        int nav = 0;

        if (y < bottomLimit)
        {
            PaintTitleRow(card, contentX, y, Math.Max(0, contentWidth - 1));
            y++;
        }

        if (y < bottomLimit)
        {
            var hit = new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new", nav++);
            PaintRow(card, x, y, closeX, w, paintWidth,
                "+ New session", ActiveStyle, state.SelectedIndex == 0, hit, default, rightHint: showHints);
            y++;
        }

        if (y < bottomLimit)
        {
            string search = state.Query.Length > 0 ? "Search: " + state.Query : "Search sessions…";
            var hit = new ShellSidebarHit(ShellSidebarZone.Search, 0, "search", nav++);
            PaintRow(card, x, y, closeX, w, paintWidth,
                search,
                state.SearchFocused || state.Query.Length > 0 ? TextStyle : DimStyle,
                state.SelectedIndex == 1,
                hit,
                default,
                rightHint: false);
            y++;
        }

        if (y < bottomLimit)
        {
            string heading = state.SessionRows.Count > 0
                ? $"● Sessions ({state.SessionRows.Count})"
                : "● Sessions";
            PaintRow(card, x, y, closeX, w, paintWidth,
                heading, ActiveStyle, false, default, default, false);
            y++;
        }

        int contentWidthForRows = Math.Max(1, w - 3);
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
            string title = renaming ? state.RenameDraft + "▌" : session.Title;
            string tail = armed
                ? "delete?"
                : renaming ? string.Empty : session.RelativeTime;
            if (!armed && !renaming && session.Status.Length > 0 && session.StatusKind == SessionPickerStatus.None)
            {
                tail = string.IsNullOrEmpty(tail) ? session.Status : tail + " " + session.Status;
            }

            int bodyWidth = Math.Max(1, contentWidthForRows - (selected ? 1 : 0));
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
            var hit = new ShellSidebarHit(ShellSidebarZone.Session, i, session.Id, navIndex);
            ShellSidebarHit closeHit = session.IsOpenTab
                ? new ShellSidebarHit(ShellSidebarZone.SessionClose, i, session.Id, navIndex)
                : default;
            PaintRow(card, x, y, closeX, w, paintWidth,
                text, style, selected, hit, closeHit, rightHint: false);
            y++;
        }

        if (sessionCount == 0 && y < bottomLimit)
        {
            string empty = state.Query.Length > 0
                ? $"(no matches for \"{state.Query}\")"
                : "(no sessions)";
            PaintRow(card, x, y, closeX, w, paintWidth,
                PanelChrome.FitOverlayText(empty, contentWidthForRows),
                DimStyle, false, default, default, false);
            y++;
        }

        if (state.HasUpdate)
        {
            int updateY = bottom - 1 - (footer ? 1 : 0);
            if (updateY >= 0 && updateY >= y)
            {
                int updateNav = 2 + state.SessionRows.Count;
                string version = state.UpdateVersion ?? string.Empty;
                string label = version.StartsWith('v') || version.StartsWith('V')
                    ? "↑ Update available " + version
                    : "↑ Update available v" + version;
                var hit = new ShellSidebarHit(ShellSidebarZone.Update, 0, "update", updateNav);
                PaintRow(card, x, updateY, closeX, w, paintWidth,
                    label, UpdateStyle, state.SelectedIndex == updateNav, hit, default, rightHint: false);
            }
        }

        if (footer)
        {
            int footerY = bottom - 1;
            if (footerY >= 0)
            {
                PaintRow(card, x, footerY, closeX, w, paintWidth,
                    state.Hint, DimStyle, false, default, default, false);
            }
        }

        return card.Build(height: h);
    }

    private static bool HasFooterHint(int height, ShellSidebarState state, bool showHints) =>
        showHints
        && height > 8
        && state.Hint.Length > 0
        && (state.IsFocused || state.SearchFocused);

    private static void PaintRow(
        CellCard<ShellSidebarHit> card,
        int x,
        int y,
        int closeX,
        int width,
        int paintWidth,
        string text,
        CellStyle style,
        bool selected,
        ShellSidebarHit hit,
        ShellSidebarHit closeHit,
        bool rightHint)
    {
        if (y < 0)
        {
            return;
        }

        string normal = PanelChrome.FitOverlayText(text, paintWidth);
        string selectedText = PanelChrome.FitOverlayText(
            "▌" + PanelChrome.FitOverlayText(text, Math.Max(0, paintWidth - 1)),
            paintWidth);
        string hint = string.Empty;
        int hintOffset = 0;
        if (rightHint)
        {
            hint = PanelChrome.FitOverlayText(
                NewSessionHintText,
                Math.Max(0, paintWidth - text.Length - 2));
            hintOffset = paintWidth - hint.Length;
        }

        if (closeHit.Zone != ShellSidebarZone.None)
        {
            card.Hit(closeX, y, 1, 1, closeHit);
        }

        if (hit.Zone != ShellSidebarZone.None)
        {
            card.Hit(0, y, width, 1, hit);
        }

        card.TextAt(selected ? selectedText : normal, selected ? SelectedStyle : style, x, y, truncate: false);

        if (closeHit.Zone != ShellSidebarZone.None)
        {
            card.TextAt(CloseGlyphText, selected ? TextStyle : CloseStyle, closeX, y, truncate: false);
        }

        if (rightHint && hint.Length > 0 && x + paintWidth >= hint.Length)
        {
            card.TextAt(hint, DimStyle, x + hintOffset, y, truncate: false);
        }
    }

    private static void PaintTitleRow(CellCard<ShellSidebarHit> card, int x, int y, int width)
    {
        if (width <= 0)
        {
            return;
        }

        CellStyle ruleStyle = TitleRuleStyle;
        CellStyle titleStyle = TitleStyle;
        var rule = new Rune(RuleGlyph);

        card.Rail(rule, ruleStyle, 1, x, y);
        card.Rail(new Rune(' '), ruleStyle, 1, x + 1, y);

        int titleAvail = Math.Max(0, width - 3);
        int titleCells = 0;
        int titleChars = 0;
        var titleSpan = TitleText.AsSpan();
        while (!titleSpan.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(titleSpan, out var rune, out int consumed) != System.Buffers.OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }

            int cellWidth = UnicodeWidth.Width(rune);
            if (titleCells + cellWidth > titleAvail)
            {
                break;
            }

            titleCells += cellWidth;
            titleChars += consumed;
            titleSpan = titleSpan[consumed..];
        }

        if (titleChars > 0)
        {
            card.TextAt(TitleText[..titleChars], titleStyle, x + 2, y, truncate: false);
        }

        int fillFrom = x + 2 + titleCells + 1;
        int fillTo = x + width;
        for (int cx = fillFrom; cx < fillTo; cx++)
        {
            card.Rail(rule, ruleStyle, 1, cx, y);
        }

        if (fillFrom < fillTo)
        {
            card.Rail(new Rune(' '), ruleStyle, 1, fillFrom - 1, y);
        }
    }

    private static CellLayout<ShellSidebarHit> BuildRail(in ShellSidebarProps props, int w, int h)
    {
        ShellSidebarState state = props.State;
        SidebarSide side = props.Side;
        var card = new CellCard<ShellSidebarHit>(w);
        var fillStyle = new CellStyle(bg: ChatPalette.Panel);
        card.Fill(0, 0, w, h, new Rune(' '), fillStyle);

        bool focused = state.IsFocused || state.SearchFocused;
        CellStyle borderStyle = focused ? RailFocusBorderStyle : BorderStyle;
        int borderX = side == SidebarSide.Left ? w - 1 : 0;
        card.Rail(new Rune('│'), borderStyle, height: h, x: borderX);

        if (!TryRailGlyphX(w, side, out int x))
        {
            return card.Build(height: h);
        }

        int innerX = side == SidebarSide.Right ? 1 : 0;
        int itemLimit = h - (state.HasUpdate ? 1 : 0);
        for (int i = 0; i < RailItems.Length; i++)
        {
            int y = i * RailRowHeight;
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
                int tileHeight = Math.Min(RailIconHeight, itemLimit - y);
                var tileStyle = new CellStyle(iconStyle.Fg, ChatPalette.Surface2, iconStyle.Attrs);
                int tileX = x;
                int tileY = y;
                card.Custom(canvas => canvas.Fill(tileX, tileY, RailIconWidth, tileHeight, tileStyle), rows: 0);
                card.Rail(new Rune('▌'), active ? RailActiveStyle : RailSelectedStyle, 1, innerX, y);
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
                        card.Rail(new Rune(glyph), iconStyle, 1, x + col, y + row);
                    }
                }
            }
        }

        if (state.HasUpdate && h > 0)
        {
            card.TextAt(UpdateGlyph, UpdateStyle, x + 1, h - 1, truncate: false);
        }

        int innerStart = side == SidebarSide.Right ? 1 : 0;
        int innerWidth = w - 1;
        if (innerWidth > 0)
        {
            if (state.HasUpdate && h > 0)
            {
                card.Hit(
                    innerStart,
                    h - 1,
                    innerWidth,
                    1,
                    new ShellSidebarHit(ShellSidebarZone.Update, 0, "update"));
            }

            for (int i = 0; i < RailItems.Length; i++)
            {
                int bandY = i * RailRowHeight;
                if (bandY >= h)
                {
                    break;
                }

                RailItem item = RailItems[i];
                card.Hit(
                    innerStart,
                    bandY,
                    innerWidth,
                    Math.Min(RailRowHeight, h - bandY),
                    new ShellSidebarHit(item.Zone, i, item.Id, i));
            }
        }

        return card.Build(height: h);
    }

    private static bool TryRailGlyphX(int width, SidebarSide side, out int x)
    {
        x = 0;
        if (width < 2)
        {
            return false;
        }

        int innerX = side == SidebarSide.Right ? 1 : 0;
        int innerWidth = Math.Max(1, width - 1);
        int offset = Math.Max(0, (innerWidth - RailIconWidth + 1) / 2);
        x = Math.Min(innerX + offset, Math.Max(innerX, innerX + innerWidth - RailIconWidth));
        return x >= innerX;
    }

    private static CellLayout<ShellSidebarHit> BuildHeader(in ShellSidebarProps props, int w, int h)
    {
        ShellHeaderState state = props.Header;
        var card = new CellCard<ShellSidebarHit>(w);
        var fillStyle = new CellStyle(bg: ChatPalette.Panel);
        card.Fill(0, 0, w, h, new Rune(' '), fillStyle);

        var segments = BuildHeaderSegments(state);
        int x = 0;
        for (int i = 0; i < segments.Count; i++)
        {
            if (x >= w)
            {
                break;
            }

            HeaderSegment segment = segments[i];
            string text = segment.Width <= w - x
                ? segment.Text
                : PanelChrome.FitOverlayText(segment.Text, w - x);
            if (h > 0)
            {
                if (segment.CloseHit.Zone != ShellSidebarZone.None
                    && segment.CloseOffset >= 0
                    && x + segment.CloseOffset < w)
                {
                    card.Hit(
                        x + segment.CloseOffset,
                        0,
                        1,
                        h,
                        segment.CloseHit);
                }

                if (segment.HasHit && x < w)
                {
                    card.Hit(
                        x,
                        0,
                        Math.Min(segment.Width, w - x),
                        h,
                        segment.Hit);
                }

                card.TextAt(text, HeaderStyle, x, 0, truncate: false);
            }

            x += segment.Width;
        }

        return card.Build(height: h);
    }

    private readonly record struct HeaderSegment(
        string Text,
        ShellSidebarHit Hit,
        bool HasHit,
        int Width,
        ShellSidebarHit CloseHit = default,
        int CloseOffset = -1);

    private static List<HeaderSegment> BuildHeaderSegments(ShellHeaderState state)
    {
        var segments = new List<HeaderSegment>();
        if (state.IsCompact)
        {
            string title = string.IsNullOrWhiteSpace(state.Title) ? "" : " │ " + state.Title;
            segments.Add(new HeaderSegment(" ☰ Sessions", new ShellSidebarHit(ShellSidebarZone.SessionsPicker, 0, "sessions"), true, UnicodeWidth.Width(" ☰ Sessions")));
            segments.Add(new HeaderSegment("  + New", new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new"), true, UnicodeWidth.Width("  + New")));
            segments.Add(new HeaderSegment("  ⌕", new ShellSidebarHit(ShellSidebarZone.Search, 0, "search"), true, UnicodeWidth.Width("  ⌕")));
            segments.Add(new HeaderSegment(title, default, false, UnicodeWidth.Width(title)));
            return segments;
        }

        if (state.Mode == SidebarMode.Hidden)
        {
            string title = string.IsNullOrWhiteSpace(state.Title) ? "" : " │ " + state.Title;
            segments.Add(new HeaderSegment(" HARBOR", new ShellSidebarHit(ShellSidebarZone.Brand, 0, "brand"), true, UnicodeWidth.Width(" HARBOR")));
            segments.Add(new HeaderSegment(title, default, false, UnicodeWidth.Width(title)));
            segments.Add(new HeaderSegment(" │ ☰ Sessions", new ShellSidebarHit(ShellSidebarZone.SessionsPicker, 0, "sessions"), true, UnicodeWidth.Width(" │ ☰ Sessions")));
            segments.Add(new HeaderSegment("  + New", new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new"), true, UnicodeWidth.Width("  + New")));
            segments.Add(new HeaderSegment("  ⌕", new ShellSidebarHit(ShellSidebarZone.Search, 0, "search"), true, UnicodeWidth.Width("  ⌕")));
            return segments;
        }

        segments.Add(new HeaderSegment(" ☰ HARBOR", new ShellSidebarHit(ShellSidebarZone.Brand, 0, "brand"), true, UnicodeWidth.Width(" ☰ HARBOR")));
        segments.Add(new HeaderSegment(" │ ", default, false, UnicodeWidth.Width(" │ ")));
        segments.Add(new HeaderSegment("+ New", new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new"), true, UnicodeWidth.Width("+ New")));
        segments.Add(new HeaderSegment(" ", default, false, 1));
        segments.Add(new HeaderSegment("⌕", new ShellSidebarHit(ShellSidebarZone.Search, 0, "search"), true, 1));
        segments.Add(new HeaderSegment(" │ ", default, false, UnicodeWidth.Width(" │ ")));

        IReadOnlyList<ShellSessionRow> tabs = state.TabRows;
        const int maxVisibleTabs = 4;
        int shown = Math.Min(tabs.Count, maxVisibleTabs);
        if (shown == 0 && state.Title.Length > 0)
        {
            segments.Add(new HeaderSegment(
                state.Title,
                new ShellSidebarHit(ShellSidebarZone.Session, 0, state.Title, 0),
                true,
                UnicodeWidth.Width(state.Title)));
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

            int width = UnicodeWidth.Width(text);
            int closeOffset = width - 1;
            segments.Add(new HeaderSegment(
                text,
                new ShellSidebarHit(ShellSidebarZone.Session, i, tab.Id, i),
                true,
                width,
                new ShellSidebarHit(ShellSidebarZone.SessionClose, i, tab.Id, i),
                closeOffset));
        }

        int hidden = tabs.Count - shown;
        if (hidden > 0)
        {
            string overflow = $" +{hidden} ▾";
            segments.Add(new HeaderSegment(
                overflow,
                new ShellSidebarHit(ShellSidebarZone.Overflow, hidden, "overflow"),
                true,
                UnicodeWidth.Width(overflow)));
        }

        return segments;
    }
}
