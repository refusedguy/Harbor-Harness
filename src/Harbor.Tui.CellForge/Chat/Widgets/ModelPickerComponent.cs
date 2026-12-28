using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.ModelPicker;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ModelPickerActionKind : byte
{
    None = 0,
    FreeToggle,
    Rail,
    Row,
}

internal readonly record struct ModelPickerAction(ModelPickerActionKind Kind, int Index);

internal readonly record struct ModelPickerProps(
    ModelPickerUiState State,
    int LayoutHeight,
    bool ShowHints,
    string LoadingFrame);

/// <summary>Pure body layout and hit regions for the unified model picker modal.</summary>
internal sealed class ModelPickerComponent : CellComponent<ModelPickerProps, ModelPickerAction>
{
    public override CellLayout<ModelPickerAction> Build(in ModelPickerProps props, int width)
    {
        int innerW = Math.Max(1, width);
        int height = Math.Max(1, props.LayoutHeight);
        ModelPickerUiState state = props.State;
        int railW = innerW >= 40 ? Math.Clamp(innerW / 4, 14, 22) : 0;
        int separatorX = railW;
        int tableX = railW > 0 ? separatorX + 2 : 0;
        int tableW = Math.Max(0, innerW - tableX);
        int railRows = Math.Max(0, height - 3);
        int footerRuleRow = height - 2;
        int footerRow = height - 1;
        int listRows = Math.Max(0, footerRuleRow - 4);
        var card = new CellCard<ModelPickerAction>(innerW);

        if (railW > 0)
        {
            card.Rail(new Rune('│'), PanelChrome.BorderStyle, height: height - 1, x: separatorX);
            card.TextAt(
                PanelChrome.FitOverlayText("PROVIDERS", railW),
                new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold),
                0,
                0,
                truncate: false);
            if (railRows > 0 && state.RailCount > 0)
            {
                int railOffset = state.RailOffset;
                for (int i = 0; i < railRows && railOffset + i < state.RailCount; i++)
                {
                    int railIndex = railOffset + i;
                    ModelPickerRailItem item = state.Rail[railIndex];
                    int y = 1 + i;
                    bool active = railIndex == state.ActiveRailIndex;
                    string marker = active ? "▌ " : "  ";
                    string count = item.Count.ToString(CultureInfo.InvariantCulture);
                    int countWidth = Math.Min(4, Math.Max(1, UnicodeWidth.Width(count)));
                    int labelWidth = Math.Max(1, railW - 2 - countWidth - 1);
                    string label = PanelChrome.FitOverlayText(item.Label, labelWidth);
                    CellStyle style = active ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
                    card.TextAt(
                        PanelChrome.FitOverlayText(marker + label, railW - countWidth - 1),
                        style,
                        0,
                        y,
                        truncate: false);
                    if (railW > countWidth + 1)
                    {
                        string countText = new string(' ', Math.Max(0, countWidth - UnicodeWidth.Width(count))) + count;
                        card.TextAt(countText, ChatPalette.Dim, railW - countWidth, y, truncate: false);
                    }

                    card.Hit(0, y, railW, 1, new ModelPickerAction(ModelPickerActionKind.Rail, railIndex));
                }
            }
        }

        BuildHeader(card, state, tableX, tableW);
        BuildTable(card, state, props, tableX, tableW, listRows);
        BuildFooter(card, state, props.ShowHints, tableX, tableW, footerRuleRow, footerRow);
        return card.Build(height: height);
    }

    private static void BuildHeader(
        CellCard<ModelPickerAction> card,
        ModelPickerUiState state,
        int tableX,
        int tableW)
    {
        string searchText = state.Query.Length == 0
            ? "Search models  ❯ ▌"
            : "Search models  ❯ " + state.Query + "▌";
        CellStyle searchStyle = state.Query.Length == 0
            ? ChatPalette.Dim
            : new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        card.TextAt(
            PanelChrome.FitOverlayText(searchText, tableW),
            searchStyle,
            tableX,
            0,
            truncate: false);

        string summary = state.SummaryText;
        int summaryWidth = UnicodeWidth.Width(summary);
        int searchWidth = UnicodeWidth.Width(PanelChrome.FitOverlayText(searchText, tableW));
        if (summaryWidth > 0 && summaryWidth + 2 < tableW && searchWidth + 2 + summaryWidth <= tableW)
        {
            card.TextAt(summary, ChatPalette.Dim, tableX + tableW - summaryWidth, 0, truncate: false);
        }

        const string filterPrefix = "Filter  ";
        const string toggleChecked = "[x] Free only";
        const string toggleUnchecked = "[ ] Free only";
        string toggle = state.FreeOnly ? toggleChecked : toggleUnchecked;
        card.TextAt(
            PanelChrome.FitOverlayText(filterPrefix, tableW),
            ChatPalette.Dim,
            tableX,
            1,
            truncate: false);
        int prefixWidth = UnicodeWidth.Width(filterPrefix);
        int toggleWidth = Math.Min(UnicodeWidth.Width(toggle), Math.Max(0, tableW - prefixWidth));
        if (toggleWidth > 0)
        {
            CellStyle toggleStyle = state.FreeOnly ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            card.TextAt(
                PanelChrome.FitOverlayText(toggle, toggleWidth),
                toggleStyle,
                tableX + prefixWidth,
                1,
                truncate: false);
            card.Hit(
                tableX + prefixWidth,
                1,
                toggleWidth,
                1,
                new ModelPickerAction(ModelPickerActionKind.FreeToggle, 0));
        }

        int metaX = tableX + prefixWidth + UnicodeWidth.Width(toggle) + 3;
        if (metaX < tableX + tableW)
        {
            string meta = "· click or F  · Provider: " + state.ScopeLabel;
            card.TextAt(
                PanelChrome.FitOverlayText(meta, tableX + tableW - metaX),
                ChatPalette.Dim,
                metaX,
                1,
                truncate: false);
        }
    }

    private static void BuildTable(
        CellCard<ModelPickerAction> card,
        ModelPickerUiState state,
        in ModelPickerProps props,
        int tableX,
        int tableW,
        int listRows)
    {
        ColumnLayout layout = ComputeColumns(tableW);
        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        card.TextAt(
            PanelChrome.FitOverlayText("MODEL", layout.NameW),
            headerStyle,
            tableX + layout.NameX,
            2,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText("PROVIDER", layout.ProviderW),
            headerStyle,
            tableX + layout.ProviderX,
            2,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText(RightAlign("CTX", layout.CtxW), layout.CtxW),
            headerStyle,
            tableX + layout.CtxX,
            2,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText(RightAlign("PRICE/1M", layout.PriceW), layout.PriceW),
            headerStyle,
            tableX + layout.PriceX,
            2,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText("ACCESS", layout.AccessW),
            headerStyle,
            tableX + layout.AccessX,
            2,
            truncate: false);
        card.TextAt(new string('─', tableW), PanelChrome.BorderStyle, tableX, 3, truncate: false);

        if (state.VisibleCount == 0)
        {
            BuildEmptyState(card, state, props, tableX, tableW, Math.Max(1, listRows));
            return;
        }

        int offset = state.Offset;
        int selectedIndex = state.SelectedIndex;
        ImmutableArray<ModelPickerEntry> visible = state.VisibleEntries;
        string currentProviderId = state.CurrentProviderId;
        string currentModelId = state.CurrentModelId;
        int painted = 0;
        for (int i = offset; i < visible.Length && painted < listRows; i++, painted++)
        {
            int rowY = 4 + painted;
            ModelPickerEntry entry = visible[i];
            bool focused = i == selectedIndex;
            bool current = !string.IsNullOrEmpty(currentProviderId)
                && string.Equals(entry.Model.ProviderId, currentProviderId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.Model.ModelId, currentModelId, StringComparison.OrdinalIgnoreCase);
            CellStyle primary = focused ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            CellStyle dim = ChatPalette.Dim;

            card.TextAt(focused ? "▌" : " ", focused ? PanelChrome.FocusRingStyle : dim, tableX, rowY, truncate: false);
            card.TextAt(
                current ? "●" : " ",
                current ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold) : dim,
                tableX + 1,
                rowY,
                truncate: false);
            card.TextAt(
                PanelChrome.FitOverlayText(entry.DisplayName, layout.NameW),
                primary,
                tableX + layout.NameX,
                rowY,
                truncate: false);
            card.TextAt(
                PanelChrome.FitOverlayText(entry.Model.ProviderId, layout.ProviderW),
                dim,
                tableX + layout.ProviderX,
                rowY,
                truncate: false);
            card.TextAt(
                PanelChrome.FitOverlayText(RightAlign(entry.ContextText, layout.CtxW), layout.CtxW),
                dim,
                tableX + layout.CtxX,
                rowY,
                truncate: false);
            card.TextAt(
                PanelChrome.FitOverlayText(RightAlign(entry.PriceText, layout.PriceW), layout.PriceW),
                dim,
                tableX + layout.PriceX,
                rowY,
                truncate: false);
            card.TextAt(
                PanelChrome.FitOverlayText(entry.AccessText, layout.AccessW),
                entry.IsFree ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold) : dim,
                tableX + layout.AccessX,
                rowY,
                truncate: false);

            card.Hit(tableX, rowY, tableW, 1, new ModelPickerAction(ModelPickerActionKind.Row, i));
        }
    }

    private static void BuildEmptyState(
        CellCard<ModelPickerAction> card,
        ModelPickerUiState state,
        in ModelPickerProps props,
        int tableX,
        int tableW,
        int rows)
    {
        string title = state.EmptyTitle;
        string hint = state.EmptyHint;
        int y = 4 + Math.Max(0, Math.Min(2, (rows - 2) / 2));
        CellStyle titleStyle = state.Phase == ModelPickerPhase.Error
            ? new CellStyle(ChatPalette.Error, attrs: StyleAttr.Bold)
            : ChatPalette.ToolArgs;
        if (state.Phase == ModelPickerPhase.Loading)
        {
            title = props.LoadingFrame + " " + title;
        }

        card.TextAt(
            PanelChrome.FitOverlayText(title, Math.Max(0, tableW - 2)),
            titleStyle,
            tableX + 1,
            y,
            truncate: false);
        if (hint.Length > 0 && y + 1 < 4 + rows)
        {
            card.TextAt(
                PanelChrome.FitOverlayText(hint, Math.Max(0, tableW - 2)),
                ChatPalette.Dim,
                tableX + 1,
                y + 1,
                truncate: false);
        }
    }

    private static void BuildFooter(
        CellCard<ModelPickerAction> card,
        ModelPickerUiState state,
        bool showHints,
        int tableX,
        int tableW,
        int ruleY,
        int hintsY)
    {
        string position = state.PositionText;
        int visibleCount = state.VisibleCount;
        int offset = state.Offset;
        int lastVisibleRows = state.LastVisibleRows;
        if (visibleCount > 0)
        {
            string arrows = (offset > 0 ? "↑ " : "  ")
                + position
                + (offset + Math.Max(1, lastVisibleRows) < visibleCount ? " ↓" : "  ");
            int arrowsWidth = UnicodeWidth.Width(arrows);
            if (arrowsWidth + 2 < tableW)
            {
                card.TextAt(arrows, ChatPalette.Dim, tableX + tableW - arrowsWidth, ruleY, truncate: false);
                int ruleWidth = Math.Max(0, tableW - arrowsWidth - 1);
                if (ruleWidth > 0)
                {
                    card.TextAt(
                        new string('─', ruleWidth),
                        PanelChrome.BorderStyle,
                        tableX,
                        ruleY,
                        truncate: false);
                }
            }
            else
            {
                card.TextAt(
                    new string('─', tableW),
                    PanelChrome.BorderStyle,
                    tableX,
                    ruleY,
                    truncate: false);
            }
        }
        else
        {
            card.TextAt(
                new string('─', tableW),
                PanelChrome.BorderStyle,
                tableX,
                ruleY,
                truncate: false);
        }

        if (showHints)
        {
            string hints = state.Phase == ModelPickerPhase.Loading
                ? "Esc close"
                : state.Phase == ModelPickerPhase.Error
                    ? "Enter or R retry · Esc close"
                    : "↑↓ move · ←→ provider · F free-only · Enter pick · Esc back";
            card.TextAt(
                PanelChrome.FitOverlayText(hints, tableW),
                ChatPalette.Dim,
                tableX,
                hintsY,
                truncate: false);
        }
    }

    private readonly record struct ColumnLayout(
        int NameX,
        int NameW,
        int ProviderX,
        int ProviderW,
        int CtxX,
        int CtxW,
        int PriceX,
        int PriceW,
        int AccessX,
        int AccessW);

    private static ColumnLayout ComputeColumns(int tableW)
    {
        int providerW = Math.Clamp(tableW / 7, 8, 11);
        int ctxW = 5;
        int priceW = tableW >= 55 ? 15 : 13;
        int accessW = 6;
        int fixedW = 3 + 1 + providerW + 1 + ctxW + 2 + priceW + 2 + accessW;
        if (fixedW + 6 > tableW)
        {
            providerW = 8;
            ctxW = 4;
            priceW = 13;
            accessW = 4;
            fixedW = 3 + 1 + providerW + 1 + ctxW + 2 + priceW + 2 + accessW;
        }

        int nameW = Math.Max(4, tableW - fixedW);
        int nameX = 3;
        int providerX = nameX + nameW + 1;
        int ctxX = providerX + providerW + 1;
        int priceX = ctxX + ctxW + 2;
        int accessX = priceX + priceW + 2;
        return new ColumnLayout(nameX, nameW, providerX, providerW, ctxX, ctxW, priceX, priceW, accessX, accessW);
    }

    private static string RightAlign(string text, int width)
    {
        if (width <= 0)
        {
            return string.Empty;
        }

        string fitted = PanelChrome.FitOverlayText(text, width, ellipsis: false);
        int cells = UnicodeWidth.Width(fitted);
        return cells >= width ? fitted : new string(' ', width - cells) + fitted;
    }
}
