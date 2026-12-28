using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;

namespace Harbor.Tui.CellForge.Widgets;

internal enum SessionPickerActionKind : byte
{
    None = 0,
    CurrentScope,
    AllProjects,
    Row,
}

internal readonly record struct SessionPickerAction(SessionPickerActionKind Kind, string SessionId = "");

internal readonly record struct SessionPickerProps(
    SessionListScope Scope,
    string Query,
    string Error,
    string Notice,
    string EmptyStateMessage,
    string? RenameDraft,
    string? DeleteArmedId,
    bool PreviewVisible,
    bool IsLoading,
    bool IsError,
    bool IsSearching,
    int EntriesCount,
    int VisibleCount,
    int SelectedRow,
    int FirstRow,
    DateTimeOffset Now,
    string FooterStatus,
    SessionPickerEntry? SelectedEntry,
    IReadOnlyList<SessionPickerRow> Rows,
    int RowsVersion,
    bool ShowHints,
    int InnerHeight);

/// <summary>Pure content layout and hit regions for the sessions picker modal.</summary>
internal sealed class SessionPickerComponent : CellComponent<SessionPickerProps, SessionPickerAction>
{
    private const int ListTop = 3;

    public override CellLayout<SessionPickerAction> Build(in SessionPickerProps props, int width)
    {
        int innerW = Math.Max(1, width);
        int innerH = Math.Max(1, props.InnerHeight);
        // The preview pane's final cell lands in the box's right padding column.
        var card = new CellCard<SessionPickerAction>(innerW + 1);

        PaintHeader(card, in props, innerW);
        card.TextAt(new string('─', innerW), PanelChrome.BorderStyle, 0, 1, truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText(
                "▌ selected · ● active · ◐ running · ! permission · • unread · * pinned · ~ dirty",
                innerW),
            ChatPalette.Dim,
            0,
            2,
            truncate: false);

        int footerRuleRow = innerH - 2;
        int hintsRow = innerH - 1;
        int available = Math.Max(1, footerRuleRow - ListTop);

        if (props.IsLoading)
        {
            PaintState(card, 0, ListTop, innerW, "Loading sessions…", ChatPalette.Dim);
        }
        else if (props.IsError)
        {
            PaintState(
                card,
                0,
                ListTop,
                innerW,
                "Could not load sessions: " + props.Error,
                new CellStyle(ChatPalette.Error));
            PaintState(card, 0, ListTop + 1, innerW, "Press Enter to retry · Esc to close", ChatPalette.Dim);
        }
        else if (props.IsSearching)
        {
            PaintState(card, 0, ListTop, innerW, "Searching sessions…", ChatPalette.Dim);
        }
        else if (props.EntriesCount == 0)
        {
            PaintState(card, 0, ListTop, innerW, "No sessions available", ChatPalette.Dim);
            PaintState(card, 0, ListTop + 1, innerW, "Press Ctrl+N to start a new session", ChatPalette.Dim);
        }
        else if (props.VisibleCount == 0)
        {
            PaintState(card, 0, ListTop, innerW, props.EmptyStateMessage, ChatPalette.Dim);
        }
        else
        {
            bool sidePreview = props.PreviewVisible && innerW >= 56;
            if (props.PreviewVisible && !sidePreview)
            {
                PaintPreview(card, 0, ListTop, innerW, available, in props);
            }
            else
            {
                int listW = innerW;
                if (sidePreview)
                {
                    int previewW = Math.Min(38, Math.Max(24, innerW / 3));
                    listW = innerW - previewW - 2;
                    int separatorX = listW + 1;
                    card.Rail(
                        new Rune('│'),
                        PanelChrome.BorderStyle,
                        height: available,
                        x: separatorX,
                        y: ListTop);
                    PaintList(card, 0, ListTop, listW, available, in props);
                    PaintPreview(card, separatorX + 2, ListTop, previewW, available, in props);
                }
                else
                {
                    PaintList(card, 0, ListTop, listW, available, in props);
                }
            }
        }

        PaintFooter(card, 0, footerRuleRow, hintsRow, innerW, in props);
        return card.Build(height: innerH);
    }

    private static void PaintHeader(CellCard<SessionPickerAction> card, in SessionPickerProps props, int innerW)
    {
        string current = props.Scope == SessionListScope.Cwd ? "● Current project" : "○ Current project";
        string all = props.Scope == SessionListScope.AllProjects ? "● All projects" : "○ All projects";
        int currentW = UnicodeWidth.Width(current);
        int allW = UnicodeWidth.Width(all);
        int scopeW = currentW + 2 + allW;
        bool showScope = innerW >= 34;
        int leftW = showScope ? Math.Max(1, innerW - scopeW - 2) : innerW;

        var titleStyle = PanelChrome.TitleStyle;
        var dim = ChatPalette.Dim;
        var accent = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        int cursorX = 0;
        card.TextAt(
            PanelChrome.FitOverlayText("SESSIONS", Math.Max(0, leftW)),
            titleStyle,
            0,
            0,
            truncate: false);
        cursorX += UnicodeWidth.Width("SESSIONS");
        if (cursorX + 3 > leftW)
        {
            return;
        }

        card.TextAt("  ❯ ", accent, cursorX, 0, truncate: false);
        cursorX += 4;
        int queryW = Math.Max(0, leftW - cursorX);
        if (queryW > 0)
        {
            string queryText = props.Query.Length > 0 ? props.Query : "Search sessions";
            string fitted = PanelChrome.FitOverlayText(queryText, queryW);
            card.TextAt(
                fitted,
                props.Query.Length > 0 ? new CellStyle(ChatPalette.Text) : dim,
                cursorX,
                0,
                truncate: false);
            int used = UnicodeWidth.Width(fitted);
            if (used < queryW)
            {
                card.TextAt("▏", accent, cursorX + used, 0, truncate: false);
            }
        }

        if (!showScope)
        {
            return;
        }

        int scopeX = innerW - scopeW;
        card.TextAt(
            current,
            props.Scope == SessionListScope.Cwd ? PanelChrome.FocusRingStyle : dim,
            scopeX,
            0,
            truncate: false);
        int allX = scopeX + currentW + 2;
        card.TextAt(
            all,
            props.Scope == SessionListScope.AllProjects ? PanelChrome.FocusRingStyle : dim,
            allX,
            0,
            truncate: false);
        card.Hit(scopeX, 0, currentW, 1, new SessionPickerAction(SessionPickerActionKind.CurrentScope));
        card.Hit(allX, 0, allW, 1, new SessionPickerAction(SessionPickerActionKind.AllProjects));
    }

    private static void PaintList(
        CellCard<SessionPickerAction> card,
        int x,
        int listTop,
        int listW,
        int available,
        in SessionPickerProps props)
    {
        var headerStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        int selectedRow = props.SelectedRow;
        int first = props.FirstRow;
        DateTimeOffset now = props.Now;
        IReadOnlyList<SessionPickerRow> rows = props.Rows;
        for (int r = first, painted = 0; r < rows.Count && painted < available; r++, painted++)
        {
            int drawY = listTop + painted;
            SessionPickerRow row = rows[r];
            if (row.Group is { } group)
            {
                string suffix = $"  {row.GroupCount}";
                string header = PanelChrome.FitOverlayText(" " + group + suffix, listW);
                card.TextAt(header, headerStyle, x, drawY, truncate: false);
                continue;
            }

            SessionPickerEntry entry = row.Entry!;
            bool chosen = r == selectedRow;
            PaintRow(card, x, drawY, listW, entry, chosen, now, in props);
            card.Hit(
                x,
                drawY,
                listW,
                1,
                new SessionPickerAction(SessionPickerActionKind.Row, entry.SessionId));
        }
    }

    private static void PaintRow(
        CellCard<SessionPickerAction> card,
        int x,
        int y,
        int width,
        SessionPickerEntry entry,
        bool chosen,
        DateTimeOffset now,
        in SessionPickerProps props)
    {
        bool armed = string.Equals(props.DeleteArmedId, entry.SessionId, StringComparison.Ordinal);
        bool renaming = chosen && props.RenameDraft is not null;
        string prefix = (chosen ? "▌" : " ")
            + SessionRowProjection.StatusGlyphChar(entry.Status)
            + (entry.IsActive ? "●" : " ")
            + (entry.IsPinned ? "*" : " ")
            + (entry.IsDirty ? "~" : " ")
            + " ";

        string title;
        if (renaming)
        {
            title = (props.RenameDraft ?? string.Empty) + "▏";
        }
        else if (armed)
        {
            title = "Press Del again to delete \"" + entry.Title + "\"";
        }
        else
        {
            title = entry.Title;
        }

        string meta = renaming
            ? "Enter save · Esc cancel"
            : armed
                ? "Del again"
                : SessionPickerFormat.RowMeta(entry, now);

        int metaWidth = 0;
        if (meta.Length > 0 && width >= 24)
        {
            metaWidth = Math.Min(UnicodeWidth.Width(meta), Math.Max(8, width / 2));
        }

        int textW = Math.Max(1, width - (metaWidth > 0 ? metaWidth + 2 : 0));
        CellStyle style = armed
            ? new CellStyle(ChatPalette.Error, attrs: StyleAttr.Bold)
            : chosen
                ? PanelChrome.FocusRingStyle
                : entry.IsActive
                    ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold)
                    : ChatPalette.ToolArgs;
        card.TextAt(PanelChrome.FitOverlayText(prefix + title, textW), style, x, y, truncate: false);

        if (metaWidth > 0)
        {
            int metaX = x + width - metaWidth;
            CellStyle metaStyle = armed ? new CellStyle(ChatPalette.Error) : ChatPalette.Dim;
            card.TextAt(PanelChrome.FitOverlayText(meta, metaWidth), metaStyle, metaX, y, truncate: false);
        }
    }

    private static void PaintPreview(
        CellCard<SessionPickerAction> card,
        int x,
        int top,
        int width,
        int height,
        in SessionPickerProps props)
    {
        if (props.SelectedEntry is not { } entry || width <= 0 || height <= 0)
        {
            return;
        }

        int row = top;
        int bottom = top + height;
        DateTimeOffset now = props.Now;

        void Line(string text, CellStyle style)
        {
            if (row >= bottom)
            {
                return;
            }

            card.TextAt(PanelChrome.FitOverlayText(text, width), style, x, row, truncate: false);
            row++;
        }

        Line(entry.Title, PanelChrome.TitleStyle);
        Line(new string('─', width), PanelChrome.BorderStyle);
        Line("updated   " + SessionRowProjection.FormatAge(entry.LastActivityAt, now), ChatPalette.Dim);
        if (!string.IsNullOrWhiteSpace(entry.Model))
        {
            Line("model     " + entry.Model.Trim(), ChatPalette.ToolArgs);
        }

        if (!string.IsNullOrWhiteSpace(entry.Agent))
        {
            Line("agent     " + entry.Agent.Trim(), ChatPalette.ToolArgs);
        }

        if (!string.IsNullOrWhiteSpace(entry.Branch) || entry.IsDirty)
        {
            string branch = string.IsNullOrWhiteSpace(entry.Branch) ? "(detached)" : entry.Branch.Trim();
            Line("branch    " + branch + (entry.IsDirty ? " (dirty)" : string.Empty), ChatPalette.ToolArgs);
        }

        if (!string.IsNullOrWhiteSpace(entry.ProjectDirectory))
        {
            Line("directory " + entry.ProjectDirectory.Trim(), ChatPalette.Dim);
        }

        Line($"messages  {entry.MessageCount} · {entry.Tokens} tokens", ChatPalette.Dim);
        Line(
            "status    " + SessionPickerFormat.PreviewStatus(entry),
            entry.Status == SessionPickerStatus.Permission
                ? new CellStyle(ChatPalette.Warning)
                : ChatPalette.Dim);
        Line(string.Empty, ChatPalette.Dim);
        Line("recent prompt", ChatPalette.Dim);
        string prompt = string.IsNullOrWhiteSpace(entry.RecentPrompt) ? "(no messages yet)" : entry.RecentPrompt.Trim();
        string[] wrapped = PanelChrome.WrapOverlayText(prompt, Math.Max(1, width - 1));
        int promptLines = Math.Min(wrapped.Length, 4);
        for (int i = 0; i < promptLines; i++)
        {
            Line("  " + wrapped[i], new CellStyle(ChatPalette.Text));
        }

        Line(string.Empty, ChatPalette.Dim);
        Line("actions", ChatPalette.Dim);
        Line("  Ctrl+R rename", ChatPalette.Dim);
        Line("  Del delete · press twice", ChatPalette.Dim);
        Line("  Ctrl+N new session", ChatPalette.Dim);
        Line("  Ctrl+A scope", ChatPalette.Dim);
        Line("  Ctrl+P pin", ChatPalette.Dim);
    }

    private static void PaintState(
        CellCard<SessionPickerAction> card,
        int x,
        int y,
        int width,
        string text,
        CellStyle style) =>
        card.TextAt(PanelChrome.FitOverlayText(text, width), style, x, y, truncate: false);

    private static void PaintFooter(
        CellCard<SessionPickerAction> card,
        int x,
        int footerRuleRow,
        int hintsRow,
        int innerW,
        in SessionPickerProps props)
    {
        if (props.Notice.Length > 0)
        {
            card.TextAt(
                PanelChrome.FitOverlayText("! " + props.Notice, innerW),
                new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold),
                x,
                footerRuleRow,
                truncate: false);
        }
        else
        {
            string right = props.FooterStatus;
            if (right.Length > 0 && UnicodeWidth.Width(right) + 2 < innerW)
            {
                int rightW = UnicodeWidth.Width(right);
                card.TextAt(right, ChatPalette.Dim, x + innerW - rightW, footerRuleRow, truncate: false);
                card.TextAt(
                    new string('─', Math.Max(0, innerW - rightW - 1)),
                    PanelChrome.BorderStyle,
                    x,
                    footerRuleRow,
                    truncate: false);
            }
            else
            {
                card.TextAt(new string('─', innerW), PanelChrome.BorderStyle, x, footerRuleRow, truncate: false);
            }
        }

        if (!props.ShowHints)
        {
            return;
        }

        const string previewHint = "Space preview";
        int previewHintW = UnicodeWidth.Width(previewHint);
        string hints;
        bool showPreviewHint = false;
        if (props.IsError)
        {
            hints = "Enter retry · Esc close";
        }
        else if (props.IsLoading)
        {
            hints = "Loading sessions… · Esc close";
        }
        else
        {
            const string longHints = "↑↓ PgUp · Enter open · Ctrl+R rename · Del ×2 delete · Ctrl+N new · Esc close";
            const string shortHints = "↑↓ Enter · Ctrl+R rename · Del×2 · Ctrl+N · Esc close";
            int longW = UnicodeWidth.Width(longHints);
            int shortW = UnicodeWidth.Width(shortHints);
            if (longW + 1 + previewHintW <= innerW)
            {
                hints = longHints;
                showPreviewHint = true;
            }
            else if (shortW + 1 + previewHintW <= innerW)
            {
                hints = shortHints;
                showPreviewHint = true;
            }
            else
            {
                hints = longW <= innerW ? longHints : shortHints;
            }
        }

        if (showPreviewHint)
        {
            int hintsW = Math.Max(1, innerW - previewHintW - 1);
            card.TextAt(
                PanelChrome.FitOverlayText(hints, hintsW),
                ChatPalette.Dim,
                x,
                hintsRow,
                truncate: false);
            card.TextAt(previewHint, ChatPalette.Dim, x + innerW - previewHintW, hintsRow, truncate: false);
        }
        else
        {
            card.TextAt(
                PanelChrome.FitOverlayText(hints, innerW),
                ChatPalette.Dim,
                x,
                hintsRow,
                truncate: false);
        }
    }
}
