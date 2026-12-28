using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Widgets;

internal enum SettingsWindowActionKind : byte
{
    None = 0,
    Category,
    Search,
    Suggestion,
    Control,
}

internal readonly record struct SettingsWindowAction(
    SettingsWindowActionKind Kind,
    int Index = 0,
    int Delta = 0);

internal sealed class SettingsWindowSnapshot : IEquatable<SettingsWindowSnapshot>
{
    public int Height { get; init; }
    public string Heading { get; init; } = string.Empty;
    public bool IsEditing { get; init; }
    public bool IsSearching { get; init; }
    public string SearchQuery { get; init; } = string.Empty;
    public bool ControllerHasError { get; init; }
    public IReadOnlyList<string> CategoryTitles { get; init; } = Array.Empty<string>();
    public int CategoryIndex { get; init; }
    public bool FocusOnControls { get; init; }
    public int ControlIndex { get; init; }
    public int ControlCount { get; init; }
    public string[] RowLabels { get; init; } = Array.Empty<string>();
    public string[] RowControlTexts { get; init; } = Array.Empty<string>();
    public SettingsRow[] Rows { get; init; } = Array.Empty<SettingsRow>();
    public int ScrollOffset { get; init; }
    public bool ShowPreview { get; init; }
    public string[] PreviewLines { get; init; } = Array.Empty<string>();
    public string DetailText { get; init; } = string.Empty;
    public bool IsResetPending { get; init; }
    public string FooterHintsText { get; init; } = string.Empty;
    public string CurrentError { get; init; } = string.Empty;
    public bool ShowEditor { get; init; }
    public string EditingLabel { get; init; } = string.Empty;
    public string EditDraft { get; init; } = string.Empty;
    public int DraftCursor { get; init; }
    public string EditorHeader { get; init; } = string.Empty;
    public bool EditorHasSuggestions { get; init; }
    public string EditorEmptyText { get; init; } = string.Empty;
    public string[] Suggestions { get; init; } = Array.Empty<string>();
    public int SuggestionIndex { get; init; }
    public int EditScrollOffset { get; init; }

    public bool Equals(SettingsWindowSnapshot? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return Height == other.Height
            && SameText(Heading, other.Heading)
            && IsEditing == other.IsEditing
            && IsSearching == other.IsSearching
            && SameText(SearchQuery, other.SearchQuery)
            && ControllerHasError == other.ControllerHasError
            && SameStrings(CategoryTitles, other.CategoryTitles)
            && CategoryIndex == other.CategoryIndex
            && FocusOnControls == other.FocusOnControls
            && ControlIndex == other.ControlIndex
            && ControlCount == other.ControlCount
            && SameStrings(RowLabels, other.RowLabels)
            && SameStrings(RowControlTexts, other.RowControlTexts)
            && SameRows(Rows, other.Rows)
            && ScrollOffset == other.ScrollOffset
            && ShowPreview == other.ShowPreview
            && SameStrings(PreviewLines, other.PreviewLines)
            && SameText(DetailText, other.DetailText)
            && IsResetPending == other.IsResetPending
            && SameText(FooterHintsText, other.FooterHintsText)
            && SameText(CurrentError, other.CurrentError)
            && ShowEditor == other.ShowEditor
            && SameText(EditingLabel, other.EditingLabel)
            && SameText(EditDraft, other.EditDraft)
            && DraftCursor == other.DraftCursor
            && SameText(EditorHeader, other.EditorHeader)
            && EditorHasSuggestions == other.EditorHasSuggestions
            && SameText(EditorEmptyText, other.EditorEmptyText)
            && SameStrings(Suggestions, other.Suggestions)
            && SuggestionIndex == other.SuggestionIndex
            && EditScrollOffset == other.EditScrollOffset;
    }

    public override bool Equals(object? obj) => Equals(obj as SettingsWindowSnapshot);

    public override int GetHashCode() =>
        HashCode.Combine(Height, Heading, CategoryIndex, ControlIndex, ScrollOffset, CurrentError);

    private static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);

    private static bool SameStrings(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!SameText(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameRows(IReadOnlyList<SettingsRow>? a, IReadOnlyList<SettingsRow>? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!a[i].Equals(b[i]))
            {
                return false;
            }
        }

        return true;
    }
}

internal readonly record struct SettingsWindowProps(SettingsWindowSnapshot Snapshot);

/// <summary>Pure layout and hit regions for the unified settings window.</summary>
internal sealed class SettingsWindowComponent
    : CellComponent<SettingsWindowProps, SettingsWindowAction>
{
    private const int LeftWidth = 19;
    private const int LabelWidth = 22;
    private const int Padding = 1;
    private const int PreviewRows = 4;

    private static CellStyle GroupHeaderStyle => new(ChatPalette.Muted, attrs: StyleAttr.Bold);
    private static CellStyle VerticalStyle => new(ChatPalette.Border, ChatPalette.Panel);
    private static CellStyle ActiveCategoryStyle => new(ChatPalette.Text, attrs: StyleAttr.Bold);

    public override CellLayout<SettingsWindowAction> Build(in SettingsWindowProps props, int width)
    {
        SettingsWindowSnapshot s = props.Snapshot;
        int w = Math.Max(1, width);
        int h = Math.Max(0, s.Height);
        var card = new CellCard<SettingsWindowAction>(w);
        int contentX = Padding + 1;
        int contentY = Padding;
        int innerW = Math.Max(0, w - (2 * (Padding + 1)));
        if (innerW < LeftWidth + 8)
        {
            return card.Build(height: h);
        }

        int contentBottom = h - 2;
        int separatorX = contentX + LeftWidth;
        int verticalHeight = contentBottom - (contentY + 1) + 1;
        if (verticalHeight > 0)
        {
            card.Rail(new Rune('│'), VerticalStyle, verticalHeight, separatorX, contentY + 1);
        }

        PaintHeader(card, s, w, contentX, contentY, innerW);
        PaintCategories(card, s, w, contentX, contentY, contentBottom);
        PaintScope(card, s, contentX, contentY, contentBottom);

        int rightX = separatorX + 2;
        int rightW = Math.Max(0, w - Padding - 1 - rightX);
        if (rightW <= 0)
        {
            return card.Build(height: h);
        }

        if (s.ShowEditor)
        {
            PaintEditor(card, s, contentY, contentBottom, rightX, rightW);
            PaintFooter(card, s, contentX, contentBottom, innerW);
            return card.Build(height: h);
        }

        PaintControls(card, s, h, contentY, rightX, rightW);
        PaintFooter(card, s, contentX, contentBottom, innerW);
        return card.Build(height: h);
    }

    private static void PaintHeader(
        CellCard<SettingsWindowAction> card,
        SettingsWindowSnapshot s,
        int w,
        int contentX,
        int contentY,
        int innerW)
    {
        string heading = s.Heading;
        card.TextAt(
            PanelChrome.FitOverlayText(heading, innerW),
            PanelChrome.TitleStyle,
            contentX,
            contentY,
            truncate: false);
        if (s.IsEditing)
        {
            return;
        }

        int titleWidth = UnicodeWidth.Width(heading);
        int searchX = contentX + titleWidth + 2;
        string status = "● autosaved";
        int statusWidth = UnicodeWidth.Width(status);
        int statusX = w - Padding - 1 - statusWidth;
        int searchBudget = Math.Max(0, statusX - searchX - 1);
        if (searchBudget > 0)
        {
            string searchText = s.IsSearching
                ? "Search: " + s.SearchQuery + "▌"
                : s.SearchQuery.Length > 0
                    ? "Search: " + s.SearchQuery
                    : "Search settings…  /";
            CellStyle searchStyle = s.IsSearching ? PanelChrome.FocusRingStyle : ChatPalette.Dim;
            card.TextAt(
                PanelChrome.FitOverlayText(searchText, searchBudget),
                searchStyle,
                searchX,
                contentY,
                truncate: false);
            card.Hit(searchX, contentY, searchBudget, 1, new SettingsWindowAction(SettingsWindowActionKind.Search));
        }

        if (!s.ControllerHasError)
        {
            if (statusX > contentX + titleWidth)
            {
                card.TextAt(status, new CellStyle(ChatPalette.Success), statusX, contentY, truncate: false);
            }
        }
        else
        {
            string error = "! save failed";
            int errorWidth = UnicodeWidth.Width(error);
            int errorX = w - Padding - 1 - errorWidth;
            if (errorX > contentX + titleWidth)
            {
                card.TextAt(error, new CellStyle(ChatPalette.Error), errorX, contentY, truncate: false);
            }
        }
    }

    private static void PaintCategories(
        CellCard<SettingsWindowAction> card,
        SettingsWindowSnapshot s,
        int w,
        int contentX,
        int contentY,
        int contentBottom)
    {
        IReadOnlyList<string> titles = s.CategoryTitles;
        for (int i = 0; i < titles.Count && contentY + 1 + i <= contentBottom; i++)
        {
            bool active = i == s.CategoryIndex;
            bool focused = active && !s.FocusOnControls && !s.IsSearching;
            string text = (active ? "› " : "  ") + titles[i];
            CellStyle style = focused
                ? PanelChrome.FocusRingStyle
                : active ? ActiveCategoryStyle : ChatPalette.Dim;
            int y = contentY + 1 + i;
            card.TextAt(
                PanelChrome.FitOverlayText(text, LeftWidth - 1),
                style,
                contentX,
                y,
                truncate: false);
            card.Hit(contentX, y, LeftWidth - 1, 1, new SettingsWindowAction(SettingsWindowActionKind.Category, i));
        }
    }

    private static void PaintScope(
        CellCard<SettingsWindowAction> card,
        SettingsWindowSnapshot s,
        int contentX,
        int contentY,
        int contentBottom)
    {
        int scopeY = contentY + s.CategoryTitles.Count + 3;
        if (scopeY + 1 <= contentBottom)
        {
            card.TextAt(
                PanelChrome.FitOverlayText("Scope", LeftWidth - 1),
                ChatPalette.Dim,
                contentX,
                scopeY,
                truncate: false);
            card.TextAt(
                PanelChrome.FitOverlayText("  User", LeftWidth - 1),
                new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
                contentX,
                scopeY + 1,
                truncate: false);
        }
    }

    private static void PaintEditor(
        CellCard<SettingsWindowAction> card,
        SettingsWindowSnapshot s,
        int contentY,
        int contentBottom,
        int rightX,
        int rightW)
    {
        card.TextAt(
            PanelChrome.FitOverlayText("Edit " + s.EditingLabel, rightW),
            PanelChrome.TitleStyle,
            rightX,
            contentY,
            truncate: false);
        string draft = s.EditDraft;
        int cursor = Math.Clamp(s.DraftCursor, 0, draft.Length);
        string draftText = "> " + draft.Insert(cursor, "▌");
        card.TextAt(
            PanelChrome.FitOverlayText(draftText, rightW),
            PanelChrome.FocusRingStyle,
            rightX,
            contentY + 1,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText(s.EditorHeader, rightW),
            GroupHeaderStyle,
            rightX,
            contentY + 2,
            truncate: false);

        int listTop = contentY + 3;
        int listRows = Math.Max(0, contentBottom - listTop);
        if (!s.EditorHasSuggestions)
        {
            if (listRows > 0)
            {
                card.TextAt(
                    PanelChrome.FitOverlayText(s.EditorEmptyText, rightW),
                    ChatPalette.Dim,
                    rightX,
                    listTop,
                    truncate: false);
            }

            return;
        }

        string[] suggestions = s.Suggestions;
        for (int i = 0; i < listRows && s.EditScrollOffset + i < suggestions.Length; i++)
        {
            int index = s.EditScrollOffset + i;
            int y = listTop + i;
            bool selected = index == s.SuggestionIndex;
            string text = PanelChrome.FitOverlayText(
                (selected ? "› " : "  ") + suggestions[index],
                rightW);
            card.TextAt(
                text,
                selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs,
                rightX,
                y,
                truncate: false);
            card.Hit(
                rightX,
                y,
                rightW,
                1,
                new SettingsWindowAction(SettingsWindowActionKind.Suggestion, index));
        }
    }

    private static void PaintControls(
        CellCard<SettingsWindowAction> card,
        SettingsWindowSnapshot s,
        int height,
        int contentY,
        int rightX,
        int rightW)
    {
        int listTop = contentY + 2;
        int detailY = height - 3;
        int previewTop = detailY - (s.ShowPreview ? PreviewRows : 0);
        int listRows = Math.Max(0, previewTop - listTop);
        SettingsRow[] rows = s.Rows;
        for (int i = 0; i < listRows && s.ScrollOffset + i < rows.Length; i++)
        {
            SettingsRow row = rows[s.ScrollOffset + i];
            int y = listTop + i;
            if (row.Kind == SettingsRowKind.Spacer)
            {
                continue;
            }

            if (row.Kind == SettingsRowKind.Header)
            {
                card.TextAt(
                    PanelChrome.FitOverlayText(row.Title, rightW),
                    GroupHeaderStyle,
                    rightX,
                    y,
                    truncate: false);
                continue;
            }

            int controlIndex = row.ControlIndex;
            if (controlIndex < 0
                || controlIndex >= s.ControlCount
                || controlIndex >= s.RowLabels.Length
                || controlIndex >= s.RowControlTexts.Length)
            {
                continue;
            }

            bool selected = s.FocusOnControls && controlIndex == s.ControlIndex;
            string marker = selected ? "› " : "  ";
            string label = s.RowLabels[controlIndex];
            string labelCell = PadRight(
                PanelChrome.FitOverlayText(label, LabelWidth, ellipsis: false),
                LabelWidth);
            string text = PanelChrome.FitOverlayText(
                marker + labelCell + s.RowControlTexts[controlIndex],
                rightW);
            card.TextAt(
                text,
                selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs,
                rightX,
                y,
                truncate: false);

            int leftWidth = rightW / 2;
            if (leftWidth > 0)
            {
                card.Hit(
                    rightX,
                    y,
                    leftWidth,
                    1,
                    new SettingsWindowAction(SettingsWindowActionKind.Control, controlIndex, -1));
            }

            int rightPart = rightW - leftWidth;
            if (rightPart > 0)
            {
                card.Hit(
                    rightX + leftWidth,
                    y,
                    rightPart,
                    1,
                    new SettingsWindowAction(SettingsWindowActionKind.Control, controlIndex, 1));
            }
        }

        if (s.ShowPreview && previewTop >= listTop && previewTop < detailY)
        {
            card.TextAt(
                PanelChrome.FitOverlayText("Preview (active panel)", rightW),
                GroupHeaderStyle,
                rightX,
                previewTop,
                truncate: false);
            string[] preview = s.PreviewLines;
            for (int i = 0; i < preview.Length && previewTop + 1 + i < detailY; i++)
            {
                card.TextAt(
                    PanelChrome.FitOverlayText(preview[i], rightW),
                    ChatPalette.ToolArgs,
                    rightX,
                    previewTop + 1 + i,
                    truncate: false);
            }
        }

        if (detailY >= listTop && detailY < height - 1 && s.DetailText.Length > 0)
        {
            CellStyle detailStyle = s.IsResetPending
                ? new CellStyle(ChatPalette.Warning)
                : ChatPalette.Dim;
            card.TextAt(
                PanelChrome.FitOverlayText(s.DetailText, rightW),
                detailStyle,
                rightX,
                detailY,
                truncate: false);
        }
    }

    private static void PaintFooter(
        CellCard<SettingsWindowAction> card,
        SettingsWindowSnapshot s,
        int x,
        int y,
        int width)
    {
        string error = s.CurrentError;
        string hints = s.FooterHintsText;
        int hintsWidth = UnicodeWidth.Width(hints);
        if (string.IsNullOrEmpty(error))
        {
            if (hintsWidth == 0)
            {
                return;
            }

            if (hintsWidth <= width)
            {
                card.TextAt(hints, ChatPalette.Dim, x + width - hintsWidth, y, truncate: false);
            }
            else
            {
                card.TextAt(
                    PanelChrome.FitOverlayText(hints, width),
                    ChatPalette.Dim,
                    x,
                    y,
                    truncate: false);
            }

            return;
        }

        int errorWidth = width;
        if (hintsWidth > 0 && width > hintsWidth + 4)
        {
            errorWidth = width - hintsWidth - 2;
        }

        if (UnicodeWidth.Width(error) > errorWidth)
        {
            card.TextAt(
                PanelChrome.FitOverlayText(error, width),
                new CellStyle(ChatPalette.Error),
                x,
                y,
                truncate: false);
            return;
        }

        card.TextAt(
            PanelChrome.FitOverlayText(error, errorWidth),
            new CellStyle(ChatPalette.Error),
            x,
            y,
            truncate: false);
        if (errorWidth + 2 + hintsWidth <= width)
        {
            card.TextAt(hints, ChatPalette.Dim, x + width - hintsWidth, y, truncate: false);
        }
    }

    private static string PadRight(string text, int width)
    {
        int current = UnicodeWidth.Width(text);
        return current >= width ? text : text + new string(' ', width - current);
    }
}
