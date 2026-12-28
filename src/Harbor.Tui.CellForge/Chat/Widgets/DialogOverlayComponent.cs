using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

internal enum DialogOverlayAction : byte
{
    None = 0,
}

internal readonly record struct DialogOverlayProps(
    DialogUiState State,
    int Height,
    int SelectOffset);

/// <summary>Pure paint layout for the modal dialog overlay.</summary>
internal sealed class DialogOverlayComponent : CellComponent<DialogOverlayProps, DialogOverlayAction>
{
    private const int Padding = 1;
    private const int ButtonRowHeight = 2;
    private const string ApprovalReasonCaption = "reject reason (deny only):";

    public override CellLayout<DialogOverlayAction> Build(in DialogOverlayProps props, int width)
    {
        DialogUiState state = props.State;
        int innerW = Math.Max(0, width - 1);
        int innerH = Math.Max(1, props.Height - 2);
        var card = new CellCard<DialogOverlayAction>(Math.Max(1, width));

        card.TextAt(
            PanelChrome.FitOverlayText(state.Title, innerW),
            PanelChrome.TitleStyle,
            0,
            0,
            truncate: false);

        int messageY = 1;
        int controlRows = ControlRows(state);
        int messageRows = Math.Max(1, props.Height - (Padding * 2) - 2 - ButtonRowHeight - controlRows);
        string[] wrapped = PanelChrome.WrapOverlayText(state.Message, innerW);
        int drawn = 0;
        for (int i = 0; i < wrapped.Length && drawn < messageRows; i++)
        {
            string line = wrapped[i].Length > innerW ? wrapped[i][..Math.Min(wrapped[i].Length, innerW)] : wrapped[i];
            card.TextAt(line, ChatPalette.Dim, 0, messageY + drawn, truncate: false);
            drawn++;
        }

        if (state.Kind == DialogUiKind.Select && drawn < messageRows && state.Options.Length > 0)
        {
            int selected = Math.Clamp(state.SelectedIndex, 0, state.Options.Length - 1);
            string summary = PanelChrome.FitOverlayText(
                $"selected: {state.Options[selected]} ({selected + 1}/{state.Options.Length}) · ↑↓ choose · Enter confirm",
                innerW);
            card.TextAt(summary, ChatPalette.Dim, 0, messageY + drawn, truncate: false);
        }

        int controlY = messageY + messageRows;
        int buttonY = props.Height - ButtonRowHeight - 2;
        int bottom = buttonY;

        if (state.Kind == DialogUiKind.Prompt)
        {
            card.TextAt("› ", new CellStyle(ChatPalette.Accent), 0, controlY, truncate: false);
            string input = state.Input.Length > innerW - 2
                ? state.Input[(^Math.Max(1, innerW - 2))..]
                : state.Input;
            card.TextAt(input, new CellStyle(ChatPalette.Accent), 2, controlY, truncate: false);
        }
        else if (state.Kind == DialogUiKind.Select)
        {
            PaintSelectList(card, in props, innerW, controlY, bottom);
        }
        else if (state.Kind == DialogUiKind.Radio)
        {
            PaintRadioRow(card, state, 0, controlY, innerW, bottom);
        }
        else if (state.Kind == DialogUiKind.Multiline)
        {
            PaintEditorLines(card, state, 0, controlY, innerW, Math.Max(0, bottom - controlY));
        }
        else if (state.Kind == DialogUiKind.Approval)
        {
            PaintApproval(card, state, 0, controlY, innerW, bottom);
        }

        DrawButtons(card, state, 0, buttonY, innerW);
        return card.Build(height: innerH);
    }

    private static int ControlRows(DialogUiState state) => state.Kind switch
    {
        DialogUiKind.Prompt => 1,
        DialogUiKind.Select => Math.Min(state.Options.Length, DialogUiState.MaxSelectRows),
        DialogUiKind.Radio => state.Options.Length > 0 ? 1 : 0,
        DialogUiKind.Multiline => Math.Clamp(state.Editor.LineCount, 1, DialogUiState.MaxMultilineRows),
        DialogUiKind.Approval => ApprovalControlRows(state),
        _ => 0,
    };

    private static int ApprovalControlRows(DialogUiState state)
    {
        int rows = 0;
        if (state.ApprovalDiff.Length > 0)
        {
            rows += (state.ApprovalFilePath.Length > 0 ? 1 : 0) + state.ApprovalDiff.Length;
        }

        rows += 1;
        rows += 1;
        rows += Math.Clamp(state.Editor.LineCount, 1, DialogUiState.MaxApprovalReasonRows);
        return rows;
    }

    private static void PaintSelectList(
        CellCard<DialogOverlayAction> card,
        in DialogOverlayProps props,
        int innerW,
        int y,
        int bottom)
    {
        int available = Math.Max(0, bottom - y);
        DialogUiState state = props.State;
        if (available <= 0 || state.Options.Length == 0)
        {
            return;
        }

        int count = state.Options.Length;
        int selIdx = Math.Clamp(state.SelectedIndex, 0, count - 1);
        int firstVis = props.SelectOffset;
        var selectedStyle = PanelChrome.FocusRingStyle;
        var itemCatalog = new StyleCatalog(ChatPalette.ToolArgs, Selected: selectedStyle);
        int painted = 0;
        for (int i = firstVis; i < count && painted < available; i++)
        {
            bool isPicked = i == selIdx;
            string text = PanelChrome.FitOverlayText((isPicked ? "› " : "  ") + state.Options[i], innerW);
            card.TextAt(
                text,
                StylePriority.Resolve(itemCatalog, isPicked ? VisualState.Selected : VisualState.None, disabled: false),
                0,
                y + painted,
                truncate: false);
            painted++;
        }

        if (count > available)
        {
            var (thumbStart, thumbLength, _) = Scrollbar.ThumbGeometry(count, firstVis, available, available);
            if (thumbLength > 0)
            {
                int thumbEnd = thumbStart + thumbLength;
                for (int i = 0; i < available; i++)
                {
                    bool isThumb = i >= thumbStart && i < thumbEnd;
                    card.TextAt(
                        (isThumb ? Scrollbar.ThumbGlyph : Scrollbar.TrackGlyph).ToString(),
                        isThumb ? Scrollbar.ThumbStyle : Scrollbar.TrackStyle,
                        innerW,
                        y + i,
                        truncate: false);
                }
            }
        }
    }

    private static void PaintRadioRow(
        CellCard<DialogOverlayAction> card,
        DialogUiState state,
        int x,
        int y,
        int innerW,
        int bottom)
    {
        if (state.Options.Length == 0 || y >= bottom)
        {
            return;
        }

        int selected = Math.Clamp(state.SelectedIndex, 0, state.Options.Length - 1);
        var onStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        var offStyle = new CellStyle(ChatPalette.Muted);
        var choiceCatalog = new StyleCatalog(offStyle, Selected: onStyle);
        int cursor = x;
        int limit = x + innerW;
        for (int i = 0; i < state.Options.Length && cursor < limit; i++)
        {
            if (i > 0)
            {
                card.TextAt(" ", offStyle, cursor, y, truncate: false);
                cursor++;
            }

            string chip = "(" + (i == selected ? "● " : "○ ") + state.Options[i] + ")";
            int remaining = limit - cursor;
            if (remaining <= 0)
            {
                break;
            }

            chip = PanelChrome.FitOverlayText(chip, remaining);
            int cells = UnicodeWidth.Width(chip);
            if (cells <= 0)
            {
                break;
            }

            card.TextAt(
                chip,
                StylePriority.Resolve(choiceCatalog, i == selected ? VisualState.Selected : VisualState.None, disabled: false),
                cursor,
                y,
                truncate: false);
            cursor += cells;
        }
    }

    private static void PaintApproval(
        CellCard<DialogOverlayAction> card,
        DialogUiState state,
        int x,
        int y,
        int innerW,
        int bottom)
    {
        if (state.ApprovalDiff.Length > 0)
        {
            if (state.ApprovalFilePath.Length > 0 && y < bottom)
            {
                string path = state.ApprovalFilePath.Length > innerW
                    ? "…" + state.ApprovalFilePath[^Math.Max(1, innerW - 1)..]
                    : state.ApprovalFilePath;
                path = PanelChrome.FitOverlayText(path, innerW, ellipsis: false);
                card.TextAt(path, new CellStyle(ChatPalette.Muted), x, y, truncate: false);
                y++;
            }

            for (int i = 0; i < state.ApprovalDiff.Length && y < bottom; i++)
            {
                DialogUiDiffLine line = state.ApprovalDiff[i];
                string prefix = line.Kind switch
                {
                    DialogUiDiffKind.Added => "+ ",
                    DialogUiDiffKind.Removed => "- ",
                    _ => "  ",
                };
                CellStyle style = line.Kind switch
                {
                    DialogUiDiffKind.Added => ChatPalette.ToolOk,
                    DialogUiDiffKind.Removed => ChatPalette.ToolError,
                    _ => ChatPalette.ToolBody,
                };
                string row = PanelChrome.FitOverlayText(prefix + line.Text, innerW);
                card.TextAt(row, style, x, y, truncate: false);
                y++;
            }
        }

        if (y < bottom)
        {
            PaintRadioRow(card, state, x, y, innerW, bottom);
            y++;
        }

        if (y < bottom)
        {
            string caption = PanelChrome.FitOverlayText(ApprovalReasonCaption, innerW);
            card.TextAt(caption, new CellStyle(ChatPalette.Muted), x, y, truncate: false);
            y++;
        }

        PaintEditorLines(card, state, x, y, innerW, Math.Min(DialogUiState.MaxApprovalReasonRows, bottom - y));
    }

    private static void PaintEditorLines(
        CellCard<DialogOverlayAction> card,
        DialogUiState state,
        int x,
        int y,
        int innerW,
        int maxRows)
    {
        if (maxRows <= 0)
        {
            return;
        }

        var caretStyle = new CellStyle(ChatPalette.Accent);
        ReadOnlySpan<char> rest = state.Editor.Text.AsSpan();
        for (int i = 0; i < maxRows; i++)
        {
            int newline = rest.IndexOf('\n');
            ReadOnlySpan<char> line = newline < 0 ? rest : rest[..newline];

            string prefix = i == 0 ? "› " : "  ";
            string row = PanelChrome.FitOverlayText(string.Concat(prefix.AsSpan(), line), innerW);
            card.TextAt(row, i == 0 ? caretStyle : ChatPalette.ToolArgs, x, y + i, truncate: false);

            if (newline < 0)
            {
                break;
            }

            rest = rest[(newline + 1)..];
        }
    }

    private static void DrawButtons(
        CellCard<DialogOverlayAction> card,
        DialogUiState state,
        int x,
        int y,
        int innerW)
    {
        if (state.Buttons.Length == 0 || innerW <= 1)
        {
            return;
        }

        int span = state.Buttons.Length;
        int gap = 2;
        var buttonCatalog = new StyleCatalog(
            new CellStyle(ChatPalette.Muted),
            Focused: PanelChrome.FocusRingStyle);
        int total = 0;
        for (int i = 0; i < span; i++)
        {
            total += UnicodeWidth.Width(state.Buttons[i].Label) + 2;
        }

        total += (span - 1) * gap;

        bool fits = total <= innerW;
        int startX = x + Math.Max(0, (innerW - total) / 2);
        int cursor = fits ? startX : x;
        for (int i = 0; i < span; i++)
        {
            DialogUiButton button = state.Buttons[i];
            CellStyle style = StylePriority.Resolve(
                buttonCatalog,
                i == state.FocusedButtonIndex ? VisualState.Focused : VisualState.None,
                disabled: false);
            string label = button.Label;
            int labelCells = UnicodeWidth.Width(label);

            if (!fits)
            {
                int remaining = x + innerW - cursor;
                if (remaining <= 2)
                {
                    break;
                }

                if (labelCells + 2 > remaining)
                {
                    label = PanelChrome.FitOverlayText(label, remaining - 2);
                    labelCells = UnicodeWidth.Width(label);
                    if (labelCells == 0)
                    {
                        break;
                    }
                }
            }

            card.TextAt("[", style, cursor, y, truncate: false);
            card.TextAt(label, style, cursor + 1, y, truncate: false);
            card.TextAt("]", style, cursor + 1 + labelCells, y, truncate: false);
            cursor += labelCells + 2 + (fits ? gap : 1);
        }
    }
}
