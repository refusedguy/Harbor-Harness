using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Widgets;

public sealed partial class DialogOverlay
{
    /// <summary>
    /// Computes the centered modal box for <paramref name="viewport"/> (typically
    /// the full screen). Returns default when hidden or the viewport is too small.
    /// Single source of truth for <see cref="Paint"/> and the PRIM2c overlay-layer
    /// seating (<see cref="DialogOverlayLayer"/> reports this as its bounds).
    /// </summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (!Visible || viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 2));
        int contentRows = CountMessageRows(width) + ButtonRowHeight + (Padding * 2) + ControlRows();
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, contentRows + 2)));
        int x = viewport.X + (viewport.Width - width) / 2;
        int y = viewport.Y + (viewport.Height - height) / 2;
        return new Rect(x, y, width, height);
    }

    /// <summary>
    /// Paint the modal centered inside <paramref name="rect"/> (typically the
    /// full screen). No-op when hidden or the rect is too small.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        if (!Visible || rect.Width < MinWidth || rect.Height < MinHeight)
        {
            return;
        }
        if (rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        var box = ComputeBox(rect);
        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }
        OverlayBackdrop.DimOutside(buffer, rect, box);
        PanelChrome.PaintBorderBox(buffer, box);

        int textX = box.X + Padding;
        int textY = box.Y + Padding;
        int innerW = box.Width - (Padding * 2);
        DrawTitle(buffer, textX, textY, innerW);
        textY += 1;

        int controlRows = ControlRows();
        int messageRows = Math.Max(1, box.Height - (Padding * 2) - 2 - ButtonRowHeight - controlRows);
        string[] wrapped = WrapText(_message, innerW);
        int drawn = 0;
        for (int i = 0; i < wrapped.Length && drawn < messageRows; i++)
        {
            buffer.SetText(textX, textY + drawn, wrapped[i].AsSpan(0, Math.Min(wrapped[i].Length, innerW)), ChatPalette.Dim);
            drawn++;
        }

        if (_kind == DialogKind.Select && drawn < messageRows && _select.Count > 0)
        {
            int selected = Math.Clamp(_select.SelectedIndex, 0, _select.Count - 1);
            string summary = PanelChrome.FitOverlayText(
                $"selected: {_select.Items[selected]} ({selected + 1}/{_select.Count}) · ↑↓ choose · Enter confirm",
                innerW);
            buffer.SetText(textX, textY + drawn, summary, ChatPalette.Dim);
        }

        textY += messageRows;

        if (_kind == DialogKind.Prompt)
        {
            buffer.SetText(textX, textY, "› ", new CellStyle(ChatPalette.Accent));
            string input = _input.Length > innerW - 2 ? _input[(^Math.Max(1, innerW - 2))..] : _input;
            buffer.SetText(textX + 2, textY, input, new CellStyle(ChatPalette.Accent));
        }
        else if (_kind == DialogKind.Select)
        {
            PaintSelectList(buffer, box, textX, textY, innerW);
        }
        else if (_kind == DialogKind.Radio)
        {
            PaintRadioRow(buffer, textX, textY, innerW, box);
        }
        else if (_kind == DialogKind.Multiline)
        {
            PaintMultiline(buffer, textX, textY, innerW, box);
        }
        else if (_kind == DialogKind.Approval)
        {
            PaintApproval(buffer, box, textX, textY, innerW);
        }

        DrawButtons(buffer, textX, box.Bottom - ButtonRowHeight - 1, innerW);
    }

    /// <summary>
    /// Paints the [UX7] approval body below the message: optional file-path +
    /// capped unified-diff preview (PRIM12 palette mapping), the fixed PRIM4
    /// choice row, then the reject-reason caption + capped editor rows.
    /// Every section clips at the button row, so small boxes degrade by
    /// truncation, never by overlap.
    /// </summary>
    private void PaintApproval(ScreenBuffer buffer, Rect box, int x, int y, int innerW)
    {
        int bottom = box.Bottom - ButtonRowHeight - 1;
        if (_approvalDiff.Count > 0)
        {
            if (_approvalFile.Length > 0 && y < bottom)
            {
                string path = _approvalFile.Length > innerW
                    ? "…" + _approvalFile[^Math.Max(1, innerW - 1)..]
                    : _approvalFile;
                path = PanelChrome.FitOverlayText(path, innerW, ellipsis: false);
                buffer.SetText(x, y, path, new CellStyle(ChatPalette.Muted));
                y++;
            }
            for (int i = 0; i < _approvalDiff.Count && y < bottom; i++)
            {
                var line = _approvalDiff[i];
                string prefix = line.Kind switch
                {
                    DiffViewerLineKind.Added => "+ ",
                    DiffViewerLineKind.Removed => "- ",
                    _ => "  ",
                };
                var style = line.Kind switch
                {
                    DiffViewerLineKind.Added => ChatPalette.ToolOk,
                    DiffViewerLineKind.Removed => ChatPalette.ToolError,
                    _ => ChatPalette.ToolBody,
                };
                string row = PanelChrome.FitOverlayText(prefix + line.Text, innerW);
                buffer.SetText(x, y, row, style);
                y++;
            }
        }
        if (y < bottom)
        {
            PaintRadioRow(buffer, x, y, innerW, box);
            y++;
        }
        if (y < bottom)
        {
            string caption = PanelChrome.FitOverlayText(ApprovalReasonCaption, innerW);
            buffer.SetText(x, y, caption, new CellStyle(ChatPalette.Muted));
            y++;
        }
        PaintEditorLines(buffer, x, y, innerW, Math.Min(MaxApprovalReasonRows, bottom - y));
    }

    /// <summary>
    /// Control-block height: prompt/editor/select/radio rows below the message.
    /// Alert/Confirm reserve none, so their boxes are unchanged by [PRIM4].
    /// </summary>
    private int ControlRows() => _kind switch
    {
        DialogKind.Prompt => 1,
        DialogKind.Select => Math.Min(_select.Count, MaxSelectRows),
        DialogKind.Radio => _radio.Count > 0 ? 1 : 0,
        DialogKind.Multiline => Math.Clamp(_editor.LineCount, 1, MaxMultilineRows),
        DialogKind.Approval => ApprovalControlRows(),
        _ => 0,
    };

    /// <summary>
    /// Control-block height of the [UX7] approval modal: diff section
    /// (file-path line when set + capped preview rows) + choice row +
    /// reason caption + capped reason rows. Mirrors <see cref="PaintApproval"/>
    /// section order so <see cref="ComputeBox"/> reserves exactly what paint emits.
    /// </summary>
    private int ApprovalControlRows()
    {
        int rows = 0;
        if (_approvalDiff.Count > 0)
        {
            rows += (_approvalFile.Length > 0 ? 1 : 0) + _approvalDiff.Count;
        }
        rows += 1; // fixed PRIM4 choice row
        rows += 1; // reject-reason caption
        rows += Math.Clamp(_editor.LineCount, 1, MaxApprovalReasonRows);
        return rows;
    }

    private void PaintSelectList(ScreenBuffer buffer, Rect box, int x, int y, int innerW)
    {
        int available = Math.Max(0, box.Bottom - ButtonRowHeight - 1 - y);
        if (available <= 0 || _select.Count == 0)
        {
            return;
        }
        // Row painting lives in the widget (#1158); the legacy selection API
        // keeps this call byte-identical to the inline version it replaces.
        _select.Paint(buffer, new Rect(x, y, innerW, available));
    }

    private void PaintRadioRow(ScreenBuffer buffer, int x, int y, int innerW, Rect box)
    {
        if (_radio.Count == 0 || y >= box.Bottom - ButtonRowHeight - 1)
        {
            return;
        }
        int selected = _radio.SelectedIndex;
        var onStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        var offStyle = new CellStyle(ChatPalette.Muted);
        // Two-tone pass: selected option accented, the rest muted.
        // Priority (ordinary off → selected on) lives in StylePriority.
        var choiceCatalog = new StyleCatalog(offStyle, Selected: onStyle);
        int cursor = x;
        for (int i = 0; i < _radio.Count && cursor < x + innerW; i++)
        {
            if (i > 0)
            {
                buffer.SetText(cursor, y, " ", offStyle);
                cursor++;
            }

            string chip = "(" + (i == selected ? "● " : "○ ") + _radio.Options[i] + ")";
            int remaining = x + innerW - cursor;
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

            buffer.SetText(cursor, y, chip,
                StylePriority.Resolve(choiceCatalog, i == selected ? VisualState.Selected : VisualState.None, disabled: false));
            cursor += cells;
        }
    }

    private void PaintMultiline(ScreenBuffer buffer, int x, int y, int innerW, Rect box)
    {
        int available = Math.Max(0, box.Bottom - ButtonRowHeight - 1 - y);
        if (available <= 0)
        {
            return;
        }
        PaintEditorLines(buffer, x, y, innerW, available);
    }

    /// <summary>
    /// Shared editor-body painter for approval and multiline dialogs. Walks the
    /// editor text as a <see cref="ReadOnlySpan{T}"/> via <c>IndexOf('\n')</c>
    /// so a frame with an open dialog no longer allocates the intermediate
    /// <c>string[]</c> (and its per-line substrings) that <c>Split</c> produced.
    /// The gutter (<c>› </c> on the first row, two spaces after), the ellipsis
    /// truncation at <paramref name="innerW"/>, and the caret/body styles are
    /// kept byte-identical to the two loops this replaces.
    /// </summary>
    private void PaintEditorLines(ScreenBuffer buffer, int x, int y, int innerW, int maxRows)
    {
        if (maxRows <= 0)
        {
            return;
        }

        var caretStyle = new CellStyle(ChatPalette.Accent);
        ReadOnlySpan<char> rest = _editor.Text.AsSpan();
        for (int i = 0; i < maxRows; i++)
        {
            int newline = rest.IndexOf('\n');
            ReadOnlySpan<char> line = newline < 0 ? rest : rest[..newline];

            string prefix = i == 0 ? "› " : "  ";
            string row = PanelChrome.FitOverlayText(string.Concat(prefix.AsSpan(), line), innerW);
            buffer.SetText(x, y + i, row, i == 0 ? caretStyle : ChatPalette.ToolArgs);

            if (newline < 0)
            {
                break;
            }
            rest = rest[(newline + 1)..];
        }
    }

    private void DrawTitle(ScreenBuffer buffer, int x, int y, int innerW)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText(_title, innerW), PanelChrome.TitleStyle);
    }

    private void DrawButtons(ScreenBuffer buffer, int x, int y, int innerW)
    {
        if (_buttons.Count == 0 || innerW <= 1)
        {
            return;
        }
        int span = _buttons.Count;
        int gap = 2;
        // Button focus priority (ordinary muted → focused accent) lives in
        // StylePriority, shared with every other state-driven widget.
        var buttonCatalog = new StyleCatalog(
            new CellStyle(ChatPalette.Muted),
            Focused: PanelChrome.FocusRingStyle);
        int total = 0;
        for (int i = 0; i < span; i++)
        {
            total += UnicodeWidth.Width(_buttons[i].Label) + 2;
        }
        total += (span - 1) * gap;

        bool fits = total <= innerW;
        int startX = x + Math.Max(0, (innerW - total) / 2);
        int cursor = fits ? startX : x;
        for (int i = 0; i < span; i++)
        {
            var button = _buttons[i];
            var style = StylePriority.Resolve(
                buttonCatalog, i == _focusedButton ? VisualState.Focused : VisualState.None, disabled: false);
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

            buffer.SetText(cursor, y, "[", style);
            buffer.SetText(cursor + 1, y, label, style);
            buffer.SetText(cursor + 1 + labelCells, y, "]", style);
            cursor += labelCells + 2 + (fits ? gap : 1);
        }
    }

    private int CountMessageRows(int innerW)
    {
        if (innerW <= 0)
        {
            return 1;
        }
        return Math.Max(1, WrapText(_message, innerW).Length);
    }

    private static string[] WrapText(string text, int width) => PanelChrome.WrapOverlayText(text, width);
}
